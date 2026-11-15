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

        var javaMajor = 8;
        try
        {
            var version = await installer.LoadVersionAsync(dotMc, instanceId, ct);
            javaMajor = JavaRequirement.Resolve(mcVersion, version.JavaVersion);
        }
        catch
        {
            // 读取失败按 Java 8 兜底；Forge/NeoForge 安装器会自行补齐运行时。
        }

        string? loaderId = null;
        if (request.Loader is { } loader)
        {
            switch (loader.Kind.ToLowerInvariant())
            {
                case "fabric":
                    await installer.InstallFabricCompatibleAsync(mcVersion, loader.Version,
                        current, progress, ct, targetId: instanceId);
                    loaderId = instanceId;
                    break;
                case "legacyfabric":
                    await installer.InstallLegacyFabricAsync(mcVersion, loader.Version,
                        current, progress, ct, targetId: instanceId);
                    loaderId = instanceId;
                    break;
                case "quilt":
                    await installer.InstallQuiltAsync(mcVersion, loader.Version,
                        current, progress, ct, targetId: instanceId);
                    loaderId = instanceId;
                    break;
                case "forge":
                    loaderId = await forge.InstallViaInstallerAsync(
                        ForgeInstallerService.ForgeInstallerUrl(mcVersion, loader.Version),
                        mcVersion, javaMajor, current, progress, ct);
                    AttachLoader(dotMc, mcVersion, loader.Version, loaderId, instanceId, isNeoForge: false);
                    break;
                case "neoforge":
                    loaderId = await forge.InstallViaInstallerAsync(
                        ForgeInstallerService.NeoForgeInstallerUrl(mcVersion, loader.Version),
                        mcVersion, javaMajor, current, progress, ct);
                    AttachLoader(dotMc, mcVersion, loader.Version, loaderId, instanceId, isNeoForge: true);
                    break;
                default:
                    throw new InvalidOperationException($"不支持的加载器：{loader.Kind}");
            }
        }

        return new VersionInstallResult(instanceId, loaderId);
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
