using Avalonia.Headless.XUnit;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Starcloud.App.Services.Contracts;
using Starcloud.App.ViewModels;
using Starcloud.App.Views;
using Starcloud.Core.Application.Contracts;
using Starcloud.Stellaria.Kernel.Contracts;
using Starcloud.Core.Models;
using Starcloud.Core.Services;
using Xunit;

namespace Starcloud.App.Tests;

/// <summary>下载页契约 seam：ViewModel 只依赖 IDownloadBrowserServices，fake 不碰磁盘/网络。</summary>
public class DownloadBrowserContractTests
{
    private static MinecraftManifest Manifest() => new()
    {
        Latest = new ManifestLatest { Release = "1.20.4", Snapshot = "24w03a" },
        Versions =
        [
            new ManifestVersion { Id = "1.20.4", Type = "release", Url = "https://mc/1.20.4", ReleaseTime = "2023-12-07T10:19:06+00:00" },
            new ManifestVersion { Id = "24w03a", Type = "snapshot", Url = "https://mc/24w03a", ReleaseTime = "2024-01-17T14:05:00+00:00" },
            new ManifestVersion { Id = "1.12.2", Type = "release", Url = "https://mc/1.12.2", ReleaseTime = "2017-09-18T09:40:00+00:00" },
            new ManifestVersion { Id = "b1.7.3", Type = "old_beta", Url = "https://mc/b1.7.3", ReleaseTime = "2011-07-08T10:00:00+00:00" },
        ]
    };

    private static List<ModrinthHit> Hits(int count) => Enumerable.Range(0, count).Select(i => new ModrinthHit
    {
        ProjectId = $"proj-{i}", Slug = $"slug-{i}", Title = $"Mod {i}", Description = "desc",
        Downloads = 100 + i, Author = "author", Loaders = ["forge"], DateModified = new DateTime(2026, 1, 1)
    }).ToList();

    private static FakeServices Services(FakeVersionCatalog? versions = null, FakeSearch? search = null,
        FakeInstaller? installer = null, FakeRuntime? runtime = null, Func<LocalVersionItem?>? selected = null,
        FakeTranslation? translation = null) => new(
        runtime ?? new FakeRuntime(), versions ?? new FakeVersionCatalog(Manifest()),
        search ?? new FakeSearch(), installer ?? new FakeInstaller(),
        new FakeSettingsStore(new LauncherSettings { DotMinecraft = "C:\\fake-mc" }),
        new FakeLoaderOptions(), new FakeModpacks(), selected,
        translation ?? new FakeTranslation(), new FakeIcons());

    [AvaloniaFact]
    public async Task 原版清单加载后按筛选与关键词过滤且最新版来自清单()
    {
        var versions = new FakeVersionCatalog(Manifest()) { LastLoadFromCache = true };
        var runtime = new FakeRuntime();
        var vm = new DownloadBrowserViewModel(Services(versions, runtime: runtime));

        await vm.ChangeCategoryAsync("vanilla");

        Assert.True(runtime.EnsureCalls > 0);                     // 初始化走 IAppRuntime 契约
        Assert.Equal(new[] { "1.20.4", "1.12.2" }, vm.Entries.Select(e => e.Id));   // 默认 release
        Assert.Equal("2023-12-07 · 正式版", vm.Entries[0].Description);
        Assert.Equal("1.20.4", vm.LatestRelease);                 // 最新版来自清单 Latest
        Assert.Equal("24w03a", vm.LatestSnapshot);
        Assert.True(vm.HasLatestRelease && vm.HasLatestSnapshot);
        Assert.StartsWith("发布于 ", vm.LatestReleaseDate);
        Assert.Equal("已加载本地缓存", vm.Status);                 // LastLoadFromCache 契约转发

        vm.FilterIndex = 1;                                       // snapshot
        Assert.Equal(new[] { "24w03a" }, vm.Entries.Select(e => e.Id));
        vm.FilterIndex = 2;                                       // old_*
        Assert.Equal(new[] { "b1.7.3" }, vm.Entries.Select(e => e.Id));
        vm.FilterIndex = 0;
        vm.Query = "1.12";                                        // 关键词过滤
        Assert.Equal(new[] { "1.12.2" }, vm.Entries.Select(e => e.Id));
        Assert.False(vm.IsEmpty);
    }

