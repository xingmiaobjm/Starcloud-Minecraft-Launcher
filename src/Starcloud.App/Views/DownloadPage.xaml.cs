using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Starcloud.App.Services;
using Starcloud.App.Services.Contracts;
using Starcloud.App.Shell;
using Starcloud.App.ViewModels;
using Starcloud.App.Views.Shared;
using Starcloud.Core.Application.Contracts;
using Starcloud.Core.Services;
using global::Stellaria.Controls.Animations;
using global::Stellaria.Controls.Controls;

namespace Starcloud.App.Views;

public partial class DownloadPage : UserControl
{
    private enum LoaderKind { Forge, NeoForge, Fabric, Quilt, LegacyFabric }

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
        [LoaderKind.Forge, LoaderKind.NeoForge, LoaderKind.Fabric, LoaderKind.Quilt, LoaderKind.LegacyFabric];

    private static readonly Dictionary<LoaderKind, string> LoaderCacheKinds = new()
    {
        [LoaderKind.Forge] = "forge",
        [LoaderKind.NeoForge] = "neoforge",
        [LoaderKind.Fabric] = "fabric",
        [LoaderKind.Quilt] = "quilt",
        [LoaderKind.LegacyFabric] = "legacyfabric",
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
        // 入场时列表卡片和最新版瓦片一起保持空白，等转场结束由 RevealRows 一起揭示。
        if (this.FindControl<Border>("ListSurface") is { } surface) surface.Opacity = 0;
        if (this.FindControl<Panel>("LatestTilesHost") is { } tiles) tiles.Opacity = 0;

        // 让过渡首帧先绘制，再开始取数（网络/解析都在 Task.Run 里）。
        await Task.Yield();

        try
        {
            if (!_loadedOnce)
            {
                _loadedOnce = true;
                await Browser.LoadAsync(false);
            }
        }
        catch (Exception ex)
        {
            LauncherUi.State.ReportError(ex.Message);
        }
        finally
        {
            RevealRows();
        }
    }

    private void RevealRows()
    {
        // 卡片（列表 surface + 最新版瓦片）与列表行在转场结束后的同一刻一起出现，
        // 内容逐行从左羽化；与好友/存档/版本列表共用同一套实现与参数。
        var surface = Need<Border>("ListSurface");
        var tiles = Need<Panel>("LatestTilesHost");
        var list = Need<StellariaList>("VanillaList") is { IsVisible: true } vanilla ? vanilla
            : Need<StellariaList>("CommunityList") is { IsVisible: true } community ? community
            : null;
        if (list is null)
        {
            surface.Opacity = 1;
            tiles.Opacity = 1;
            return;
        }
        ListReveal.FeatherIn(this, list, surface, tiles);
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
        _loaderUi[LoaderKind.LegacyFabric] = new LoaderUi(
            Need<Avalonia.Controls.Expander>("LegacyFabricExpander"), Need<Button>("LegacyFabricRecommended"),
            Need<TextBlock>("LegacyFabricRecommendedVersion"), Need<TextBlock>("LegacyFabricRecommendedNote"),
            Need<Border>("LegacyFabricRecommendedBadge"), Need<TextBlock>("LegacyFabricRecommendedBadgeText"),
            Need<TextBlock>("LegacyFabricCountText"), Need<ListBox>("LegacyFabricBuildList"),
            Need<TextBlock>("LegacyFabricEmptyText"), Need<TextBlock>("LegacyFabricStatus"));
    }

    private async Task OpenDetailAsync(DownloadEntry entry)
    {
        if (_detailAnimating) return; // 上一段过场未结束：忽略本次点击，避免状态互相覆盖
        _detailToken++;
        _detailLoad?.Cancel();
        _detailLoad?.Dispose();
        _detailLoad = new CancellationTokenSource();
        _detailEntry = entry;
        InitializeLoaderUi();

        Need<TextBlock>("DetailTitle").Text = entry.Title;
        Need<TextBlock>("DetailMeta").Text = entry.Description;
        Need<Image>("DetailIcon").Source = entry.Icon;

        var token = _detailToken;
        var detail = Need<Grid>("DetailPanel");
        if (detail.IsVisible)
        {
            // 已在详情态（防御路径）：直接提交，不重复过场。
            SetDetailSurface(open: true);
            Need<StellariaList>("VanillaList").IsVisible = false;
            Dispatcher.UIThread.Post(PaintLoaderCards, DispatcherPriority.Loaded);
        }
        else
        {
            // 点击版本：选择内容淡出 → 提交布局 → 详情从右滑入（与内容页转场同一手感）。
            _detailAnimating = true;
            try
            {
                await FadeListContentOutAsync().ConfigureAwait(true);
                if (token != _detailToken) return; // 期间被返回/切分类打断：CloseDetail 已提交关闭态
                // 详情不是列表卡片里的一块，而是覆盖整个右侧内容区（筛选行、最新版瓦片一起盖住），
                // 与旧版 0.3.13 的 PCL2 式详情一致。
                SetDetailSurface(open: true);
                detail.Opacity = 0; // 先压透明再显示，避免入场闪一帧
                detail.IsVisible = true;
                Need<StellariaList>("VanillaList").IsVisible = false;
                Dispatcher.UIThread.Post(PaintLoaderCards, DispatcherPriority.Loaded);
                await StellariaAnim.EnterAsync(detail, MotionPresets.PageEnter.With(
                    direction: MotionDirection.FromRight,
                    distance: DetailEnterTravel,
                    duration: UiMotion.Scale(DetailEnterDuration),
                    easing: DetailEnterEasing)).ConfigureAwait(true);
            }
            catch (Exception ex) { Trace.WriteLine($"[DownloadDetail] 详情入场过场失败: {ex.Message}"); }
            finally { _detailAnimating = false; }
        }

        foreach (var kind in LoaderKinds) _picked[kind] = null;
        // 缓存优先：先出本地构建，网络刷新在后台接上；UI 不接触 LoaderBuildCache。
        ApplyOptions(_services.LoaderOptions.ReadCached(entry.Id));
        RefreshDetailState();

        _ = LoadBuildsAsync(entry.Id, token);
    }

