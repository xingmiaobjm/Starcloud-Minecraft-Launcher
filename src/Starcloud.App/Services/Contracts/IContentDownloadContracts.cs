using Starcloud.Core.Services;

namespace Starcloud.App.Services.Contracts;

public sealed record ContentDownloadDependency(ModrinthVersion Version, string Title);
public sealed record ContentDownloadDependencyPlan(IReadOnlyList<ContentDownloadDependency> Downloads, IReadOnlyList<string> Errors);

/// <summary>
/// 内容下载窗口的用例边界。窗口只依赖本契约，不接触 AppServices、ModrinthService、
/// ContentLibraryService 等具体服务；实现由组合根通过 <see cref="IContentDownloadSessionFactory"/> 提供。
/// </summary>
public interface IContentDownloadSession
{
    /// <summary>资源来源（ContentSourceIds.Modrinth / CurseForge）；窗口切换来源时改写并重搜。</summary>
    string Source { get; set; }

    string Kind { get; }
    string VersionId { get; }
    string? MinecraftVersion { get; }
    string? Loader { get; }
    IReadOnlyList<string> InstalledPaths { get; }

    string TargetDirectory();
    void ValidateTarget();
    string? CompatibilityWarning(ModrinthVersion version);

    /// <summary>读取真实版本端点（Modrinth 按 id；CurseForge 按 projectId+fileId），补齐嵌套文件哈希。</summary>
    Task<ModrinthVersion> ReadVersionAsync(string projectId, string id, CancellationToken ct);
    Task<DependencyReport> CheckDependenciesAsync(ModrinthVersion version, IReadOnlyCollection<string>? extra, CancellationToken ct);
    Task<ContentDownloadDependencyPlan> PlanDependenciesAsync(ModrinthVersion root, IReadOnlyList<MissingDependency> missing, CancellationToken ct);
    Task<LibraryEntry> DownloadAsync(ModrinthHit hit, ModrinthVersion version, ModrinthFile file, string kind, CancellationToken ct);
    Task<string> InstallAsync(LibraryEntry entry, string? save, CancellationToken ct);

    bool TryReadCachedSearch(out ModrinthSearchResult? result);
    Task<ModrinthSearchResult> SearchAsync(string query, bool forceRefresh, int offset, int limit, CancellationToken ct);
    Task<IReadOnlyList<ModrinthVersion>> ListProjectVersionsAsync(string projectId, CancellationToken ct);
    Task<IReadOnlyList<ModrinthProject>> GetProjectsAsync(IReadOnlyCollection<string> ids, CancellationToken ct);
    Task<IReadOnlyList<SaveInfo>> ListSavesAsync(CancellationToken ct);
    string ContentDirectoryFor(string kind);
    bool HasShaderLoaderForTarget();
}

/// <summary>由组合根创建会话；窗口不 new 具体实现，也不持有 AppServices。</summary>
public interface IContentDownloadSessionFactory
{
    IContentDownloadSession Create(string kind, string versionId, string? loader, string? mcVersion);
}

/// <summary>内容窗口需要的宿主能力：初始化与原始文件下载。</summary>
public interface IContentDownloadHost
{
    Task EnsureInitializedAsync(CancellationToken ct);
    Task DownloadFileAsync(string url, string destFile, string? sha1, CancellationToken ct);
}
