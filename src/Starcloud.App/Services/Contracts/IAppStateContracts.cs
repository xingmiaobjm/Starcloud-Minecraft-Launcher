using Starcloud.App.ViewModels;
using Starcloud.Core.Services;

namespace Starcloud.App.Services.Contracts;

/// <summary>首页/版本页快照：版本、账户、目录、警告一次构建。</summary>
public interface IVersionSnapshotService
{
    Task<LauncherSnapshot> GetAsync();
}

/// <summary>本地版本 CRUD：删除、实例配置读写、置顶/收藏。</summary>
public interface IVersionManagementService
{
    Task DeleteAsync(LocalVersionItem item);
    Task<VersionProfile> ReadProfileAsync(LocalVersionItem item);
    Task UpdateProfileAsync(LocalVersionItem item, Action<VersionProfile> update);
    Task SetFlagAsync(LocalVersionItem item, bool favorite);
    Task<Starcloud.Core.Services.PreflightReport> CheckFilesAsync(LocalVersionItem item);
    Task RepairFilesAsync(LocalVersionItem item, IProgress<Starcloud.Core.Services.BatchProgress> progress,
        CancellationToken ct);
}

/// <summary>本地版本列表快照（与 UI ViewModel 解耦前保留在 App.Services 命名空间）。</summary>
public sealed record LauncherSnapshot(
    string Directory,
    IReadOnlyList<string> Directories,
    IReadOnlyList<LocalVersionItem> Versions,
    IReadOnlyList<StoredAccount> Accounts,
    string? LastVersion,
    string AccountMode,
    string HomeMode,
    string? Warning);