    private async void DetailBack_Click(object? sender, RoutedEventArgs e)
    {
        if (_detailAnimating) return;
        _detailAnimating = true;
        try
        {
            // 返回：详情淡出 → 提交关闭 → 列表内容从左羽化回来（与进入方向相反）。
            var detail = Need<Grid>("DetailPanel");
            await StellariaAnim.ExitAsync(detail, MotionPresets.PageExit.With(
                direction: MotionDirection.None,
                distance: 0,
                duration: UiMotion.Scale(DetailListFadeDuration),
                fromOpacity: 0)).ConfigureAwait(true);
            foreach (var target in ListContentTargets()) target.Opacity = 0; // 显示前压透明，避免闪一帧
            CloseDetail(showList: true);
            await EnterListContentAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[DownloadDetail] 返回过场失败: {ex.Message}");
            CloseDetail(showList: true);
        }
        finally { _detailAnimating = false; }
    }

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

    // ── 详情过场：与页面级内容页转场同一手感（列表 130ms 淡出、详情 320ms 自右 96px 滑入）──
    private static readonly TimeSpan DetailListFadeDuration = TimeSpan.FromMilliseconds(130);
    private static readonly TimeSpan DetailEnterDuration = TimeSpan.FromMilliseconds(320);
    private const double DetailEnterTravel = 96;
    private static readonly Avalonia.Animation.Easings.Easing DetailEnterEasing =
        EasingMath.CubicBezier(0.22, 0.61, 0.36, 1);
    private bool _detailAnimating;

    /// <summary>详情过场时需要联动淡出/淡入的列表内容。</summary>
    private Control[] ListContentTargets() =>
        [Need<Panel>("VanillaFilterHost"), Need<Panel>("LatestTilesHost"), Need<StellariaList>("VanillaList")];

    private async Task FadeListContentOutAsync()
    {
        // 与首页版本列表离场同一写法（PageExit + 方向 None = 纯淡出）。
        var fade = MotionPresets.PageExit.With(
            direction: MotionDirection.None,
            distance: 0,
            duration: UiMotion.Scale(DetailListFadeDuration),
            fromOpacity: 0);
        var targets = ListContentTargets();
        await Task.WhenAll(targets.Select(target => StellariaAnim.ExitAsync(target, fade))).ConfigureAwait(true);
        // 已隐藏，恢复不透明度无视觉影响；下次显示从 1 开始。
        foreach (var target in targets) target.Opacity = 1;
    }

    private Task EnterListContentAsync()
    {
        // 返回时列表内容从左羽化回来，与内容页"返回"方向一致。
        var enter = MotionPresets.PageEnter.With(
            direction: MotionDirection.FromLeft,
            distance: 24,
            duration: UiMotion.Scale(TimeSpan.FromMilliseconds(240)),
            easing: DetailEnterEasing);
        return Task.WhenAll(ListContentTargets().Select(target => StellariaAnim.EnterAsync(target, enter)));
    }

    /// <summary>详情打开时整块列表卡片退场，让详情里每张卡片各自落在页面背景上（不再共用一张大卡）。</summary>
    private void SetDetailSurface(bool open)
    {
        // 列表卡片整块隐藏：详情态的头部与每个加载器都是独立卡片，之间必须露出页面背景，
        // 否则底层 surface 会把卡片间隙填成一片白。IsVanilla 绑定在内层 Grid 上，
        // 代码只动外层宿主 Panel，两者互不覆盖。
        Need<Border>("ListSurface").IsVisible = !open;
        Need<Panel>("VanillaFilterHost").IsVisible = !open;
        Need<Panel>("LatestTilesHost").IsVisible = !open;
    }

    /// <summary>
    /// 加载器卡片刷白：Stellaria 的 Expander 模板把头部底色写在模板内 Border#ToggleButtonBackground
    /// 的本地值上（模板里的资源绑定），样式 setter 改不动它 —— 实测设 Expander.Background 只影响
    /// 展开后的内容区，头部始终是主题灰。这里在模板实例化后直接写本地值，一次覆盖常态/悬浮/按下。
    /// </summary>
    private void PaintLoaderCards()
    {
        // 只按模板里的控件名定位（页面用的是 Avalonia 的 Expander 模板），不依赖具体 Expander 类型：
        // Stellaria 也有一个同名 Expander，OfType<Expander>() 会二义。
        foreach (var border in Need<Grid>("DetailPanel").GetVisualDescendants().OfType<Border>())
        {
            if (border.Name is "ToggleButtonBackground" or "ExpanderContent")
                border.Background = Brushes.White;
        }
    }

    private void CancelDetail()    {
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
                if (kind == LoaderKind.LegacyFabric) ui.Expander.IsVisible = false;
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
            // Legacy Fabric 只对老版本有效：没有构建时不占位，避免每个版本都多一个空面板。
            if (kind == LoaderKind.LegacyFabric) ui.Expander.IsVisible = builds.Count > 0;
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
