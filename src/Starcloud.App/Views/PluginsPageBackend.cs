using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Starcloud.Stellaria.Kernel;
using Starcloud.Core.Plugins;

namespace Starcloud.App.Views;

/// <summary>Supplied by the application owner; this page never creates a second kernel or plugin host.</summary>
public sealed record PluginsPageRuntime(IKernel? Kernel, PluginHost? Host);

public static class PluginsPageRuntimeBinding
{
    public static PluginsPageRuntime? Current { get; private set; }
    public static event Action? Changed;
    public static void Bind(IKernel? kernel, PluginHost? host)
    { Current = new(kernel, host); Changed?.Invoke(); }
}

public sealed record PluginsPageKernelRow(string Id, string Name, string Version, string KindText, string Detail, string StateText)
{
    public static PluginsPageKernelRow FromRuntime(PluginRuntime runtime)
    {
        var d = runtime.Descriptor;
        var detail = d.Description ?? "";
        if (d.Provides.Length > 0) detail += $"　提供：{string.Join("、", d.Provides.Select(t => t.Name))}";
        var state = runtime.State switch
        {
            PluginState.Active => $"运行中 · {runtime.ActivationMs:F0}ms",
            PluginState.Activating => "激活中…", PluginState.Failed => $"失败：{runtime.Error}",
            PluginState.Disabled => "已禁用", PluginState.Stopped => "已停用", _ => "待激活"
        };
        return new(d.Id, d.Name, d.Version, d.Kind switch
        { PluginKind.Engine => "引擎", PluginKind.Feature => "功能", PluginKind.Assistant => "助手", _ => "界面" }, detail.Trim(), state);
    }
}

public sealed record PluginsPageInstalled(PluginManifest Manifest, string Directory, string Fingerprint, bool Official,
    bool? ConfiguredEnabled, bool? Running, string? ValidationError, bool HostAvailable)
{
    public string Id => Manifest.Id;
    public string Name => Manifest.Name;
    public string Version => Manifest.Version;
    public string Description => Manifest.Description;
    public bool Enabled => Running ?? ConfiguredEnabled ?? false;
    public bool Unverified => !Official;
    public string ApiChip => $"API {Manifest.ApiVersion}";
    public bool ShowApiChip => Manifest.IsApi2;
    public bool CanToggle => HostAvailable && ConfiguredEnabled.HasValue && ValidationError is null && PluginEnvironment.CanRunApi(Manifest.ApiVersion);
    public bool CanUninstall => HostAvailable && ConfiguredEnabled.HasValue;
    public string Detail => $"作者 {Manifest.Author} · {(Manifest.IsApi2 ? "能力" : "权限")}：{DescribePermissions(Manifest)}";
    public string StateText => ValidationError ?? (Running switch
    { true => "运行中", false when ConfiguredEnabled == true => "已配置启用，当前未加载", false => "已停用", _ => ConfiguredEnabled == true ? "配置为启用；运行状态不可用" : "运行状态不可用" });
    public static string DescribePermissions(PluginManifest manifest)
    {
        var permissions = manifest.Permissions.Concat(manifest.OptionalPermissions).ToArray();
        if (permissions.Length == 0) return "无特殊权限";
        return string.Join(" · ", permissions.Select(raw => !manifest.IsApi2 || !PluginPermissions.TryParse(raw, out var capability, out _) ? raw
            : $"{raw}（{PluginPermissions.RiskOf(capability) switch { PluginRiskLevel.High => "高风险", PluginRiskLevel.Medium => "中风险", _ => "低风险" }}）"));
    }
}

public sealed record PluginsPagePanel(string PluginId, string Title, PluginViewNode? Root, string? Error)
{
    public bool HasRoot => Root is not null;
    public bool HasError => !string.IsNullOrWhiteSpace(Error);
}

