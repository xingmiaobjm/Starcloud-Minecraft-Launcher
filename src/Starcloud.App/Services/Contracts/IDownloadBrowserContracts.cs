using Avalonia.Controls;
using Starcloud.App.ViewModels;
using Starcloud.Core.Application.Contracts;
using Starcloud.Stellaria.Kernel.Contracts;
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

    /// <summary>社区资源搜索（Modrinth / CurseForge 双来源）。</summary>
    IContentSearchService Search { get; }

    /// <summary>搜索词翻译（中文 → 英文；两个来源的项目名都是英文）。</summary>
    ITranslationEngine Translation { get; }

    /// <summary>远程图标磁盘缓存：列表图标后台补齐，避免每次直连 CDN。</summary>
    IIconCache Icons { get; }

    /// <summary>搜索结果简介批量中文翻译；无译文或未启用时返回空表（界面保留英文）。</summary>
    Task<IReadOnlyDictionary<string, string>> TranslateSummariesAsync(string source,
        IReadOnlyList<(string Id, string? Original)> items, CancellationToken ct);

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

/// <summary>社区资源搜索用例：页面/ViewModel 不直接 new ModrinthService / CurseForgeService。</summary>
public interface IContentSearchService
{
    /// <summary>按来源分派搜索；source 取 <see cref="ContentSourceIds.Modrinth"/> / <see cref="ContentSourceIds.CurseForge"/>。</summary>
    Task<ModrinthSearchResult> SearchAsync(string source, string query, string category, string? loader,
        string? gameVersion, int offset, int limit, string index, string? categoryFilter, bool forceRefresh, CancellationToken ct);

    /// <summary>只读缓存（绝不联网）：按来源读取对应筛选条件的默认列表。</summary>
    bool TryReadCachedSearch(string source, string kind, string? loader, string? gameVersion, out ModrinthSearchResult? result);

    /// <summary>该来源上次搜索是否命中磁盘缓存。</summary>
    bool LastSearchFromCache(string source);

    Task<IReadOnlyList<ModrinthCategory>> GetCategoriesAsync(CancellationToken ct);
}

/// <summary>整合包导入用例（.mrpack/.zip）；owner 是承载导入进度窗口的宿主窗口。</summary>
public interface IModpackImportService
{
    Task<string> ImportAsync(string packPath, Window owner, CancellationToken ct);
}
