using Avalonia.Controls;
using Starcloud.App.ViewModels;
using Starcloud.Core.Application.Contracts;
using Starcloud.Core.Kernel.Contracts;
using Starcloud.Core.Services;

namespace Starcloud.App.Services.Contracts;

/// <summary>
/// 下载页（原版列表 + 社区资源浏览）的用例边界。页面与 ViewModel 只依赖本契约，
/// 不接触 AppServices、ModrinthService、MrPackFlow 等具体服务与 UI 流程；
/// 实现由组合根通过 AppDownloadBrowserServices 提供。
/// </summary>
public interface IDownloadBrowserServices
{
    /// <summary>保证服务图就绪（下载页取数前的初始化入口）。</summary>
    IAppRuntime Runtime { get; }

    /// <summary>官方版本清单目录（含 LastLoadFromCache 缓存标记）。</summary>
    IVersionCatalog Versions { get; }

    /// <summary>加载器构建目录：缓存读取 + 网络刷新。</summary>
    ILoaderOptionCatalog LoaderOptions { get; }

    /// <summary>版本安装用例：IsInstalled / CountInstalledCopies / InstallAsync 已在契约上。</summary>
    IVersionInstallCoordinator Installer { get; }

    /// <summary>社区资源搜索（Modrinth）。</summary>
    IContentSearchService Search { get; }

    /// <summary>启动器设置（Current.DotMinecraft 等），不暴露磁盘细节。</summary>
    ISettingsStore Settings { get; }

    /// <summary>内容下载窗口的会话工厂与宿主。</summary>
    IContentDownloadSessionFactory ContentSessions { get; }
    IContentDownloadHost ContentHost { get; }

    /// <summary>整合包导入用例。</summary>
    IModpackImportService Modpacks { get; }

    /// <summary>当前首页选中的安装目标版本；启动器尚未初始化时返回 null。</summary>
    Func<LocalVersionItem?> SelectedTarget { get; }

    /// <summary>安装完成后刷新首页版本列表。</summary>
    Func<Task> RefreshLauncher { get; }
}

/// <summary>社区资源搜索用例：页面/ViewModel 不直接 new ModrinthService。</summary>
public interface IContentSearchService
{
    Task<ModrinthSearchResult> SearchAsync(string query, string category, string? loader, string? gameVersion,
        int offset, int limit, string index, string? categoryFilter, bool forceRefresh, CancellationToken ct);

    Task<IReadOnlyList<ModrinthCategory>> GetCategoriesAsync(CancellationToken ct);
}

/// <summary>整合包导入用例（.mrpack/.zip）；owner 是承载导入进度窗口的宿主窗口。</summary>
public interface IModpackImportService
{
    Task<string> ImportAsync(string packPath, Window owner, CancellationToken ct);
}
