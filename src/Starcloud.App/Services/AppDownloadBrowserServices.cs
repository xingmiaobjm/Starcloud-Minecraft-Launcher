using Avalonia.Controls;
using Starcloud.App.Services.Contracts;
using Starcloud.App.ViewModels;
using Starcloud.App.Views.Shared;
using Starcloud.Core.Application.Contracts;
using Starcloud.Stellaria.Kernel.Contracts;
using Starcloud.Core.Models;
using Starcloud.Core.Services;

namespace Starcloud.App.Services;

/// <summary>
/// 下载页契约的组合根实现：把契约接到现有 Core 服务与 UI 流程。
/// 具体服务（ModrinthService、MrPackFlow）与 LauncherUi 只在这里出现，页面只认契约。
/// </summary>
internal sealed class AppDownloadBrowserServices(AppServices services) : IDownloadBrowserServices
{
    private IVersionCatalog? _versions;
    private IVersionInstallCoordinator? _installer;
    private IContentSearchService? _search;
    private ITranslationEngine? _translation;
    private IIconCache? _icons;
    private ModSummaryTranslationService? _summaries;

    public IAppRuntime Runtime => services.Runtime;

    public IVersionCatalog Versions => _versions ??= new LazyVersionCatalog(services);

    public ILoaderOptionCatalog LoaderOptions => services.LoaderOptions;

    public IVersionInstallCoordinator Installer => _installer ??= new LazyInstaller(services);

    // 搜索服务懒创建：首次搜索时才构造 Modrinth/CurseForge（DownloadService 在初始化后才就绪）。
    public IContentSearchService Search => _search ??= new AppContentSearch(
        () => new ModrinthService(services.Download, services.ResourceCache),
        () => new CurseForgeService(services.Download, () => services.Settings, services.ResourceCache));

    // 内核契约同样懒解析（下载页构造可能早于内核初始化）。
    public ITranslationEngine Translation => _translation ??= services.Kernel.Get<ITranslationEngine>();
    public IIconCache Icons => _icons ??= services.Kernel.Get<IIconCache>();

    public async Task<IReadOnlyDictionary<string, string>> TranslateSummariesAsync(string source,
        IReadOnlyList<(string Id, string? Original)> items, CancellationToken ct)
    {
        var summaries = _summaries ??= new ModSummaryTranslationService(services.Download, () => services.Settings);
        return await summaries.TranslateManyAsync(source, items, ct);
    }

    public ISettingsStore Settings => services.SettingsStore;

    public IContentDownloadSessionFactory ContentSessions => services.ContentDownloads;

    public IContentDownloadHost ContentHost => services.ContentDownloadHost;

    // 组合根知道 concrete 服务与 UI 流程（MrPackFlow），页面只认契约。
    public IModpackImportService Modpacks { get; } = new AppModpackImportService(services);

    public Func<LocalVersionItem?> SelectedTarget { get; } = () => TryState()?.SelectedVersion;

    public Func<Task> RefreshLauncher { get; } = () => TryState()?.RefreshAsync() ?? Task.CompletedTask;

    // LauncherUi.State 在未初始化时会抛；下载页构造可能早于初始化（headless 测试），
    // 此时没有选中版本可给、也无需刷新首页，安全回落而不是让页面拿到异常。
    private static LauncherViewModel? TryState()
    {
        try { return LauncherUi.State; }
        catch (InvalidOperationException) { return null; }
    }

    /// <summary>
    /// 双来源搜索包装：source 分派 Modrinth / CurseForge。CurseForge 没有 Modrinth 的 slug 分类体系，
    /// categoryFilter 只在 Modrinth 生效（与 WinUI 版行为一致）。
    /// </summary>
    private sealed class AppContentSearch(Func<ModrinthService> modrinth, Func<CurseForgeService> curse) : IContentSearchService
    {
        private ModrinthService? _mods;
        private CurseForgeService? _curse;
        private ModrinthService Mods => _mods ??= modrinth();
        private CurseForgeService Curse => _curse ??= curse();