public sealed record PluginsPageSnapshot(IReadOnlyList<PluginsPageKernelRow> KernelRows, IReadOnlyList<PluginsPageInstalled> Plugins,
    IReadOnlyList<string> Warnings, bool ShowDisclaimer, string PlanText, IReadOnlyList<PluginsPagePanel> Panels);

/// <summary>Page-local management adapter over the preserved Core host and on-disk plugin format.</summary>
public sealed class PluginsPageBackend
{
    private readonly SemaphoreSlim _operations = new(1, 1);
    private readonly string _pluginsRoot, _unpackedRoot, _stateFile, _launcherVersion;
    public PluginsPageRuntime? Runtime { get; }
    public bool HostAvailable => Runtime?.Host is not null;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public PluginsPageBackend(string dataRoot, string launcherVersion, PluginsPageRuntime? runtime = null)
    {
        _pluginsRoot = Path.GetFullPath(Path.Combine(dataRoot, "plugins"));
        _unpackedRoot = Path.Combine(_pluginsRoot, "unpacked");
        _stateFile = Path.Combine(_pluginsRoot, "plugin-state.json");
        Runtime = runtime; _launcherVersion = runtime?.Host?.LauncherVersion ?? launcherVersion;
    }

    public PluginsPageSnapshot Scan()
    {
        var warnings = new List<string>();
        PluginStateFile? state = null;
        try { state = ReadState(); } catch (Exception ex) { warnings.Add($"插件状态文件无法读取，管理操作已禁用：{ex.Message}"); }
        var rows = new List<PluginsPageInstalled>();
        if (System.IO.Directory.Exists(_unpackedRoot))
        {
            EnsureNoLink(_unpackedRoot);
            foreach (var directory in System.IO.Directory.GetDirectories(_unpackedRoot))
            {
                if (Path.GetFileName(directory).StartsWith('.')) continue;
                try
                {
                    EnsureNoLink(directory);
                    var path = Path.Combine(directory, "manifest.json");
                    EnsureNoLink(path);
                    var manifest = PluginManifest.ParseFile(path) ?? throw new InvalidDataException("manifest.json 无法解析");
                    if (!PluginManifest.IsValidPluginId(manifest.Id) || !string.Equals(Path.GetFileName(directory), manifest.Id, StringComparison.Ordinal))
                        throw new InvalidDataException("目录名与插件 id 不一致");
                    var errors = manifest.Validate(_launcherVersion);
                    var official = IsOfficial(manifest, directory, path);
                    bool? configured = state is null ? null : state.Plugins.GetValueOrDefault(manifest.Id)?.Enabled ?? false;
                    rows.Add(new(manifest, directory, Hash(path), official, configured, Runtime?.Host?.IsLoaded(manifest.Id),
                        errors.Count == 0 ? null : string.Join("；", errors), HostAvailable));
                }
                catch (Exception ex) { warnings.Add($"{Path.GetFileName(directory)}：{ex.Message}"); }
            }
        }
        var kernel = Runtime?.Kernel?.Plugins.OrderBy(p => p.Descriptor.Kind).ThenBy(p => p.Descriptor.Name, StringComparer.Ordinal)
            .Select(PluginsPageKernelRow.FromRuntime).ToArray() ?? [];
        // 依赖计划（激活顺序 + 阻断原因 + 提示 + 被顶替）：内核解析结果直接展示，便于排查"为什么没跑"。
        var planText = Runtime?.Kernel is { } planKernel ? KernelPlanReport.ToText(planKernel.Plan()) : "";

        // 声明式面板：解析成视图模型交给页面渲染（HTML 面板仍由插件页/宿主处理）。
        var panels = new List<PluginsPagePanel>();
        if (Runtime?.Host is { } host)
        {
            foreach (var panel in host.Panels)
            {
                if (!panel.Declarative) continue;
                if (PluginViewParser.TryParseFile(panel.EntryPath, out var root, out var viewErrors))
                    panels.Add(new PluginsPagePanel(panel.PluginId, panel.Title, root, null));
                else
                    panels.Add(new PluginsPagePanel(panel.PluginId, panel.Title, null, string.Join("；", viewErrors)));
            }
        }

        return new(kernel, rows.OrderBy(p => p.Name, StringComparer.CurrentCulture).ToArray(),
            warnings, state?.PageTipShown != true, planText, panels);
    }

