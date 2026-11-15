using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Starcloud.App.Services;
using Starcloud.App.Services.Contracts;
using Starcloud.App.Shell;
using Starcloud.App.ViewModels;
using Starcloud.App.Views.Shared;
using Starcloud.Core.Application.Contracts;
using Starcloud.Core.Services;
using Stellaria.Controls.Animations;
using Stellaria.Controls.Controls;

namespace Starcloud.App.Views;

public partial class DownloadPage : UserControl
{
    private enum LoaderKind { Forge, NeoForge, Fabric, Quilt }

    private sealed class LoaderUi(
        Avalonia.Controls.Expander expander, Button recommended, TextBlock recommendedVersion,
        TextBlock recommendedNote, Border recommendedBadge, TextBlock recommendedBadgeText,
        TextBlock count, ListBox buildList, TextBlock empty, TextBlock status)
    {
        public Avalonia.Controls.Expander Expander { get; } = expander;
        public Button Recommended { get; } = recommended;
        public TextBlock RecommendedVersion { get; } = recommendedVersion;
        public TextBlock RecommendedNote { get; } = recommendedNote;
        public Border RecommendedBadge { get; } = recommendedBadge;
        public TextBlock RecommendedBadgeText { get; } = recommendedBadgeText;
        public TextBlock Count { get; } = count;
        public ListBox BuildList { get; } = buildList;
        public TextBlock Empty { get; } = empty;
        public TextBlock Status { get; } = status;
        public List<LoaderBuildRow> Rows { get; } = [];
    }

    private static readonly LoaderKind[] LoaderKinds =
        [LoaderKind.Forge, LoaderKind.NeoForge, LoaderKind.Fabric, LoaderKind.Quilt];

    private static readonly Dictionary<LoaderKind, string> LoaderCacheKinds = new()
    {
        [LoaderKind.Forge] = "forge",
        [LoaderKind.NeoForge] = "neoforge",
        [LoaderKind.Fabric] = "fabric",
        [LoaderKind.Quilt] = "quilt",
    };

    private readonly IDownloadBrowserServices _services;
    private readonly Dictionary<LoaderKind, LoaderUi> _loaderUi = [];
    private readonly Dictionary<LoaderKind, List<LoaderBuild>?> _builds = [];
    private readonly Dictionary<LoaderKind, string?> _picked = [];
    private DownloadEntry? _detailEntry;
    private CancellationTokenSource? _detailLoad;
    private int _detailToken;
    private bool _loaderUiReady;

    public DownloadBrowserViewModel Browser { get; }

    private bool _loadedOnce;

    /// <summary>默认构造：由组合根装配。</summary>
    public DownloadPage() : this(new AppDownloadBrowserServices(AppServices.Instance)) { }

    /// <summary>契约注入入口：页面与 Browser 共用同一份契约实例。</summary>
    public DownloadPage(IDownloadBrowserServices services)
    {
        AvaloniaXamlLoader.Load(this);
        _services = services;
        Browser = new DownloadBrowserViewModel(services);
        DataContext = Browser;
        this.FindControl<StackPanel>("CategoryPanel")?.Children.OfType<Button>().FirstOrDefault()?.Classes.Add("active");
        AttachedToVisualTree += OnAttached;
        DetachedFromVisualTree += (_, _) => { Browser.CancelSearch(); CancelDetail(); };
    }

    /// <summary>
    /// 列表内容延迟到页面入场动画结束再揭示：
    /// 1) 先让页面过渡首帧绘制（不把取数/建行塞进绘制期）；
    /// 2) 数据在后台线程加载；
    /// 3) 等本次页面入场完成，再把已实例化的行逐条从左往右羽化。
    /// </summary>
    private async void OnAttached(object? sender, Avalonia.VisualTreeAttachmentEventArgs e)
    {
        var gate = PageTransitionAnimator.EntranceTaskFor(this);
        var surface = this.FindControl<Border>("ListSurface");
        if (surface is not null) surface.Opacity = 0;

        // 让过渡首帧先绘制，再开始取数（网络/解析都在 Task.Run 里）。
        await Task.Yield();

        try
        {
            if (!_loadedOnce)
            {
                _loadedOnce = true;
                await Browser.LoadAsync(false);
            }

            await gate;
        }
        catch (Exception ex)
        {
            LauncherUi.State.ReportError(ex.Message);
        }
        finally
        {
            if (surface is not null) surface.Opacity = 1;
            RevealRows();
        }
    }

    private void RevealRows()
    {
        foreach (var name in new[] { "VanillaList", "CommunityList" })
        {
            if (this.FindControl<StellariaList>(name) is not { IsVisible: true } list) continue;
            var rows = list.GetRealizedContainers().OfType<Control>().ToList();
            if (rows.Count == 0) continue;

            _ = StellariaAnim.EnterStaggeredAsync(
                rows,
                MotionPresets.ListFeatherLeft.With(duration: UiMotion.Scale(TimeSpan.FromMilliseconds(300)), distance: 16),
                UiMotion.Scale(TimeSpan.FromMilliseconds(20)));
        }
    }