        private static bool IsCurse(string source) =>
            string.Equals(source, ContentSourceIds.CurseForge, StringComparison.OrdinalIgnoreCase);

        public Task<ModrinthSearchResult> SearchAsync(string source, string query, string category, string? loader,
            string? gameVersion, int offset, int limit, string index, string? categoryFilter, bool forceRefresh,
            CancellationToken ct) => IsCurse(source)
            ? Curse.SearchAsync(query, category, loader, gameVersion, offset: offset, limit: limit, index: index,
                ct: ct, forceRefresh: forceRefresh)
            : Mods.SearchAsync(query, category, loader, gameVersion, offset: offset, limit: limit, index: index,
                category: categoryFilter, ct: ct, forceRefresh: forceRefresh);

        public bool TryReadCachedSearch(string source, string kind, string? loader, string? gameVersion,
            out ModrinthSearchResult? result) => IsCurse(source)
            ? Curse.TryReadCachedSearch(kind, loader, gameVersion, out result)
            : Mods.TryReadCachedSearch(kind, loader, gameVersion, out result);

        public bool LastSearchFromCache(string source) =>
            IsCurse(source) ? Curse.LastSearchFromCache : Mods.LastSearchFromCache;

        public Task<IReadOnlyList<ModrinthCategory>> GetCategoriesAsync(CancellationToken ct) => Mods.GetCategoriesAsync(ct);
    }

    private sealed class AppModpackImportService(AppServices services) : IModpackImportService
    {
        public Task<string> ImportAsync(string packPath, Window owner, CancellationToken ct) =>
            MrPackFlow.ImportAsync(packPath, owner, services, ct);
    }

    // 内核契约要等插件激活（内核初始化）后才可解析，而 VM/页面构造可能早于初始化；
    // 所以在首次调用成员时再 Kernel.Get 并缓存，行为与 AppServices.LoaderOptions 的懒解析一致。
    private sealed class LazyVersionCatalog(AppServices services) : IVersionCatalog
    {
        private IVersionCatalog? _inner;
        private IVersionCatalog Inner => _inner ??= services.Kernel.Get<IVersionCatalog>();

        public string DisplayName => Inner.DisplayName;
        public Task<MinecraftManifest> GetManifestAsync(bool forceRefresh, CancellationToken ct = default) =>
            Inner.GetManifestAsync(forceRefresh, ct);
        public IReadOnlyList<InstalledVersionInfo> ListInstalled(string dotMinecraft) => Inner.ListInstalled(dotMinecraft);
        public bool LastLoadFromCache => Inner.LastLoadFromCache;
    }

    private sealed class LazyInstaller(AppServices services) : IVersionInstallCoordinator
    {
        private IVersionInstallCoordinator? _inner;
        private IVersionInstallCoordinator Inner => _inner ??= services.Kernel.Get<IVersionInstallCoordinator>();

        public bool IsInstalled(string dotMinecraft, string instanceId) => Inner.IsInstalled(dotMinecraft, instanceId);
        public int CountInstalledCopies(string dotMinecraft, string instanceId) => Inner.CountInstalledCopies(dotMinecraft, instanceId);
        public string NextInstanceId(string dotMinecraft, string instanceId) => Inner.NextInstanceId(dotMinecraft, instanceId);
        public Task<VersionInstallResult> InstallAsync(VersionInstallRequest request, IProgress<BatchProgress>? progress = null,
            CancellationToken ct = default) => Inner.InstallAsync(request, progress, ct);
        public Task<VersionInstallResult> InstallLoaderAsync(string mcVersion, LoaderSelection loader,
            string? targetInstanceId = null, IProgress<BatchProgress>? progress = null, CancellationToken ct = default) =>
            Inner.InstallLoaderAsync(mcVersion, loader, targetInstanceId, progress, ct);
    }
}
