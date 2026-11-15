using Starcloud.Core.Services;

namespace Starcloud.Core.Application.Contracts;

/// <summary>
/// 一个加载器的可选构建。Builds 为 null 表示尚未读取（UI 显示“获取中…”）；
/// 空数组表示确实没有可用构建。
/// </summary>
public sealed record LoaderOption(
    string Kind,
    string DisplayName,
    IReadOnlyList<LoaderBuild>? Builds);

/// <summary>用户在下载详情页选中的加载器。</summary>
public sealed record LoaderSelection(string Kind, string Version);

/// <summary>安装一个版本（可同时安装一个加载器）的请求。</summary>
public sealed record VersionInstallRequest(
    string MinecraftVersion,
    string VersionUrl,
    string? InstanceId = null,
    LoaderSelection? Loader = null);

/// <summary>安装结果：实际创建的实例目录名，以及加载器版本目录（如果有）。</summary>
public sealed record VersionInstallResult(string InstanceId, string? LoaderId);

/// <summary>加载器构建目录：缓存读取和网络刷新分开，UI 可以先显示缓存。</summary>
public interface ILoaderOptionCatalog
{
    IReadOnlyList<LoaderOption> ReadCached(string mcVersion);

    Task<IReadOnlyList<LoaderOption>> FetchAsync(string mcVersion, CancellationToken ct = default);
}

/// <summary>
/// UI 侧的版本安装用例：原版 + 加载器 + 副本命名 + Java 判定都在内部完成，
/// 页面不需要认识 InstallerService / ForgeInstallerService。
/// </summary>
public interface IVersionInstallCoordinator
{
    bool IsInstalled(string dotMinecraft, string instanceId);

    int CountInstalledCopies(string dotMinecraft, string instanceId);

    string NextInstanceId(string dotMinecraft, string instanceId);

    Task<VersionInstallResult> InstallAsync(
        VersionInstallRequest request,
        IProgress<BatchProgress>? progress = null,
        CancellationToken ct = default);

    /// <summary>
    /// 只安装/挂接一个加载器到已存在的原版版本；供整合包导入等“先解包、后装依赖”的流程复用。
    /// Fabric/Quilt 直接写到 targetInstanceId（为空则生成标准 id）；Forge/NeoForge 返回 installer 产物 id。
    /// </summary>
    Task<VersionInstallResult> InstallLoaderAsync(
        string mcVersion,
        LoaderSelection loader,
        string? targetInstanceId = null,
        IProgress<BatchProgress>? progress = null,
        CancellationToken ct = default);
}
