using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Starcloud.App.Services;
using Starcloud.App.Shell;
using Starcloud.App.ViewModels;
using Starcloud.App.Views.Shared;
using Starcloud.Core.Models;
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

    private static readonly Dictionary<LoaderKind, string> LoaderNames = new()
    {
        [LoaderKind.Forge] = "Forge",
        [LoaderKind.NeoForge] = "NeoForge",
        [LoaderKind.Fabric] = "Fabric",
        [LoaderKind.Quilt] = "Quilt",
    };

    private static readonly Dictionary<LoaderKind, string> LoaderCacheKinds = new()
    {
        [LoaderKind.Forge] = "forge",
        [LoaderKind.NeoForge] = "neoforge",
        [LoaderKind.Fabric] = "fabric",
        [LoaderKind.Quilt] = "quilt",
    };

    private readonly AppServices _services = AppServices.Instance;
    private readonly Dictionary<LoaderKind, LoaderUi> _loaderUi = [];
    private readonly Dictionary<LoaderKind, List<LoaderBuild>?> _builds = [];
    private readonly Dictionary<LoaderKind, string?> _picked = [];
    private DownloadEntry? _detailEntry;
    private CancellationTokenSource? _detailLoad;
    private int _detailToken;
    private bool _loaderUiReady;
    private ForgeInstallerService? _forge;
    private FabricService? _fabric;

    public DownloadBrowserViewModel Browser { get; } = new();

    private bool _loadedOnce;

    public DownloadPage()
    {
        AvaloniaXamlLoader.Load(this);
        DataContext = Browser;
        this.FindControl<StackPanel>("CategoryPanel")?.Children.OfType<Button>().FirstOrDefault()?.Classes.Add("active");
        AttachedToVisualTree += OnAttached;
        DetachedFromVisualTree += (_, _) => { Browser.CancelSearch(); CancelDetail(); };
    }

    private ForgeInstallerService Forge => _forge ??= new ForgeInstallerService(_services.Download, _services.Java);
    private FabricService Fabric => _fabric ??= new FabricService(_services.Download);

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
            AppServices.Instance.State.ReportError(ex.Message);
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

        foreach (var kind in LoaderKinds)
        {
            _picked[kind] = null;
            _builds[kind] = LoaderBuildCache.Read(_services.Settings.DotMinecraft,
                LoaderCacheKinds[kind], entry.Id);
        }
        RefreshLoaderUI();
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
    }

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
        var copies = _services.Installer.CountInstalledCopies(_services.Settings.DotMinecraft, entry.Id);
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
        const int timeoutMs = 8000;
        var forgeTask = SafeBuildsAsync(() => WithTimeout(() => Forge.ListForgeBuildsAsync(mcVersion), timeoutMs));
        var neoTask = SafeBuildsAsync(() => WithTimeout(() => Forge.ListNeoForgeBuildsAsync(mcVersion), timeoutMs));
        var fabricTask = SafeBuildsAsync(() => ListFabricBuildsAsync(mcVersion, timeoutMs));
        var quiltTask = SafeBuildsAsync(() => ListQuiltBuildsAsync(mcVersion, timeoutMs));

        await Task.WhenAll(forgeTask, neoTask, fabricTask, quiltTask);
        if (token != _detailToken || _detailEntry?.Id != mcVersion) return;

        ApplyBuilds(LoaderKind.Forge, forgeTask.Result, mcVersion);
        ApplyBuilds(LoaderKind.NeoForge, neoTask.Result, mcVersion);
        ApplyBuilds(LoaderKind.Fabric, fabricTask.Result, mcVersion);
        ApplyBuilds(LoaderKind.Quilt, quiltTask.Result, mcVersion);
    }

    private async Task<List<LoaderBuild>> ListFabricBuildsAsync(string mcVersion, int timeoutMs)
    {
        var loaders = await WithTimeout(() => Fabric.ListLoadersAsync(mcVersion), timeoutMs);
        if (loaders.Count == 0)
            loaders = await WithTimeout(() => Fabric.ListLegacyLoadersAsync(mcVersion), timeoutMs);
        return loaders.Select(l => new LoaderBuild(l.Version,
            l.Loader.Stable ? null : "预览版", l.Loader.Stable)).ToList();
    }

    private async Task<List<LoaderBuild>> ListQuiltBuildsAsync(string mcVersion, int timeoutMs)
    {
        var loaders = await WithTimeout(() => Fabric.ListQuiltLoadersAsync(mcVersion), timeoutMs);
        return loaders.Select(l => new LoaderBuild(l.Version,
            l.Loader.Stable ? null : "预览版", l.Loader.Stable)).ToList();
    }

    private void ApplyBuilds(LoaderKind kind, List<LoaderBuild> fetched, string mcVersion)
    {
        if (fetched.Count > 0)
        {
            _builds[kind] = fetched;
            LoaderBuildCache.Write(_services.Settings.DotMinecraft,
                LoaderCacheKinds[kind], mcVersion, fetched);
        }
        _builds[kind] ??= [];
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
        var cts = Browser.BeginInstall();
        Need<Button>("StartDownloadButton").IsEnabled = false;
        try
        {
            var settings = JsonSerializer.Deserialize<LauncherSettings>(
                JsonSerializer.Serialize(_services.Settings, SettingsJson.Options), SettingsJson.Options)!;
            var dotMc = settings.DotMinecraft;
            var id = _services.Installer.IsInstalled(dotMc, entry.Id)
                ? _services.Installer.UniqueVersionId(dotMc, entry.Id)
                : entry.Id;
            var mcVersion = entry.Id;
            var progress = new Progress<BatchProgress>(Browser.ReportInstall);
            await _services.Installer.InstallVanillaAsync(id, entry.Url, settings, progress, cts.Token);

            var javaMajor = 8;
            try
            {
                var version = await _services.Installer.LoadVersionAsync(dotMc, id, cts.Token);
                javaMajor = JavaRequirement.Resolve(mcVersion, version.JavaVersion);
            }
            catch { /* Java 8 兜底，安装器会自行补齐运行时 */ }

            if (selected.Kind == LoaderKind.Fabric && selected.Build is { Length: > 0 } fabric)
                await _services.Installer.InstallFabricAsync(mcVersion, fabric, settings, progress, cts.Token, targetId: id);
            else if (selected.Kind == LoaderKind.Quilt && selected.Build is { Length: > 0 } quilt)
                await _services.Installer.InstallQuiltAsync(mcVersion, quilt, settings, progress, cts.Token, targetId: id);
            else if (selected.Kind == LoaderKind.Forge && selected.Build is { Length: > 0 } forge)
            {
                var installed = await Forge.InstallViaInstallerAsync(
                    ForgeInstallerService.ForgeInstallerUrl(mcVersion, forge), mcVersion, javaMajor,
                    settings, progress, cts.Token);
                AttachLoaderToInstance(mcVersion, forge, installed, id, isNeoForge: false);
            }
            else if (selected.Kind == LoaderKind.NeoForge && selected.Build is { Length: > 0 } neo)
            {
                var installed = await Forge.InstallViaInstallerAsync(
                    ForgeInstallerService.NeoForgeInstallerUrl(mcVersion, neo), mcVersion, javaMajor,
                    settings, progress, cts.Token);
                AttachLoaderToInstance(mcVersion, neo, installed, id, isNeoForge: true);
            }

            Browser.EndInstall($"已创建版本 {id}");
            await _services.State.RefreshAsync();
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

    private void AttachLoaderToInstance(string mcVersion, string build, string? installed,
        string instanceId, bool isNeoForge)
    {
        try
        {
            var loaderId = installed;
            if (string.IsNullOrEmpty(loaderId) || !_services.Installer.IsInstalled(_services.Settings.DotMinecraft, loaderId))
                loaderId = isNeoForge ? $"neoforge-{build}" : $"{mcVersion}-forge-{build}";
            if (!_services.Installer.IsInstalled(_services.Settings.DotMinecraft, loaderId)) return;

            InstanceLayout.AttachInheritedVersion(_services.Settings.DotMinecraft, instanceId, loaderId);
            VersionVisibility.MarkDependency(_services.Settings.DotMinecraft, loaderId);
        }
        catch (Exception ex)
        {
            LauncherLog.Write("forge", $"挂接实例失败（{instanceId}）：{ex.Message}");
        }
    }

    private static async Task<List<LoaderBuild>> SafeBuildsAsync(Func<Task<List<LoaderBuild>>> work)
    {
        try { return await work(); }
        catch { return []; }
    }

    private static async Task<T> WithTimeout<T>(Func<Task<T>> work, int timeoutMs)
    {
        using var cts = new CancellationTokenSource();
        var task = work();
        var finished = await Task.WhenAny(task, Task.Delay(timeoutMs, cts.Token));
        if (finished != task)
            throw new TimeoutException($"拉取超过 {timeoutMs}ms");
        cts.Cancel();
        return await task;
    }
}
