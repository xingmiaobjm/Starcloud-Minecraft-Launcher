using Starcloud.App.ViewModels;
using Starcloud.Core.Services;

namespace Starcloud.App.Services.Contracts;

/// <summary>设置读写用例：页面不直接碰 AppServices 的磁盘细节。</summary>
public interface ISettingsStore
{
    LauncherSettings Current { get; }
    event Action? Changed;

    Task<LauncherSettings> ReadAsync();
    Task UpdateAsync(Action<LauncherSettings> update);
    Task SaveSelectionAsync(string root, string instanceId);
    Task SelectAccountAsync(string mode, string? uuid);
    Task ChangeDirectoryAsync(string path);
    Task SetHomeModeAsync(string mode);
}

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
