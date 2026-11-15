using Starcloud.Core.Application.Contracts;
using Starcloud.Core.Services;

namespace Starcloud.Core.Application.Services;

/// <summary>
/// 下载详情页的安装用例适配器：原版 → Java 判定 → 加载器 → 实例挂接。
/// 页面只提交 VersionInstallRequest，不再直接调用具体安装服务。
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

        await installer.InstallVanillaAsync(instanceId, request.VersionUrl, current, progress, ct);

        string? loaderId = null;
        if (request.Loader is { } loader)
            loaderId = (await InstallLoaderAsync(mcVersion, loader, instanceId, progress, ct)).LoaderId;

        return new VersionInstallResult(instanceId, loaderId);
    }

    public async Task<VersionInstallResult> InstallLoaderAsync(
        string mcVersion,
        LoaderSelection loader,
        string? targetInstanceId = null,
        IProgress<BatchProgress>? progress = null,
        CancellationToken ct = default)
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
                    AttachLoader(dotMc, mcVersion, loader.Version, installed, targetInstanceId, isNeoForge: false);
                var loaderId = installed ?? $"{mcVersion}-forge-{loader.Version}";
                return new VersionInstallResult(targetInstanceId ?? mcVersion, loaderId);
            }
            case "neoforge":
            {
                var installed = await forge.InstallViaInstallerAsync(
                    ForgeInstallerService.NeoForgeInstallerUrl(mcVersion, loader.Version),
                    mcVersion, javaMajor, current, progress, ct);
                if (targetInstanceId is { Length: > 0 })
                    AttachLoader(dotMc, mcVersion, loader.Version, installed, targetInstanceId, isNeoForge: true);
                var loaderId = installed ?? $"neoforge-{loader.Version}";
                return new VersionInstallResult(targetInstanceId ?? mcVersion, loaderId);
            }
            default:
                throw new InvalidOperationException($"不支持的加载器：{loader.Kind}");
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