    private async void Category_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string category } button)
        {
            if (this.FindControl<StackPanel>("CategoryPanel") is { } panel)
                foreach (var item in panel.Children.OfType<Button>()) item.Classes.Remove("active");
            button.Classes.Add("active");
            CloseDetail(showList: false);
            await Browser.ChangeCategoryAsync(category);
            if (Browser.IsVanilla) Need<StellariaList>("VanillaList").IsVisible = true;
        }
    }
    private async void Refresh_Click(object? sender, RoutedEventArgs e) => await Browser.LoadAsync(true);
    private async void Search_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { e.Handled = true; await Browser.LoadAsync(false); }
    }
    private async void Entry_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: DownloadEntry entry }) return;
        if (entry.IsVanilla) await OpenDetailAsync(entry);
        else await Browser.ActivateAsync(entry, TopLevel.GetTopLevel(this));
    }
    private async void LatestRelease_Click(object? sender, RoutedEventArgs e)
    {
        if (Browser.LatestEntry(false) is { } entry) await OpenDetailAsync(entry);
    }
    private async void LatestSnapshot_Click(object? sender, RoutedEventArgs e)
    {
        if (Browser.LatestEntry(true) is { } entry) await OpenDetailAsync(entry);
    }
    private void CancelInstall_Click(object? sender, RoutedEventArgs e) => Browser.CancelInstall();
    private async void Import_Click(object? sender, RoutedEventArgs e) => await MrPackFlow.PickAndImportAsync(this);
    private async void More_Click(object? sender, RoutedEventArgs e) => await Browser.LoadMoreAsync();
    private async void Reset_Click(object? sender, RoutedEventArgs e)
    {
        Browser.Query = ""; Browser.GameVersion = ""; Browser.LoaderIndex = 0;
        Browser.SortIndex = 0; Browser.CommunityCategoryIndex = 0;
        await Browser.LoadAsync(false);
    }

    // ════════════ 原版详情：加载器选择 ════════════

    private T Need<T>(string name) where T : Control =>
        this.FindControl<T>(name) ?? throw new InvalidOperationException($"下载页缺少控件 {name}");

    private void InitializeLoaderUi()
    {
        if (_loaderUiReady) return;
        _loaderUiReady = true;
        _loaderUi[LoaderKind.Forge] = new LoaderUi(
            Need<Avalonia.Controls.Expander>("ForgeExpander"), Need<Button>("ForgeRecommended"),
            Need<TextBlock>("ForgeRecommendedVersion"), Need<TextBlock>("ForgeRecommendedNote"),
            Need<Border>("ForgeRecommendedBadge"), Need<TextBlock>("ForgeRecommendedBadgeText"),
            Need<TextBlock>("ForgeCountText"), Need<ListBox>("ForgeBuildList"),
            Need<TextBlock>("ForgeEmptyText"), Need<TextBlock>("ForgeStatus"));
        _loaderUi[LoaderKind.NeoForge] = new LoaderUi(
            Need<Avalonia.Controls.Expander>("NeoForgeExpander"), Need<Button>("NeoForgeRecommended"),
            Need<TextBlock>("NeoForgeRecommendedVersion"), Need<TextBlock>("NeoForgeRecommendedNote"),
            Need<Border>("NeoForgeRecommendedBadge"), Need<TextBlock>("NeoForgeRecommendedBadgeText"),
            Need<TextBlock>("NeoForgeCountText"), Need<ListBox>("NeoForgeBuildList"),
            Need<TextBlock>("NeoForgeEmptyText"), Need<TextBlock>("NeoForgeStatus"));
        _loaderUi[LoaderKind.Fabric] = new LoaderUi(
            Need<Avalonia.Controls.Expander>("FabricExpander"), Need<Button>("FabricRecommended"),
            Need<TextBlock>("FabricRecommendedVersion"), Need<TextBlock>("FabricRecommendedNote"),
            Need<Border>("FabricRecommendedBadge"), Need<TextBlock>("FabricRecommendedBadgeText"),
            Need<TextBlock>("FabricCountText"), Need<ListBox>("FabricBuildList"),
            Need<TextBlock>("FabricEmptyText"), Need<TextBlock>("FabricStatus"));
        _loaderUi[LoaderKind.Quilt] = new LoaderUi(
            Need<Avalonia.Controls.Expander>("QuiltExpander"), Need<Button>("QuiltRecommended"),
            Need<TextBlock>("QuiltRecommendedVersion"), Need<TextBlock>("QuiltRecommendedNote"),
            Need<Border>("QuiltRecommendedBadge"), Need<TextBlock>("QuiltRecommendedBadgeText"),
            Need<TextBlock>("QuiltCountText"), Need<ListBox>("QuiltBuildList"),
            Need<TextBlock>("QuiltEmptyText"), Need<TextBlock>("QuiltStatus"));
    }

    private async Task OpenDetailAsync(DownloadEntry entry)
    {
        _detailToken++;
        _detailLoad?.Cancel();
        _detailLoad?.Dispose();
        _detailLoad = new CancellationTokenSource();
        _detailEntry = entry;
        InitializeLoaderUi();

        Need<TextBlock>("DetailTitle").Text = entry.Title;
        Need<TextBlock>("DetailMeta").Text = entry.Description;
        Need<Image>("DetailIcon").Source = entry.Icon;
        // 详情不是列表卡片里的一块，而是覆盖整个右侧内容区（筛选行、最新版瓦片一起盖住），
        // 与旧版 0.3.13 的 PCL2 式详情一致。
        SetDetailSurface(open: true);
        Need<Grid>("DetailPanel").IsVisible = true;
        Need<StellariaList>("VanillaList").IsVisible = false;

        foreach (var kind in LoaderKinds) _picked[kind] = null;
        // 缓存优先：先出本地构建，网络刷新在后台接上；UI 不接触 LoaderBuildCache。
        ApplyOptions(_services.LoaderOptions.ReadCached(entry.Id));
        RefreshDetailState();

        var token = _detailToken;
        _ = LoadBuildsAsync(entry.Id, token);
        await Task.CompletedTask;
    }

    private void DetailBack_Click(object? sender, RoutedEventArgs e) => CloseDetail(showList: true);

    private void CloseDetail(bool showList)
    {
        _detailToken++;
        _detailLoad?.Cancel();
        _detailLoad?.Dispose();
        _detailLoad = null;
        _detailEntry = null;
        Need<Grid>("DetailPanel").IsVisible = false;
        SetDetailSurface(open: false);
        Need<StellariaList>("VanillaList").IsVisible = showList && Browser.IsVanilla;
    }

    /// <summary>详情打开时让列表卡片跨满右侧四行，整块盖住筛选/最新版/列表。</summary>
    private void SetDetailSurface(bool open)
    {
        var surface = Need<Border>("ListSurface");
        Grid.SetRow(surface, open ? 0 : 2);
        Grid.SetRowSpan(surface, open ? 4 : 1);
        // AppSurfaceBrush 是半透明卡片色（平时让壁纸透出来）；详情浮层直接压在筛选/瓦片/列表
        // 这些控件上，半透明会把它们透出来，所以打开时换成不透明表面色，关闭时还原。
        if (open)
        {
            _listSurfaceBackground = surface.Background;
            if (surface.TryFindResource("AppSurfaceSolidBrush", out var opaque) && opaque is IBrush solid)
                surface.Background = solid;
        }
        else if (_listSurfaceBackground is not null)
        {
            surface.Background = _listSurfaceBackground;
            _listSurfaceBackground = null;
        }
    }

    private IBrush? _listSurfaceBackground;

    private void CancelDetail()
    {
        _detailToken++;
        _detailLoad?.Cancel();
        _detailLoad?.Dispose();
        _detailLoad = null;
    }

    private void RefreshDetailState()
    {
        if (_detailEntry is not { } entry)
        {
            Need<TextBlock>("DetailStateText").Text = "";
            return;
        }
        var copies = _services.Installer.CountInstalledCopies(_services.Settings.Current.DotMinecraft, entry.Id);
        Need<TextBlock>("DetailStateText").Text = copies switch
        {
            0 => "",
            1 => "已安装 · 再次下载会新建一个独立实例",
            var n => $"已安装 {n} 份 · 再次下载会新建一个独立实例",
        };
        Need<Button>("StartDownloadButton").IsEnabled = !Browser.IsInstalling;
    }

    private async Task LoadBuildsAsync(string mcVersion, int token)
    {
        try
        {
            var options = await _services.LoaderOptions.FetchAsync(
                mcVersion, _detailLoad?.Token ?? CancellationToken.None);
            if (token != _detailToken || _detailEntry?.Id != mcVersion) return;
            ApplyOptions(options);
        }
        catch (OperationCanceledException)
        {
            // 用户已返回/切换版本：旧请求结果不再回填。
        }
    }

    private void ApplyOptions(IReadOnlyList<LoaderOption> options)
    {
        foreach (var kind in LoaderKinds)
        {
            var option = options.FirstOrDefault(o =>
                string.Equals(o.Kind, LoaderCacheKinds[kind], StringComparison.OrdinalIgnoreCase));
            _builds[kind] = option?.Builds?.ToList();
        }
        RefreshLoaderUI();
    }

    private static LoaderBuild? RecommendedOf(LoaderKind kind, List<LoaderBuild> builds) => kind switch
    {
        LoaderKind.Forge => builds.FirstOrDefault(b => b.Note == "推荐")
                         ?? builds.FirstOrDefault(b => b.Note == "最新"),
        _ => builds.FirstOrDefault(),
    };

    private void RefreshLoaderUI()
    {
        var anyPicked = _picked.Values.Any(v => v is not null);
        foreach (var kind in LoaderKinds)
        {
            var ui = _loaderUi[kind];
            var builds = _builds.GetValueOrDefault(kind);
            if (builds is null)
            {
                ui.Recommended.IsVisible = false;
                ui.Count.Text = "全部版本";
                ui.BuildList.ItemsSource = null;
                ui.Empty.IsVisible = false;
                ui.Status.Text = "获取中…";
                continue;
            }

            var recommended = RecommendedOf(kind, builds);
            ui.Recommended.IsVisible = recommended is not null;
            if (recommended is not null)
            {
                ui.RecommendedVersion.Text = recommended.Version;
                ui.RecommendedNote.Text = recommended.Note ?? (recommended.Stable ? "稳定版" : "预览版");
                ui.RecommendedBadgeText.Text = _picked[kind] == recommended.Version ? "已选" : "推荐";
            }
            ui.Count.Text = $"全部版本 ({builds.Count})";

            var rows = ui.Rows;
            if (!rows.Select(r => r.Version).SequenceEqual(builds.Select(b => b.Version)))
            {
                rows.Clear();
                rows.AddRange(builds.Select(b => new LoaderBuildRow(
                    LoaderCacheKinds[kind], b.Version,
                    b.Note ?? (b.Stable ? "稳定版" : "预览版"),
                    _picked[kind] == b.Version)));
                ui.BuildList.ItemsSource = null;
                ui.BuildList.ItemsSource = rows;
            }
            else
            {
                for (var i = 0; i < rows.Count; i++)
                    rows[i].Selected = _picked[kind] == builds[i].Version;
            }

            ui.Empty.IsVisible = builds.Count == 0;
            var enabled = !anyPicked || _picked[kind] is not null;
            ui.Recommended.IsEnabled = enabled;
            ui.BuildList.IsEnabled = enabled;
            ui.Expander.Opacity = enabled ? 1 : 0.55;
            ui.Status.Text = _picked[kind] is { } picked
                ? $"{picked} · 将安装"
                : anyPicked ? "与所选加载器互斥"
                : builds.Count == 0 ? "无可用构建"
                : "可以添加";
        }
    }

    private void LoaderRecommended_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag } || !TryParseKind(tag, out var kind)) return;
        if (_builds.GetValueOrDefault(kind) is not { Count: > 0 } builds ||
            RecommendedOf(kind, builds) is not { } rec) return;
        _picked[kind] = _picked[kind] == rec.Version ? null : rec.Version;
        RefreshLoaderUI();
    }

    private void LoaderBuild_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: LoaderBuildRow row } ||
            !TryParseKind(row.Kind, out var kind)) return;
        _picked[kind] = _picked[kind] == row.Version ? null : row.Version;
        RefreshLoaderUI();
    }

    private static bool TryParseKind(string value, out LoaderKind kind)
    {
        foreach (var candidate in LoaderKinds)
            if (string.Equals(LoaderCacheKinds[candidate], value, StringComparison.OrdinalIgnoreCase))
            { kind = candidate; return true; }
        kind = default;
        return false;
    }

    private async void StartDownload_Click(object? sender, RoutedEventArgs e)
    {
        if (_detailEntry is not { } entry || Browser.IsInstalling) return;

        var selected = _picked.Where(kv => kv.Value is not null)
            .Select(kv => (Kind: kv.Key, Build: kv.Value!)).FirstOrDefault();
        var loader = selected.Build is { Length: > 0 }
            ? new LoaderSelection(LoaderCacheKinds[selected.Kind], selected.Build)
            : null;

        var cts = Browser.BeginInstall();
        Need<Button>("StartDownloadButton").IsEnabled = false;
        try
        {
            var progress = new Progress<BatchProgress>(Browser.ReportInstall);
            // UI 只提交用例请求；原版、Java、加载器、副本命名、Forge 挂接全在协调器内部。
            var result = await _services.Installer.InstallAsync(
                new VersionInstallRequest(entry.Id, entry.Url, Loader: loader), progress, cts.Token);

            Browser.EndInstall($"已创建版本 {result.InstanceId}");
            await _services.RefreshLauncher();
            RefreshDetailState();
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            Browser.EndInstall("下载已取消。");
        }
        catch (Exception ex)
        {
            Browser.EndInstall($"安装失败：{ex.Message}");
        }
        finally
        {
            Need<Button>("StartDownloadButton").IsEnabled = !Browser.IsInstalling;
        }
    }
}