    [Fact]
    public async Task 社区搜索把筛选参数原样传给搜索契约且HasMore语义不变()
    {
        var search = new FakeSearch(30, Hits(24));
        var selected = new LocalVersionItem("1.20.1-fabric", "C:\\fake-mc", "fabric", "release", "1.20.1",
            null, false, 0, null, false, false, null, null);
        var vm = new DownloadBrowserViewModel(Services(search: search, selected: () => selected));

        vm.Query = "sodium";
        vm.GameVersion = "1.20.1";
        vm.LoaderIndex = 3;                                       // forge
        vm.SortIndex = 1;                                         // downloads
        await vm.ChangeCategoryAsync("mod");

        var call = Assert.Single(search.Calls);                   // 分类搜索固定一页 24 条
        Assert.Equal("sodium", call.Query);
        Assert.Equal("mod", call.Category);
        Assert.Equal("forge", call.Loader);
        Assert.Equal("1.20.1", call.GameVersion);
        Assert.Equal(0, call.Offset);
        Assert.Equal(24, call.Limit);
        Assert.Equal("downloads", call.Index);
        Assert.Null(call.CategoryFilter);
        Assert.False(call.ForceRefresh);
        Assert.True(vm.HasMore);                                  // 24/30 → 还有更多
        Assert.Equal("Modrinth · 30 个结果 · 已显示 24 项", vm.Status);
        Assert.Equal(new[] { "全部", "adventure" }, vm.CommunityCategories);   // 分类标签来自搜索契约
        Assert.Equal(0, vm.CommunityCategoryIndex);

        await vm.LoadMoreAsync();                                 // 追加下一页：offset = 已显示条数
        call = search.Calls[1];
        Assert.Equal(24, call.Offset);
        Assert.False(vm.HasMore);                                 // 48 ≥ 30 → 没有更多
        Assert.Equal(48, vm.Entries.Count);
        Assert.Equal("proj-0", vm.Entries[0].Id);                 // 追加语义：原有条目保留
        Assert.Equal("proj-23", vm.Entries[23].Id);

        vm.LoaderIndex = 0;                                       // 跟随首页选中版本的加载器
        await vm.LoadAsync(true);                                 // 刷新：从头再来
        call = search.Calls[2];
        Assert.Equal("fabric", call.Loader);                      // selected.Loader 原样透传
        Assert.Equal(0, call.Offset);
        Assert.True(call.ForceRefresh);
        Assert.True(vm.HasMore);
    }

    [Fact]
    public async Task 来源切换到CurseForge时按来源搜索且分类筛选禁用()
    {
        var search = new FakeSearch(totalHits: 2, hits: Hits(2));
        var vm = new DownloadBrowserViewModel(Services(search: search));

        await vm.ChangeCategoryAsync("mod");
        Assert.Equal(ContentSourceIds.Modrinth, search.Calls[^1].Source);
        Assert.True(vm.CommunityCategoryEnabled);

        vm.SourceIndex = 1;                // 切到 CurseForge：属性 setter 会异步重搜
        await vm.LoadAsync(false);         // 再显式等一次，保证状态完整（前一次会被取消）
        var call = search.Calls[^1];
        Assert.Equal(ContentSourceIds.CurseForge, call.Source);
        Assert.Null(call.CategoryFilter);  // CurseForge 没有 Modrinth 的 slug 分类
        Assert.True(vm.IsCurseSource);
        Assert.False(vm.CommunityCategoryEnabled);
    }

    [Fact]
    public async Task 中文搜索词先翻译再搜索并显示提示()
    {
        var search = new FakeSearch();
        var vm = new DownloadBrowserViewModel(Services(search: search));

        vm.Query = "钠";
        await vm.ChangeCategoryAsync("mod");

        Assert.Equal("sodium", search.Calls[^1].Query);   // 实际搜索用译文
        Assert.True(vm.HasTranslatedHint);
        Assert.Contains("sodium", vm.TranslatedHint);
    }

    [AvaloniaFact]
    public void 下载页不再渲染内联安装进度卡片()
    {
        // 开始下载后改由左上角 Toast 提示，进度在任务中心按真实步骤查看；
        // 页面里不能再残留 ProgressBar 内联进度条。
        var page = new DownloadPage(Services());
        Assert.Empty(page.GetLogicalDescendants().OfType<ProgressBar>());
        Assert.NotNull(page.FindControl<Button>("StartDownloadButton"));
    }

