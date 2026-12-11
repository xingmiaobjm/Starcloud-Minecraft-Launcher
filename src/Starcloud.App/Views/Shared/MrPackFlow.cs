namespace Starcloud.App.Views.Shared;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Starcloud.App.Services;
using Starcloud.Core.Application.Contracts;
using Starcloud.App.Views.Dialogs;
using Starcloud.Core.Services;

public static class MrPackFlow
{
    private static readonly SemaphoreSlim ImportGate = new(1, 1);

    public static async Task PickAndImportAsync(Control owner, CancellationToken ct = default)
    {
        var services = AppServices.Instance;
        try
        {
            if (TopLevel.GetTopLevel(owner) is not Window window || !window.StorageProvider.CanOpen)
                throw new InvalidOperationException("当前平台无法打开整合包文件选择器。");
            var files = await window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "导入整合包（Modrinth / packwiz）", AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("整合包") { Patterns = ["*.mrpack", "*.zip"] }]
            });
            if (files.Count == 0) return;
            var path = files[0].TryGetLocalPath() ?? throw new InvalidOperationException("请选择本地整合包文件。");
            await ImportAsync(path, window, services, ct);
            await LauncherUi.State.RefreshAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { LauncherUi.State.ReportError($"导入整合包失败：{ex.Message}"); }
    }

    public static async Task<string> ImportAsync(string packPath, Window owner, AppServices services, CancellationToken ct = default)
    {
        await services.Runtime.EnsureInitializedAsync();
        ct.ThrowIfCancellationRequested();
        var settings = await services.SettingsStore.ReadAsync();
        var info = await Task.Run(() => ReadPackageInfo(packPath, services.Download), ct);
        ValidateDependencies(info);
        var name = new TextBox { Text = InstanceLayout.SafeFileName(info.Name), PlaceholderText = "新版本名称" };
        var error = new TextBlock { Foreground = Brushes.IndianRed, TextWrapping = TextWrapping.Wrap, IsVisible = false };
        var body = new StackPanel { Spacing = 12 };
        body.Children.Add(new TextBlock
        {
            Text = $"{info.Name} · {info.VersionId}\nMinecraft {info.GameVersion} · {info.DownloadFileCount} 个下载文件 · {info.OverrideFileCount} 个附加文件\n创建独立游戏版本，目录：{settings.DotMinecraft}",
            TextWrapping = TextWrapping.Wrap
        });
        body.Children.Add(name); body.Children.Add(error);
        var preview = new ThemedDialog { Title = "导入整合包", Content = body, PrimaryButtonText = "开始安装", CloseButtonText = "取消" };
        preview.PrimaryButtonClick += (_, e) =>
        {
            var id = name.Text?.Trim() ?? "";
            if (!InstanceLayout.IsValidVersionId(id) || Directory.Exists(Path.Combine(settings.DotMinecraft, "versions", id)))
            { e.Cancel = true; error.Text = "请输入有效且尚未使用的版本名称。"; error.IsVisible = true; }
        };
        using var cancellation = ct.Register(() => Avalonia.Threading.Dispatcher.UIThread.Post(() => preview.Close()));
        if (await preview.ShowAsync(owner) != DialogResult.Primary) throw new OperationCanceledException("已取消导入。", ct);
        ct.ThrowIfCancellationRequested();
        var targetId = name.Text!.Trim();
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var status = new TextBlock { Text = "准备安装…", TextWrapping = TextWrapping.Wrap };
        var bar = new ProgressBar { Minimum = 0, Maximum = 100, IsIndeterminate = true };
        var panel = new StackPanel { Spacing = 12 }; panel.Children.Add(status); panel.Children.Add(bar);
        var progressDialog = new ThemedDialog { Title = $"正在导入 {targetId}", Content = panel, CloseButtonText = "取消" };
        var busy = true;
        progressDialog.Closing += (_, e) => { if (busy) { e.Cancel = true; operation.Cancel(); status.Text = "正在取消…"; } };
        var shown = progressDialog.ShowAsync(owner);
        var progress = new Progress<BatchProgress>(p => { status.Text = p.Stage; bar.IsIndeterminate = false; bar.Value = p.Percentage; });
        try
        {
            return await Task.Run(() => InstallPackageAsync(packPath, targetId, settings, services.Download, services.Manifest,
                services.VersionInstall, progress, operation.Token), operation.Token);
        }
        finally { busy = false; progressDialog.Close(); await shown; }
    }

    /// <summary>识别整合包格式并读取预览信息。桌面端支持 Modrinth 与 packwiz，其余格式明确拒绝。</summary>
    private static MrPackPackageInfo ReadPackageInfo(string packPath, DownloadService download)
    {
        var probe = ModPackDetector.Detect(packPath)
            ?? throw new InvalidDataException("未能识别整合包格式。支持 Modrinth（.mrpack）与 packwiz（pack.toml）。");
        return probe.Format switch
        {
            ModPackFormat.Modrinth => new MrPackInstallerService(download).ReadPackageInfo(packPath),
            ModPackFormat.Packwiz => ToMrPackInfo(PackwizPackInstaller.ReadPackageInfo(packPath, probe.Root)),
            _ => throw new NotSupportedException(
                $"桌面端暂不支持 {probe.FormatName} 格式的整合包，请使用 Modrinth（.mrpack）或 packwiz（pack.toml）。"),
        };
    }

    private static MrPackPackageInfo ToMrPackInfo(PackwizPackageInfo info) =>
        new(info.Name, info.VersionId, info.GameVersion, info.Dependencies,
            info.DownloadFileCount, info.ContentFileCount, info.TotalBytes, 1);

    private static void ValidateDependencies(MrPackPackageInfo info)
    {
        if (info.FormatVersion != 1) throw new NotSupportedException($"不支持的 Modrinth 整合包格式版本：{info.FormatVersion}");
        if (string.IsNullOrWhiteSpace(info.GameVersion)) throw new InvalidDataException("整合包没有声明 Minecraft 版本，无法创建可启动实例。");
        var loaders = info.Dependencies.Keys.Where(k => k != "minecraft").ToArray();
        if (loaders.Any(k => k is not ("fabric-loader" or "quilt-loader" or "forge" or "neoforge")) || loaders.Length > 1)
            throw new NotSupportedException("此整合包声明了不支持的加载器依赖。");
        if (info.Dependencies.Values.Any(string.IsNullOrWhiteSpace)) throw new InvalidDataException("整合包依赖版本为空。");
    }

    // Publish a discoverable instance only after files and its actual parent have installed.
    public static async Task<string> InstallPackageAsync(string packPath, string targetId, LauncherSettings settings,
        DownloadService download, ManifestService manifest, IVersionInstallCoordinator install,
        IProgress<BatchProgress>? progress = null, CancellationToken ct = default)
    {
        var task = TaskCenterService.Instance.Begin($"导入整合包 {targetId}");
        task.CanCancel = true;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, task.Cts.Token);
        try
        {
            var result = await InstallPackageCoreAsync(packPath, targetId, settings, download, manifest, install,
                new TaskCenterProgress(task, progress), linked.Token);
            TaskCenterService.Instance.Complete(task, $"{targetId} 已创建");
            return result;
        }
        catch (OperationCanceledException)
        {
            TaskCenterService.Instance.Cancel(task);
            throw;
        }
        catch (Exception ex)
        {
            TaskCenterService.Instance.Fail(task, ex.Message);
            throw;
        }
    }

    private static async Task<string> InstallPackageCoreAsync(string packPath, string targetId, LauncherSettings settings,
        DownloadService download, ManifestService manifest, IVersionInstallCoordinator install,
        IProgress<BatchProgress>? progress = null, CancellationToken ct = default)
    {
        if (!InstanceLayout.IsValidVersionId(targetId)) throw new ArgumentException("无效的实例名称。", nameof(targetId));
        await ImportGate.WaitAsync(ct);
        string? staging = null;
        string? flattened = null;
        try
        {
            var probe = ModPackDetector.Detect(packPath)
                ?? throw new InvalidDataException("未能识别整合包格式。支持 Modrinth（.mrpack）与 packwiz（pack.toml）。");
            var info = ReadPackageInfo(packPath, download);
            ValidateDependencies(info);
            var versions = Path.GetFullPath(Path.Combine(settings.DotMinecraft, "versions"));
            var destination = Path.Combine(versions, targetId);
            if (Directory.Exists(destination) || File.Exists(destination)) throw new IOException("同名版本已存在，未覆盖现有内容。");
            ct.ThrowIfCancellationRequested();
            Directory.CreateDirectory(versions);
            staging = Path.Combine(versions, ".starcloud-import-" + Guid.NewGuid().ToString("N"));
            MrPackInstallResult result;
            if (probe.Format == ModPackFormat.Packwiz)
            {
                // 嵌套归档（外层 zip 里只放了一个真包）先拍平，安装器只认根级 pack.toml
                var effective = ModPackArchive.FlattenIfNested(packPath, probe);
                if (!ReferenceEquals(effective, packPath)) flattened = effective;
                var root = ReferenceEquals(effective, packPath) ? probe.Root : "";
                result = await PackwizPackInstaller.InstallAsync(effective, root, staging, download, progress, ct);
            }
            else
            {
                result = await new MrPackInstallerService(download)
                    .InstallAsync(packPath, settings, staging, progress: progress, ct: ct);
            }
            var game = result.GameVersion;
            if (!install.IsInstalled(settings.DotMinecraft, game))
            {
                var entry = (await manifest.GetManifestAsync(false, ct)).Versions.FirstOrDefault(v => v.Id == game)
                    ?? throw new InvalidDataException($"官方版本清单中没有整合包需要的 Minecraft {game}。");
                await install.InstallAsync(new VersionInstallRequest(game, entry.Url, InstanceId: game), progress, ct);
                if (!install.IsInstalled(settings.DotMinecraft, game)) throw new IOException("Minecraft 依赖安装不完整。");
                VersionVisibility.MarkDependency(settings.DotMinecraft, game);
            }
            var parent = game;
            if (result.Dependencies.TryGetValue("fabric-loader", out var fabric))
            {
                parent = $"fabric-loader-{fabric}-{game}";
                if (!install.IsInstalled(settings.DotMinecraft, parent))
                {
                    var loader = await install.InstallLoaderAsync(game,
                        new LoaderSelection("fabric", fabric), parent, progress, ct);
                    parent = loader.LoaderId ?? parent;
                    VersionVisibility.MarkDependency(settings.DotMinecraft, parent);
                }
            }
            else if (result.Dependencies.TryGetValue("quilt-loader", out var quilt))
            {
                parent = $"quilt-loader-{quilt}-{game}";
                if (!install.IsInstalled(settings.DotMinecraft, parent))
                {
                    var loader = await install.InstallLoaderAsync(game,
                        new LoaderSelection("quilt", quilt), parent, progress, ct);
                    parent = loader.LoaderId ?? parent;
                    VersionVisibility.MarkDependency(settings.DotMinecraft, parent);
                }
            }
            else if (result.Dependencies.ContainsKey("forge") || result.Dependencies.ContainsKey("neoforge"))
            {
                var forge = result.Dependencies.TryGetValue("forge", out var build);
                build ??= result.Dependencies["neoforge"];
                var predicted = forge ? $"{game}-forge-{build}" : $"neoforge-{build}";
                parent = predicted;
                if (!install.IsInstalled(settings.DotMinecraft, parent))
                {
                    var loader = await install.InstallLoaderAsync(game,
                        new LoaderSelection(forge ? "forge" : "neoforge", build), null, progress, ct);
                    parent = loader.LoaderId ?? predicted;
                    if (install.IsInstalled(settings.DotMinecraft, parent)) VersionVisibility.MarkDependency(settings.DotMinecraft, parent);
                }
            }
            ct.ThrowIfCancellationRequested();
            if (!install.IsInstalled(settings.DotMinecraft, parent)) throw new IOException($"依赖版本 {parent} 没有安装完成，整合包未标记为安装成功。");
            var json = JsonSerializer.Serialize(new { id = targetId, inheritsFrom = parent, type = "release" });
            await File.WriteAllTextAsync(Path.Combine(staging, targetId + ".json"), json, ct);
            ct.ThrowIfCancellationRequested();
            Directory.Move(staging, destination); staging = null;
            var profiles = new InstanceSettingsStore(settings.DotMinecraft);
            profiles.Set(targetId, new VersionProfile { Isolation = "isolated" }); profiles.Save();
            return targetId;
        }
        catch (Exception ex) when (ex is not OperationCanceledException && staging is not null && Directory.Exists(staging))
        { throw new IOException($"{ex.Message} 部分文件保留在：{staging}", ex); }
        finally
        {
            if (flattened is not null) { try { File.Delete(flattened); } catch { } }
            ImportGate.Release();
        }
    }
}
