using Starcloud.App.ViewModels;
using Starcloud.Core.Services;

namespace Starcloud.App.Services.Contracts;

/// <summary>首页/版本页快照：版本、账户、目录、警告一次构建。</summary>
public interface IVersionSnapshotService
{
    Task<LauncherSnapshot> GetAsync();
}

/// <summary>本地版本 CRUD：删除、重命名/复制、实例配置读写、置顶/收藏、文件校验补全。</summary>
public interface IVersionManagementService
{
    Task DeleteAsync(LocalVersionItem item);
    Task<VersionProfile> ReadProfileAsync(LocalVersionItem item);
    Task UpdateProfileAsync(LocalVersionItem item, Action<VersionProfile> update);
    Task SetFlagAsync(LocalVersionItem item, bool favorite);
    Task<Starcloud.Core.Services.PreflightReport> CheckFilesAsync(LocalVersionItem item);
    Task RepairFilesAsync(LocalVersionItem item, IProgress<Starcloud.Core.Services.BatchProgress> progress,
        CancellationToken ct);

    /// <summary>重命名/复制前的源信息采集（对话框数据 + 校验基准）。</summary>
    Task<LocalVersionOperationSource> CaptureLocalVersionOperationAsync(LocalVersionItem item);

    /// <summary>应用重命名/复制；confirmed 必须为 true，未确认调用直接失败。</summary>
    Task ApplyLocalVersionOperationAsync(LocalVersionOperationSource source, string newId,
        bool copy, bool copyContent, bool confirmed);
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
    string? Warning)
{
    /// <summary>版本页是否显示已隐藏版本（随设置持久化）</summary>
    public bool ShowHiddenVersions { get; init; }

    /// <summary>当前目录下被用户隐藏的版本数量（用于空列表提示）</summary>
    public int UserHiddenVersionCount { get; init; }
}