    [Fact]
    public async Task 激活已安装的原版版本时短路不触发安装()
    {
        var installer = new FakeInstaller { InstalledResult = true };
        var vm = new DownloadBrowserViewModel(Services(installer: installer));

        await vm.ActivateAsync(new DownloadEntry("1.20.4", "1.20.4", "desc", "https://mc/1.20.4", true, null), owner: null);

        Assert.Equal("1.20.4 已安装，未覆盖现有版本。", vm.Status);
        Assert.Equal(0, installer.InstallCalls);
        Assert.Equal(("C:\\fake-mc", "1.20.4"), installer.LastIsInstalledQuery);
        Assert.False(vm.IsInstalling);
    }

    [Fact]
    public async Task 未安装且没有宿主窗口时不弹确认也不安装()
    {
        var installer = new FakeInstaller { InstalledResult = false };
        var vm = new DownloadBrowserViewModel(Services(installer: installer));

        await vm.ActivateAsync(new DownloadEntry("1.20.4", "1.20.4", "desc", "https://mc/1.20.4", true, null), owner: null);

        Assert.Equal(0, installer.InstallCalls);
        Assert.False(vm.IsInstalling);
    }

    private sealed record SearchCall(string Source, string Query, string Category, string? Loader, string? GameVersion,
        int Offset, int Limit, string Index, string? CategoryFilter, bool ForceRefresh);

    private sealed class FakeRuntime : IAppRuntime
    {
        public int EnsureCalls { get; private set; }
        public Task EnsureInitializedAsync() { EnsureCalls++; return Task.CompletedTask; }
    }

    private sealed class FakeVersionCatalog(MinecraftManifest manifest) : IVersionCatalog
    {
        public bool LastLoadFromCache { get; set; }
        public string DisplayName => "内存清单 fake";
        public Task<MinecraftManifest> GetManifestAsync(bool forceRefresh, CancellationToken ct = default) => Task.FromResult(manifest);
        public IReadOnlyList<InstalledVersionInfo> ListInstalled(string dotMinecraft) => [];
    }

    private sealed class FakeSearch(int totalHits = 0, List<ModrinthHit>? hits = null) : IContentSearchService
    {
        private readonly List<ModrinthHit> _hits = hits ?? [];
        public List<SearchCall> Calls { get; } = [];

        public Task<ModrinthSearchResult> SearchAsync(string source, string query, string category, string? loader,
            string? gameVersion, int offset, int limit, string index, string? categoryFilter, bool forceRefresh,
            CancellationToken ct)
        {
            Calls.Add(new SearchCall(source, query, category, loader, gameVersion, offset, limit, index, categoryFilter, forceRefresh));
            return Task.FromResult(new ModrinthSearchResult { TotalHits = totalHits, Hits = _hits });
        }

        public bool TryReadCachedSearch(string source, string kind, string? loader, string? gameVersion,
            out ModrinthSearchResult? result)
        {
            result = null;
            return false;
        }

        public bool LastSearchFromCache(string source) => false;

        public Task<IReadOnlyList<ModrinthCategory>> GetCategoriesAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<ModrinthCategory>>(
                [new ModrinthCategory { Name = "adventure", ProjectType = "mod" }]);
    }

    private sealed class FakeTranslation : ITranslationEngine
    {
        public string DisplayName => "fake 翻译";
        public Task<TranslatedQuery> TranslateAsync(string query, CancellationToken ct = default) =>
            Task.FromResult(query == "钠"
                ? new TranslatedQuery(query, "sodium", "dict")
                : new TranslatedQuery(query, query, null));
    }

    private sealed class FakeIcons : IIconCache
    {
        public string DisplayName => "fake 图标缓存";
        public string? TryGetCachedPath(string? url) => null;
        public Task<string?> EnsureCachedAsync(string? url, CancellationToken ct = default) => Task.FromResult<string?>(null);
        public void BeginCacheInBackground(string? url) { }
        public void ClearAll() { }
    }

    private sealed class FakeInstaller : IVersionInstallCoordinator
    {
        public bool InstalledResult { get; set; }
        public int InstallCalls { get; private set; }
        public (string DotMinecraft, string InstanceId)? LastIsInstalledQuery { get; private set; }

