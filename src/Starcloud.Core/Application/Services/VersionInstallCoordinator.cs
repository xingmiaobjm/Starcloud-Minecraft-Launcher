using Starcloud.Core.Application.Contracts;
using Starcloud.Core.Services;

namespace Starcloud.Core.Application.Services;

/// <summary>
/// 下载详情页的安装用例适配器：原版 → Java 判定 → 加载器 → 实例挂接。
/// 页面只提交 VersionInstallRequest，不再直接调用具体安装服务。
/// 每次安装都登记到任务中心（可在任务页面看到阶段/进度，并支持取消）。
/// </summary>
public sealed class VersionInstallCoordinator(
    Func<LauncherSettings> settings,
    InstallerService installer,
    ForgeInstallerService forge) : IVersionInstallCoordinator
{
    public bool IsInstalled(string dotMinecraft, string instanceId) =>
        installer.IsInstalled(dotMinecraft, instanceId);

    public int CountInstalledCopies(string dotMinecraft, string instanceId) =>
        installer.CountInstalledCopies(dotMinecraft, instanceId);

    public string NextInstanceId(string dotMinecraft, string instanceId) =>
        installer.UniqueVersionId(dotMinecraft, instanceId);

    public async Task<VersionInstallResult> InstallAsync(
        VersionInstallRequest request,
        IProgress<BatchProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(request.MinecraftVersion);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.VersionUrl);

        var current = settings();
        var dotMc = current.DotMinecraft;
        var mcVersion = request.MinecraftVersion;
        var instanceId = string.IsNullOrWhiteSpace(request.InstanceId)
            ? installer.IsInstalled(dotMc, mcVersion)
                ? installer.UniqueVersionId(dotMc, mcVersion)
                : mcVersion
            : request.InstanceId!;

        var task = TaskCenterService.Instance.Begin($"安装版本 {instanceId}");
        task.CanCancel = true;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, task.Cts.Token);
        var tracked = new TaskCenterProgress(task, progress);
        tracked.PlanSteps("下载原版 json 文件", "下载原版支持库文件", "下载原版资源文件");
        if (request.Loader is { } planned) PlanLoaderSteps(tracked, planned);
        try
        {
            await installer.InstallVanillaAsync(instanceId, request.VersionUrl, current, tracked, linked.Token);

            string? loaderId = null;
            if (request.Loader is { } loader)
                loaderId = (await InstallLoaderCoreAsync(mcVersion, loader, instanceId, tracked, linked.Token)).LoaderId;

            TaskCenterService.Instance.Complete(task, $"版本 {instanceId} 已就绪");
            return new VersionInstallResult(instanceId, loaderId);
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

    public async Task<VersionInstallResult> InstallLoaderAsync(
        string mcVersion,
        LoaderSelection loader,
        string? targetInstanceId = null,
        IProgress<BatchProgress>? progress = null,
        CancellationToken ct = default)
    {
        var task = TaskCenterService.Instance.Begin($"安装加载器 {loader.Kind} {loader.Version}");
        task.CanCancel = true;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, task.Cts.Token);
        var tracked = new TaskCenterProgress(task, progress);
        PlanLoaderSteps(tracked, loader);
        try
        {
            var result = await InstallLoaderCoreAsync(mcVersion, loader, targetInstanceId, tracked, linked.Token);
            TaskCenterService.Instance.Complete(task, $"{loader.Kind} {loader.Version} 已就绪");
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

    private async Task<VersionInstallResult> InstallLoaderCoreAsync(
        string mcVersion,
        LoaderSelection loader,
        string? targetInstanceId,
        IProgress<BatchProgress>? progress,
        CancellationToken ct)
    {
        var current = settings();
        var dotMc = current.DotMinecraft;
        if (!installer.IsInstalled(dotMc, mcVersion))
            throw new InvalidOperationException($"原版 {mcVersion} 尚未安装，无法挂加载器。");

        var javaMajor = 8;
        try
        {
            var version = await installer.LoadVersionAsync(dotMc, mcVersion, ct);
            javaMajor = JavaRequirement.Resolve(mcVersion, version.JavaVersion);
        }
        catch
        {
            // 读取失败按 Java 8 兜底；Forge/NeoForge 安装器会自行补齐运行时。
        }

        switch (loader.Kind.ToLowerInvariant())
        {
            case "fabric":
            {
                var id = targetInstanceId ?? $"fabric-loader-{loader.Version}-{mcVersion}";
                await installer.InstallFabricCompatibleAsync(mcVersion, loader.Version,
                    current, progress, ct, targetId: id);
                return new VersionInstallResult(id, id);
            }
            case "legacyfabric":
            {
                var id = targetInstanceId ?? $"fabric-loader-{loader.Version}-{mcVersion}";
                await installer.InstallLegacyFabricAsync(mcVersion, loader.Version,
                    current, progress, ct, targetId: id);
                return new VersionInstallResult(id, id);
            }
            case "quilt":
            {
                var id = targetInstanceId ?? $"quilt-loader-{loader.Version}-{mcVersion}";
                await installer.InstallQuiltAsync(mcVersion, loader.Version,
                    current, progress, ct, targetId: id);
                return new VersionInstallResult(id, id);
            }
            case "forge":
            {
                var installed = await forge.InstallViaInstallerAsync(
                    ForgeInstallerService.ForgeInstallerUrl(mcVersion, loader.Version),
                    mcVersion, javaMajor, current, progress, ct);
                if (targetInstanceId is { Length: > 0 })
                {
                    var reporter = progress as ITaskStepReporter;
                    const string attachStage = "挂接 Forge 到实例";
                    reporter?.StartStep(attachStage);
                    AttachLoader(dotMc, mcVersion, loader.Version, installed, targetInstanceId, isNeoForge: false);
                    reporter?.CompleteStep(attachStage);
                }
                var loaderId = installed ?? $"{mcVersion}-forge-{loader.Version}";
                return new VersionInstallResult(targetInstanceId ?? mcVersion, loaderId);
            }
            case "neoforge":
            {
                var installed = await forge.InstallViaInstallerAsync(
                    ForgeInstallerService.NeoForgeInstallerUrl(mcVersion, loader.Version),
                    mcVersion, javaMajor, current, progress, ct);
                if (targetInstanceId is { Length: > 0 })
                {
                    var reporter = progress as ITaskStepReporter;
                    const string attachStage = "挂接 NeoForge 到实例";
                    reporter?.StartStep(attachStage);
                    AttachLoader(dotMc, mcVersion, loader.Version, installed, targetInstanceId, isNeoForge: true);
                    reporter?.CompleteStep(attachStage);
                }
                var loaderId = installed ?? $"neoforge-{loader.Version}";
                return new VersionInstallResult(targetInstanceId ?? mcVersion, loaderId);
            }
            default:
                throw new InvalidOperationException($"不支持的加载器：{loader.Kind}");
        }
    }

    private static string LoaderLabel(LoaderSelection loader) => loader.Kind.ToLowerInvariant() switch
    {
        "forge" => "Forge",
        "neoforge" => "NeoForge",
        "fabric" => "Fabric",
        "legacyfabric" => "Legacy Fabric",
        "quilt" => "Quilt",
        _ => loader.Kind,
    };

    /// <summary>按加载器类型预登记真实会执行的步骤（未开始显示为等待，不编造不存在的步骤）。</summary>
    private static void PlanLoaderSteps(ITaskStepReporter reporter, LoaderSelection loader)
    {
        var label = LoaderLabel(loader);
        switch (loader.Kind.ToLowerInvariant())
        {
            case "fabric":
            case "quilt":
            case "legacyfabric":
                reporter.PlanSteps(
                    $"下载 {label} 配置",
                    $"下载 {label} 支持库文件",
                    "检查游戏资源文件");
                break;
            case "forge":
            case "neoforge":
                reporter.PlanSteps($"下载 {label} 安装器", $"分析 {label} 安装包");
                break;
        }
    }

    private void AttachLoader(string dotMc, string mcVersion, string build, string? installed,
        string instanceId, bool isNeoForge)
    {
        try
        {
            var loaderId = installed;
            if (string.IsNullOrEmpty(loaderId) || !installer.IsInstalled(dotMc, loaderId))
                loaderId = isNeoForge ? $"neoforge-{build}" : $"{mcVersion}-forge-{build}";
            if (!installer.IsInstalled(dotMc, loaderId)) return;

            InstanceLayout.AttachInheritedVersion(dotMc, instanceId, loaderId);
            VersionVisibility.MarkDependency(dotMc, loaderId);
        }
        catch (Exception ex)
        {
            LauncherLog.Write("forge", $"挂接实例失败（{instanceId}）：{ex.Message}");
        }
    }
}