    public async Task<bool> SetEnabledAsync(PluginsPageInstalled expected, bool enabled, Func<Task<bool>> confirmThirdParty, CancellationToken ct = default)
    {
        var host = Runtime?.Host ?? throw new InvalidOperationException("应用尚未提供共享插件宿主，无法启停插件。");
        var accepted = false;
        if (enabled)
        {
            var state = ReadState();
            var previous = state.Plugins.GetValueOrDefault(expected.Id);
            accepted = previous?.DisclaimerAccepted == true && previous.Version == expected.Version;
            if (!expected.Official && !accepted)
            { if (!await confirmThirdParty()) return false; accepted = true; }
        }
        await _operations.WaitAsync(ct);
        try
        {
            return await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                var plugin = RequireUnchanged(expected);
                var state = ReadState();
                if (enabled)
                {
                    if (plugin.ValidationError is not null) throw new InvalidDataException(plugin.ValidationError);
                    if (!plugin.Official && !accepted) throw new InvalidOperationException("第三方插件尚未确认。");
                    var all = Scan().Plugins;
                    var resolution = PluginDependencyResolver.Resolve(all.Select(p => p.Manifest), id => id == plugin.Id || host.IsLoaded(id));
                    var blocker = PluginDependencyResolver.BlockReason(resolution, plugin.Id);
                    if (blocker is not null) throw new InvalidOperationException(blocker);
                    // Also reject a conflict declared only by an already-running plugin.
                    var conflict = all.Where(p => host.IsLoaded(p.Id)).Select(p => PluginDependencyResolver.BlockReason(resolution, p.Id)).FirstOrDefault(x => x is not null);
                    if (conflict is not null) throw new InvalidOperationException(conflict);
                    var error = host.Start(plugin.Manifest, plugin.Directory);
                    if (error is not null) throw new InvalidOperationException(error.Message);
                    if (!host.IsLoaded(plugin.Id)) throw new InvalidOperationException("插件宿主没有加载该插件。");
                }
                else { host.Stop(plugin.Id); if (host.IsLoaded(plugin.Id)) throw new InvalidOperationException("插件仍在运行。"); }
                var entry = state.Plugins.GetValueOrDefault(plugin.Id) ?? new PluginEntryState();
                entry.Enabled = enabled; entry.Version = plugin.Version;
                if (enabled && accepted) entry.DisclaimerAccepted = true;
                state.Plugins[plugin.Id] = entry;
                try { SaveState(state); } catch { if (enabled) host.Stop(plugin.Id); throw; }
                return true;
            }, ct);
        }
        finally { _operations.Release(); }
    }

    public async Task<bool> UninstallAsync(PluginsPageInstalled expected, Func<Task<bool>> confirm, CancellationToken ct = default)
    {
        var host = Runtime?.Host ?? throw new InvalidOperationException("应用尚未提供共享插件宿主，无法确认插件已停止。");
        if (!await confirm()) return false;
        await _operations.WaitAsync(ct);
        try
        {
            return await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                var plugin = RequireUnchanged(expected);
                var state = ReadState();
                host.Stop(plugin.Id);
                if (host.IsLoaded(plugin.Id)) throw new InvalidOperationException("插件仍在运行，未删除文件。");
                EnsureTreeHasNoLinks(plugin.Directory);
                var quarantine = Path.Combine(_pluginsRoot, ".removing-" + Guid.NewGuid().ToString("N"));
                System.IO.Directory.Move(plugin.Directory, quarantine);
                state.Plugins.Remove(plugin.Id);
                try { SaveState(state); }
                catch { System.IO.Directory.Move(quarantine, plugin.Directory); throw; }
                try { System.IO.Directory.Delete(quarantine, true); }
                catch (Exception ex) { throw new IOException($"插件已停止并移出安装列表，但文件清理失败：{quarantine}", ex); }
                return true;
            }, ct);
        }
        finally { _operations.Release(); }
    }

    public async Task<string> InstallAsync(string packagePath, CancellationToken ct = default)
    {
        await _operations.WaitAsync(ct);
        string? staging = null;
        try
        {
            return await Task.Run(() =>
            {
                var state = ReadState();
                EnsureNoLink(_pluginsRoot); EnsureNoLink(_unpackedRoot);
                System.IO.Directory.CreateDirectory(_pluginsRoot);
                staging = Path.Combine(_pluginsRoot, ".install-" + Guid.NewGuid().ToString("N"));
                System.IO.Directory.CreateDirectory(staging);
                using (var zip = ZipFile.OpenRead(packagePath))
                    foreach (var item in zip.Entries)
                    {
                        ct.ThrowIfCancellationRequested();
                        var relative = item.FullName.Replace('\\', '/');
                        if (relative.Split('/').Contains("..") || Path.IsPathRooted(relative) || (item.ExternalAttributes >> 16 & 0xf000) == 0xa000)
                            throw new InvalidDataException($"插件包含非法路径：{item.FullName}");
                        var destination = Path.GetFullPath(Path.Combine(staging, relative));
                        if (!destination.StartsWith(staging + Path.DirectorySeparatorChar, PathComparison)) throw new InvalidDataException("插件包路径越界。");
                        if (item.Name.Length == 0) { System.IO.Directory.CreateDirectory(destination); continue; }
                        System.IO.Directory.CreateDirectory(Path.GetDirectoryName(destination)!); item.ExtractToFile(destination);
                    }
                var manifestPath = Path.Combine(staging, "manifest.json");
                var manifest = PluginManifest.ParseFile(manifestPath) ?? throw new InvalidDataException("插件包缺少有效的根目录 manifest.json。");
                var errors = manifest.Validate(_launcherVersion);
                if (errors.Count > 0) throw new InvalidDataException(string.Join("；", errors));
                if (manifest.IsApi2)
                {
                    var integrity = PluginIntegrity.ParseFile(Path.Combine(staging, PluginIntegrity.FileName)) ?? throw new InvalidDataException("2.0 插件缺少 integrity.json。");
                    if (integrity.Id != manifest.Id || integrity.Version != manifest.Version) throw new InvalidDataException("插件完整性清单的 id/version 不一致。");
                    var mismatches = integrity.VerifyFiles(staging);
                    if (mismatches.Count > 0) throw new InvalidDataException(string.Join("；", mismatches));
                    if (integrity.Verify(out var reason) == PluginTrustState.Invalid) throw new InvalidDataException(reason);
                }
                var target = PluginDirectory(manifest.Id);
                if (System.IO.Directory.Exists(target) || File.Exists(target)) throw new IOException("该插件已经安装，请先卸载旧版本。");
                ct.ThrowIfCancellationRequested();
                System.IO.Directory.CreateDirectory(_unpackedRoot);
                var packs = Path.Combine(_pluginsRoot, "packs"); EnsureNoLink(packs); System.IO.Directory.CreateDirectory(packs);
                File.Copy(packagePath, Path.Combine(packs, manifest.Id + "-" + Guid.NewGuid().ToString("N") + ".mclplug"));
                System.IO.Directory.Move(staging, target);
                state.Plugins[manifest.Id] = new PluginEntryState { Version = manifest.Version };
                try { SaveState(state); } catch { System.IO.Directory.Move(target, staging); throw; }
                staging = null; return manifest.Name;
            }, ct);
        }
        finally
        {
            try { if (staging is not null && System.IO.Directory.Exists(staging)) System.IO.Directory.Delete(staging, true); }
            finally { _operations.Release(); }
        }
    }

    public async Task MarkDisclaimerShownAsync()
    {
        await _operations.WaitAsync();
        try { await Task.Run(() => { var state = ReadState(); state.PageTipShown = true; SaveState(state); }); }
        finally { _operations.Release(); }
    }

    private PluginsPageInstalled RequireUnchanged(PluginsPageInstalled expected)
    {
        var path = PluginDirectory(expected.Id);
        EnsureTreeHasNoLinks(path);
        var current = Scan().Plugins.SingleOrDefault(p => p.Id == expected.Id) ?? throw new IOException("插件已被删除或无法读取，请刷新列表。");
        if (current.Fingerprint != expected.Fingerprint || !string.Equals(current.Directory, path, PathComparison))
            throw new IOException("插件内容已更改，请刷新并重新确认。");
        return current;
    }
    private string PluginDirectory(string id)
    {
        if (!PluginManifest.IsValidPluginId(id)) throw new InvalidDataException("无效的插件 id。");
        EnsureNoLink(_pluginsRoot); EnsureNoLink(_unpackedRoot);
        return Path.GetFullPath(Path.Combine(_unpackedRoot, id));
    }
    private PluginStateFile ReadState()
    {
        EnsureNoLink(_pluginsRoot); EnsureNoLink(_stateFile);
        if (!File.Exists(_stateFile)) return new();
        var state = JsonSerializer.Deserialize<PluginStateFile>(File.ReadAllText(_stateFile), JsonOptions) ?? throw new InvalidDataException("plugin-state.json 为空");
        if (state.Plugins is null) throw new InvalidDataException("plugin-state.json 的 plugins 字段为空");
        return state;
    }
    private void SaveState(PluginStateFile state)
    {
        EnsureNoLink(_pluginsRoot); EnsureNoLink(_stateFile);
        System.IO.Directory.CreateDirectory(_pluginsRoot);
        var temporary = _stateFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(temporary, JsonSerializer.Serialize(state, JsonOptions)); File.Move(temporary, _stateFile, true); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    private static bool IsOfficial(PluginManifest manifest, string directory, string path)
    {
        if (!manifest.IsApi2) return manifest.VerifyOfficialSignature(path);
        var integrity = PluginIntegrity.ParseFile(Path.Combine(directory, PluginIntegrity.FileName));
        return integrity is not null && integrity.Id == manifest.Id && integrity.Version == manifest.Version
            && integrity.VerifyFiles(directory).Count == 0 && integrity.Verify(out _) == PluginTrustState.Verified;
    }
    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
    private static StringComparison PathComparison => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    private static void EnsureNoLink(string path)
    { if ((File.Exists(path) || System.IO.Directory.Exists(path)) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new IOException($"不支持符号链接路径：{path}"); }
    private static void EnsureTreeHasNoLinks(string directory)
    {
        EnsureNoLink(directory);
        foreach (var path in System.IO.Directory.EnumerateFileSystemEntries(directory))
        { EnsureNoLink(path); if (System.IO.Directory.Exists(path)) EnsureTreeHasNoLinks(path); }
    }
    private sealed class PluginStateFile
    {
        [JsonPropertyName("plugins")] public Dictionary<string, PluginEntryState> Plugins { get; set; } = new(StringComparer.Ordinal);
        [JsonPropertyName("pageTipShown")] public bool PageTipShown { get; set; }
        [JsonExtensionData] public Dictionary<string, JsonElement>? Other { get; set; }
    }
    private sealed class PluginEntryState
    {
        [JsonPropertyName("enabled")] public bool Enabled { get; set; }
        [JsonPropertyName("disclaimerAccepted")] public bool DisclaimerAccepted { get; set; }
        [JsonPropertyName("version")] public string Version { get; set; } = "";
        [JsonExtensionData] public Dictionary<string, JsonElement>? Other { get; set; }
    }
}