        public bool IsInstalled(string dotMinecraft, string instanceId)
        {
            LastIsInstalledQuery = (dotMinecraft, instanceId);
            return InstalledResult;
        }
        public int CountInstalledCopies(string dotMinecraft, string instanceId) => 0;
        public string NextInstanceId(string dotMinecraft, string instanceId) => instanceId;
        public Task<VersionInstallResult> InstallAsync(VersionInstallRequest request,
            IProgress<BatchProgress>? progress = null, CancellationToken ct = default)
        {
            InstallCalls++;
            return Task.FromResult(new VersionInstallResult(request.MinecraftVersion + " (1)", null));
        }
        public Task<VersionInstallResult> InstallLoaderAsync(string mcVersion, LoaderSelection loader,
            string? targetInstanceId = null, IProgress<BatchProgress>? progress = null, CancellationToken ct = default) =>
            Task.FromResult(new VersionInstallResult(mcVersion, null));
    }

    private sealed class FakeLoaderOptions : ILoaderOptionCatalog
    {
        public IReadOnlyList<LoaderOption> ReadCached(string mcVersion) => [];
        public Task<IReadOnlyList<LoaderOption>> FetchAsync(string mcVersion, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<LoaderOption>>([]);
    }

    private sealed class FakeSettingsStore(LauncherSettings settings) : ISettingsStore
    {
        public LauncherSettings Current { get; } = settings;
        public event Action? Changed;
        public Task<LauncherSettings> ReadAsync() => Task.FromResult(Current);
        public Task UpdateAsync(Action<LauncherSettings> update) { update(Current); return Task.CompletedTask; }
        public Task SaveSelectionAsync(string root, string instanceId) => Task.CompletedTask;
        public Task SelectAccountAsync(string mode, string? uuid) => Task.CompletedTask;
        public Task ChangeDirectoryAsync(string path) => Task.CompletedTask;
        public Task SetHomeModeAsync(string mode) => Task.CompletedTask;
    }

    private sealed class FakeModpacks : IModpackImportService
    {
        public int ImportCalls { get; private set; }
        public Task<string> ImportAsync(string packPath, Window owner, CancellationToken ct)
        {
            ImportCalls++;
            return Task.FromResult("imported");
        }
    }

    private sealed class FakeSessions : IContentDownloadSessionFactory
    {
        public IContentDownloadSession Create(string kind, string versionId, string? loader, string? mcVersion) =>
            throw new NotSupportedException("契约测试不打开内容下载窗口。");
    }

    private sealed class FakeHost : IContentDownloadHost
    {
        public Task EnsureInitializedAsync(CancellationToken ct) => Task.CompletedTask;
        public Task DownloadFileAsync(string url, string destFile, string? sha1, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class FakeServices(FakeRuntime runtime, FakeVersionCatalog versions, FakeSearch search,
        FakeInstaller installer, FakeSettingsStore settings, FakeLoaderOptions loaderOptions,
        FakeModpacks modpacks, Func<LocalVersionItem?>? selected, FakeTranslation translation, FakeIcons icons)
        : IDownloadBrowserServices
    {
        public IAppRuntime Runtime { get; } = runtime;
        public IVersionCatalog Versions { get; } = versions;
        public ILoaderOptionCatalog LoaderOptions { get; } = loaderOptions;
        public IVersionInstallCoordinator Installer { get; } = installer;
        public IContentSearchService Search { get; } = search;
        public ITranslationEngine Translation { get; } = translation;
        public IIconCache Icons { get; } = icons;
        public Task<IReadOnlyDictionary<string, string>> TranslateSummariesAsync(string source,
            IReadOnlyList<(string Id, string? Original)> items, CancellationToken ct) =>
            Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>());
        public ISettingsStore Settings { get; } = settings;
        public IContentDownloadSessionFactory ContentSessions { get; } = new FakeSessions();
        public IContentDownloadHost ContentHost { get; } = new FakeHost();
        public IModpackImportService Modpacks { get; } = modpacks;
        public Func<LocalVersionItem?> SelectedTarget { get; } = selected ?? (() => null);
        public Func<Task> RefreshLauncher { get; } = () => Task.CompletedTask;
    }
}
