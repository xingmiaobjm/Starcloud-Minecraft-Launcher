using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Starcloud.App.Services;
using Starcloud.App.Shell;
using Starcloud.App.Views.Controls;
using Starcloud.App.Views;
using Starcloud.Core.Plugins;
using Starcloud.Core.Services;
using global::Stellaria.Controls.Controls;

namespace Starcloud.App;

/// <summary>一条外壳路由。<paramref name="InNav"/>=false 的页面（如任务中心）有路由可从标题栏打开，
/// 但侧栏不出条目、也不出选中条。</summary>
public sealed record ShellRoute(string Id, string Name, string Glyph, Func<Control> CreatePage, string? IconKind = null, bool InNav = true)
{
    public bool HasGlyph => IconKind is null;
    public bool IsLab => IconKind == "lab";
    public bool IsProjection => IconKind == "projection";
    public bool IsNova => IconKind == "nova";
    public bool IsSectionStart => string.Equals(Id, "accounts", StringComparison.OrdinalIgnoreCase);
    public Thickness NavigationMargin => IsSectionStart ? new Thickness(0, 11, 0, 2) : new Thickness(0, 2);
}

public partial class MainWindow : Window
{
    private readonly StellariaList _navigation;
    private readonly StellariaList _footer;
    private readonly ContentControl _pageHost;
    private readonly Dictionary<string, Control> _pages = new(StringComparer.OrdinalIgnoreCase);
    private readonly ShellRoute[] _defaultRoutes;
    private ShellRoute[] _routes;
    private PluginHost? _routeHost;
    private bool _navigating;
    private readonly CancellationTokenSource _windowLifetime = new();
    private Avalonia.Media.Imaging.Bitmap? _wallpaper;
    private int _appearanceVersion;
    private (string? Path, long Stamp, int Width)? _wallpaperKey;
    private readonly Starcloud.App.ViewModels.ShellAccountViewModel _profile = new();
    private bool _windowOpened;
    private bool _nativeBackdropBlur = true;

    public MainWindow()
    {
        // UI 组合根先于任何页面创建 VM；AppServices 不再持有/创建 ViewModel。
        LauncherUi.EnsureCreated(AppServices.Instance);
        AvaloniaXamlLoader.Load(this);
        var version = typeof(MainWindow).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>()
            .FirstOrDefault()?.InformationalVersion.Split('+')[0] ?? "0.0.0";
        this.FindControl<TextBlock>("VersionBadgeText")!.Text = $"开发版 V{version}";
        AcrylicBorder.SetBackdrop(this, this.FindControl<AcrylicBackdrop>("CardBackdrop"));
        // 毛玻璃 = 透明 + 模糊：SetBackdrop 只保证能透（Transparent 级别），这里显式要求
        // DWM 亚克力模糊；系统不支持时按 AcrylicBlur → Blur → Transparent 自动降级。
        TransparencyLevelHint = new[] { WindowTransparencyLevel.AcrylicBlur, WindowTransparencyLevel.Blur, WindowTransparencyLevel.Transparent };
        // 实际拿到的透明级别决定能否继续走「窗口透明 + 系统模糊」；Linux 只拿得到 Transparent 时必须回退不透明底。
        PropertyChanged += OnMainWindowPropertyChanged;
        this.FindControl<Grid>("ShellAccount")!.DataContext = _profile;
        _navigation = this.FindControl<StellariaList>("NavigationList")!;
        _footer = this.FindControl<StellariaList>("FooterList")!;
        // 导航选择条跟随切页动画一起滑动（与页面内列表的 180ms 同一手感、受速度倍率缩放）；
        // 不设的话默认 0ms 会瞬移，看起来和页面转场脱节。
        _navigation.SelectionBarAnimationDuration = UiMotion.Scale(TimeSpan.FromMilliseconds(180));
        _footer.SelectionBarAnimationDuration = UiMotion.Scale(TimeSpan.FromMilliseconds(180));
        _pageHost = this.FindControl<ContentControl>("PageHost")!;
        // 路由表来自外壳插件（BuiltinShellPlugin.PageDefinitions）：
        // 外壳只认贡献/定义，不再认识具体页面类型；加页 = 改插件，不改 MainWindow。
        _routes = [.. BuiltinShellPlugin.PageDefinitions
            .Where(d => !d.Separator)
            .Select(d => new ShellRoute(
                Id: d.Tag,
                Name: d.Title,
                Glyph: d.Glyph ?? "",
                CreatePage: d.CreatePage,
                IconKind: IconKindOf(d.Tag),
                InNav: d.InNav))];
        _defaultRoutes = _routes;
        _navigation.ItemsSource = _routes.Where(IsNavRoute).ToArray();
        _footer.ItemsSource = _routes.Where(r => IsFooterRoute(r.Id)).ToArray();
        _navigation.SelectionChanged += OnNavigationChanged;
        _footer.SelectionChanged += OnNavigationChanged;
        LauncherUi.State.NavigationRequested += OnPageNavigationRequested;
        TaskCenterService.Instance.Finished += OnTaskFinished;
        AppServices.Instance.SettingsStore.Changed += OnSettingsChanged;
        // 插件宿主可能晚于窗口创建才绑定（外部插件异步登记）：绑定变化后重建路由，
        // 让贡献的一级导航项无需重启即出现在侧栏。
        PluginsPageRuntimeBinding.Changed += OnPluginRuntimeChanged;
        Closed += (_, _) =>
        {
            PropertyChanged -= OnMainWindowPropertyChanged;
            _dismissOverlay?.Invoke();
            LauncherUi.State.NavigationRequested -= OnPageNavigationRequested;
            TaskCenterService.Instance.Finished -= OnTaskFinished;
            AppServices.Instance.SettingsStore.Changed -= OnSettingsChanged;
            PluginsPageRuntimeBinding.Changed -= OnPluginRuntimeChanged;
            if (_routeHost is not null) _routeHost.ContributionsChanged -= OnPluginContributionsChanged;
            _routeHost = null;
            _windowLifetime.Cancel();
            _profile.Dispose();
            _wallpaper?.Dispose();
        };
        NavigateToPage("Home");
        Opened += async (_, _) =>
        {
            _windowOpened = true;
            UpdateBackdropMode();
            ApplyInitialWindowBounds();
            try
            {
                await AppServices.InitializeAsync();
                RebuildRoutesFromKernel();
                await ApplyAppearanceAsync();
                await _profile.InitializeAsync();
                // 启动完成后热身：首次从导航栏切页的卡顿来自①第一次同步解析 XAML 构页
                // ②第一次 RenderTargetBitmap 快照的管线初始化。空闲优先级预创建其余页面 +
                // 预热一次快照，把这两笔一次性开销挪到用户操作之前。
                _ = WarmUpShellAsync();
            }
            catch (OperationCanceledException) when (_windowLifetime.IsCancellationRequested) { }
            catch (Exception error)
            {
                if (_windowLifetime.IsCancellationRequested || !IsVisible) return;
                var message = new Window
                {
                    Title = "无法加载启动器数据", Width = 520, Height = 220,
                    Content = new TextBlock { Text = error.Message, TextWrapping = Avalonia.Media.TextWrapping.Wrap, Margin = new Thickness(24) },
                    WindowStartupLocation = WindowStartupLocation.CenterOwner,
                };
                await message.ShowDialog(this);
            }
        };
    }

    public string CurrentPage { get; private set; } = "Home";

    /// <summary>
    /// 运行时同步内核贡献点：外部插件新增/移除 Page+NavItem 时重建导航；
    /// 再追加插件宿主声明的一级导航项（规范 2.0 §6.4，跨插件最多 3 个）。
    /// 内核未就绪或贡献为空时回落到 PageDefinitions 生成的默认路由。
    /// </summary>
    private void RebuildRoutesFromKernel()
    {
        var host = PluginsPageRuntimeBinding.Current?.Host;
        if (!ReferenceEquals(host, _routeHost))
        {
            if (_routeHost is not null) _routeHost.ContributionsChanged -= OnPluginContributionsChanged;
            _routeHost = host;
            if (_routeHost is not null) _routeHost.ContributionsChanged += OnPluginContributionsChanged;
        }

        var rebuilt = new List<ShellRoute>();
        if (AppServices.Instance.Kernel is { } kernel)
        {
            var pages = kernel.Contributions.Of(Starcloud.Stellaria.Kernel.ContributionKind.Page)
                .Where(c => c.Payload is Type && !string.IsNullOrEmpty(c.PageId))
                .GroupBy(c => c.PageId!)
                .ToDictionary(g => g.Key, g => (Type)g.Last().Payload!, StringComparer.Ordinal);
            var navs = kernel.Contributions.Of(Starcloud.Stellaria.Kernel.ContributionKind.NavItem)
                .Where(c => !string.IsNullOrEmpty(c.PageId) && c.PageId != "separator" &&
                            !string.Equals(c.Target, "separator", StringComparison.Ordinal))
                .OrderBy(c => c.Order)
                .ThenBy(c => c.Title, StringComparer.Ordinal)
                .ToList();
            if (pages.Count > 0 && navs.Count > 0)
            {
                foreach (var nav in navs)
                {
                    if (!pages.TryGetValue(nav.PageId!, out var type)) continue;
                    rebuilt.Add(new ShellRoute(
                        Id: nav.PageId!,
                        Name: nav.Title,
                        Glyph: nav.Glyph ?? "",
                        CreatePage: () => (Control)Activator.CreateInstance(type)!,
                        IconKind: IconKindOf(nav.PageId!),
                        InNav: !string.Equals(nav.Target, "shortcut", StringComparison.Ordinal)));
                }
            }
        }
        if (rebuilt.Count == 0) rebuilt.AddRange(_defaultRoutes);

        // 插件一级导航插在底部区（日志/设置）之前：底部区必须仍在末尾，侧栏列表另有 IsNavRoute 过滤（排除快捷页）。
        if (host is not null)
        {
            var pluginRoutes = new List<ShellRoute>();
            foreach (var item in host.GetNavItems().Take(3))
            {
                pluginRoutes.Add(new ShellRoute(
                    Id: $"plugin:{item.PluginId}:{item.NavId}",
                    Name: item.Title,
                    Glyph: item.IconGlyph,
                    CreatePage: () => new PluginNavPage(host, item)));
            }
            if (pluginRoutes.Count > 0)
            {
                var footerIndex = rebuilt.FindIndex(r => IsFooterRoute(r.Id));
                rebuilt.InsertRange(footerIndex < 0 ? rebuilt.Count : footerIndex, pluginRoutes);
            }
        }

        _routes = [.. rebuilt];
        // 插件停用后其导航页被摘除：清掉页面缓存，重新启用时重建新实例。
        foreach (var stale in _pages.Keys
                     .Where(k => k.StartsWith("plugin:", StringComparison.Ordinal) &&
                                 !_routes.Any(r => r.Id.Equals(k, StringComparison.OrdinalIgnoreCase)))
                     .ToList())
            _pages.Remove(stale);

        if (_routes.Length >= 2)
        {
            _navigation.ItemsSource = _routes.Where(IsNavRoute).ToArray();
            _footer.ItemsSource = _routes.Where(r => IsFooterRoute(r.Id)).ToArray();
        }
        else
        {
            _navigation.ItemsSource = _routes;
            _footer.ItemsSource = Array.Empty<ShellRoute>();
        }
        var current = _routes.FirstOrDefault(r => r.Id.Equals(CurrentPage, StringComparison.OrdinalIgnoreCase));
        if (current is null && _routes.Length > 0)
        {
            NavigateToPage(_routes[0].Id);
        }
        else if (current is not null)
        {
            _committedNavigation = IsNavRoute(current) ? current : null;
            _committedFooter = IsFooterRoute(current.Id) ? current : null;
            RestoreCommittedSelection();
        }
        Starcloud.Core.Services.LauncherLog.Write("shell",
            $"routes rebuilt from kernel ({_routes.Length}, plugin {_routes.Count(r => r.Id.StartsWith("plugin:", StringComparison.Ordinal))})");
    }

    /// <summary>插件宿主重新绑定（启动完成/关闭）时在 UI 线程重建路由。</summary>
    private void OnPluginRuntimeChanged() => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
    {
        if (_windowLifetime.IsCancellationRequested || !IsVisible) return;
        RebuildRoutesFromKernel();
    });

    /// <summary>插件加载/停用改变了导航或首页卡片：导航在 UI 线程重建，卡片由首页自行刷新。</summary>
    private void OnPluginContributionsChanged() => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
    {
        if (_windowLifetime.IsCancellationRequested || !IsVisible) return;
        RebuildRoutesFromKernel();
    });

    /// <summary>导航图标的特殊形态（lab/projection/nova 用品牌 SVG，其余用字体字形）。</summary>
    private static string? IconKindOf(string tag) => tag switch
    {
        "Lab" => "lab",
        "Projections" => "projection",
        "Nova" => "nova",
        _ => null,
    };

    /// <summary>底部区路由（日志/设置），由外壳插件定义里的 Footer 决定。</summary>
    private static bool IsFooterRoute(string id) =>
        BuiltinShellPlugin.PageDefinitions.Any(d => d.Footer &&
            string.Equals(d.Tag, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>侧栏一级导航项：不是底部区、且不是快捷页（InNav=false，例如任务中心）。</summary>
    private static bool IsNavRoute(ShellRoute route) => route.InNav && !IsFooterRoute(route.Id);
    public bool IsNavigationPaneOpen { get; private set; }

    /// <summary>设置页拖动「毛玻璃强度」时的即时预览：不等落盘，直接改轻纱（仅无壁纸态）。</summary>
    internal void PreviewAcrylicVeil(double opacity)
    {
        if (_wallpaper is not null) return; // 有壁纸时滑条作用于壁纸遮罩，落盘后由外观刷新统一处理
        var veil = this.FindControl<Border>("ContentVeil");
        if (veil is null) return;
        var dark = ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark;
        veil.Background = new Avalonia.Media.SolidColorBrush(dark ? Avalonia.Media.Colors.Black : Avalonia.Media.Colors.White);
        veil.Opacity = Math.Clamp(opacity, 0, 1);
    }

    private void OnSettingsChanged() => Avalonia.Threading.Dispatcher.UIThread.Post(async () =>
    {
        try { await ApplyAppearanceAsync(); }
        catch (OperationCanceledException) when (_windowLifetime.IsCancellationRequested) { }
        catch (Exception error) { LauncherUi.State.ReportError($"应用外观失败：{error.Message}"); }
    });

    public async Task ApplyAppearanceAsync()
    {
        var revision = ++_appearanceVersion;
        var settings = await AppServices.Instance.SettingsStore.ReadAsync();
        _windowLifetime.Token.ThrowIfCancellationRequested();
        new AppearanceService().ApplyTheme(settings.Theme, this);
        // 跟手光斑只在动效等级高于「较少」（均衡 / 全部）时启用；「极少」「较少」保持无悬停特效。
        global::Stellaria.Controls.Controls.HoverSurface.SetIsGlowEnabled(this,
            settings.UiMotionLevel is "balanced" or "full" or "");
        var path = AppearanceService.ResolveBackgroundPath(settings);
        var decodeWidth = Math.Clamp((int)(Bounds.Width * RenderScaling), 1024, 2560);
        var key = (path, path is null ? 0 : File.GetLastWriteTimeUtc(path).Ticks, decodeWidth);
        var bitmap = _wallpaper;
        if (_wallpaperKey != key)
        {
            bitmap = path is null ? null : await Task.Run(() =>
            {
                using var stream = File.OpenRead(path);
                return Avalonia.Media.Imaging.Bitmap.DecodeToWidth(stream, decodeWidth);
            }, _windowLifetime.Token);
            if (_windowLifetime.IsCancellationRequested || revision != _appearanceVersion) { bitmap?.Dispose(); return; }
        }
        if (_windowLifetime.IsCancellationRequested || revision != _appearanceVersion) return;
        var layer = this.FindControl<Border>("WallpaperLayer")!;
        var previous = _wallpaper;
        _wallpaper = bitmap;
        _wallpaperKey = key;
        layer.Background = CreateWallpaperBrush(bitmap, settings.BackgroundFit);
        layer.Opacity = Math.Clamp(settings.BackgroundImageOpacity, 0.2, 1);
        layer.Effect = settings.BackgroundBlurRadius > 0 ? new Avalonia.Media.BlurEffect { Radius = Math.Clamp(settings.BackgroundBlurRadius, 0, 64) } : null;
        var dark = ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark;
        var mask = settings.BackgroundFollowTheme || settings.BackgroundMaskOpacity is null
            ? dark ? 0.45 : 0.25 : Math.Clamp(settings.BackgroundMaskOpacity.Value, 0, 1);
        this.FindControl<Border>("WallpaperMask")!.Background = new Avalonia.Media.SolidColorBrush(dark ? Avalonia.Media.Colors.Black : Avalonia.Media.Colors.White, bitmap is null ? 0 : mask);
        var veil = this.FindControl<Border>("ContentVeil")!;
        if (bitmap is null)
        {
            // 无壁纸：调色层直接用应用主题色（浅色白纱 / 深色黑纱），浓度由「毛玻璃强度」控制——
            // 毛玻璃的色调跟应用主题走，而不是 DWM 材质默认的系统主题色。
            veil.Background = new Avalonia.Media.SolidColorBrush(dark ? Avalonia.Media.Colors.Black : Avalonia.Media.Colors.White);
            veil.Opacity = mask;
        }
        else
        {
            // 有壁纸：恢复默认轻纱（半透明 LayerFill），浓度仍由壁纸遮罩承担。
            veil.Background = this.TryFindResource("LayerFillColorDefaultBrush", out var layerFill) && layerFill is Avalonia.Media.IBrush fill
                ? fill : Avalonia.Media.Brushes.Transparent;
            veil.Opacity = 1;
        }
        ApplyCardSurfaceOpacity(settings.CardSurfaceOpacity ?? 1.0);
        // 主题切换后底色的主题资源也变了：重刷一次回退底色/透明底。
        ApplyBackdropSurface(_nativeBackdropBlur);
        if (!ReferenceEquals(previous, bitmap)) previous?.Dispose();
    }

    private void OnMainWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == TopLevel.ActualTransparencyLevelProperty && _windowOpened)
            UpdateBackdropMode();
    }

    private void UpdateBackdropMode()
    {
        _nativeBackdropBlur = ProvidesNativeBackdropBlur(ActualTransparencyLevel);
        ApplyBackdropSurface(_nativeBackdropBlur);
    }

    private static bool ProvidesNativeBackdropBlur(WindowTransparencyLevel level) =>
        level == WindowTransparencyLevel.AcrylicBlur || level == WindowTransparencyLevel.Blur;

    /// <summary>
    /// 系统级背景模糊是否可用：只有 DWM / 合成器真的会模糊窗口背后时才保持窗口透明；
    /// 否则（典型：Ubuntu GNOME Wayland 经 XWayland，Avalonia 只能拿到 Transparent）
    /// 透明窗口会清晰透出桌面，只剩半透明色板 —— 即「透明的有色玻璃」。
    /// 回退为不透明主题底色 + 应用内模糊背景（卡片仍从 AcrylicBackdrop 取模糊快照），
    /// 桌面不再透出；有壁纸时壁纸与遮罩照常叠在底色上。
    /// </summary>
    internal void ApplyBackdropSurface(bool nativeBlur)
    {
        _nativeBackdropBlur = nativeBlur;
        var baseLayer = this.FindControl<Border>("BackdropBase");
        if (baseLayer is null) return;
        if (nativeBlur)
        {
            Background = Avalonia.Media.Brushes.Transparent;
            baseLayer.Background = Avalonia.Media.Brushes.Transparent;
        }
        else
        {
            var pane = this.TryFindResource("AppPaneBackgroundBrush", out var resource) &&
                       resource is Avalonia.Media.IBrush brush
                ? brush
                : new Avalonia.Media.SolidColorBrush(
                    ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark
                        ? Avalonia.Media.Color.Parse("#161616")
                        : Avalonia.Media.Color.Parse("#F6F6F6"));
            Background = pane;
            baseLayer.Background = pane;
        }
        this.FindControl<AcrylicBackdrop>("CardBackdrop")?.InvalidateBackdrop();
    }

    /// <summary>设置页拖动「卡片不透明度」时的即时预览。</summary>
    internal void PreviewCardSurfaceOpacity(double opacity) => ApplyCardSurfaceOpacity(opacity);

    /// <summary>按填充方式生成壁纸画刷：fill=填满裁剪 / fit=完整显示 / tile=按原始分辨率平铺。</summary>
    private static Avalonia.Media.ImageBrush? CreateWallpaperBrush(Avalonia.Media.Imaging.Bitmap? bitmap, string? fit)
    {
        if (bitmap is null) return null;
        var brush = new Avalonia.Media.ImageBrush(bitmap);
        switch (fit)
        {
            case "fit":
                brush.Stretch = Avalonia.Media.Stretch.Uniform;
                break;
            case "tile":
                brush.TileMode = Avalonia.Media.TileMode.Tile;
                brush.Stretch = Avalonia.Media.Stretch.Fill;
                // 贴片尺寸取图片原始像素：一个 tile 就是一整张原图，按原分辨率重复。
                brush.DestinationRect = new RelativeRect(0, 0,
                    bitmap.PixelSize.Width, bitmap.PixelSize.Height, RelativeUnit.Absolute);
                break;
            default:
                brush.Stretch = Avalonia.Media.Stretch.UniformToFill;
                break;
        }
        return brush;
    }

    /// <summary>空闲热身：预创建侧栏页面 + 预热转场快照管线，消除首次切换卡顿。</summary>
    private async Task WarmUpShellAsync()
    {
        try
        {
            foreach (var route in _routes)
            {
                if (_windowLifetime.IsCancellationRequested) return;
                await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (!_pages.ContainsKey(route.Id)) _pages[route.Id] = route.CreatePage();
                }, Avalonia.Threading.DispatcherPriority.Background);
            }
            if (_windowLifetime.IsCancellationRequested) return;
            // 独立拍一张再立即释放，只预热管线；不触碰 _pendingTransitionSnapshot，避免与进行中的导航抢快照。
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
                PageTransitionAnimator.CaptureSnapshot(this, _pageHost, _pageHost.Content as Control)?.Dispose(),
                Avalonia.Threading.DispatcherPriority.Background);
        }
        catch
        {
            // 热身失败不影响任何功能：对应成本会退回首次导航时支付。
        }
    }

    /// <summary>卡片不透明度：改全局 AppSurfaceBrush 的 alpha（RGB 跟主题），1 = 实心卡片。</summary>
    internal static void ApplyCardSurfaceOpacity(double opacity)
    {
        if (Avalonia.Application.Current is not { } app) return;
        var alpha = (byte)Math.Round(Math.Clamp(opacity, 0.4, 1.0) * 255);
        // 直接遍历主题字典逐个改画刷：Application.TryFindResource 不带主题变体解析不到
        // ThemeDictionaries 里的条目（会静默失败），这里两种主题的实例都改掉，切换主题后仍然生效。
        var applied = false;
        foreach (var provider in app.Resources.ThemeDictionaries.Values)
        {
            if (provider is not Avalonia.Controls.IResourceNode node ||
                !node.TryGetResource("AppSurfaceBrush", null, out var resource) ||
                resource is not Avalonia.Media.SolidColorBrush brush) continue;
            var color = brush.Color;
            brush.Color = Avalonia.Media.Color.FromArgb(alpha, color.R, color.G, color.B);
            applied = true;
        }
        if (applied) return;
        // 兜底：字典结构变化时退回普通资源查找（无主题变体）。
        if (app.TryFindResource("AppSurfaceBrush", out var fallback) &&
            fallback is Avalonia.Media.SolidColorBrush plain)
        {
            var color = plain.Color;
            plain.Color = Avalonia.Media.Color.FromArgb(alpha, color.R, color.G, color.B);
        }
    }

    private async void OnPageNavigationRequested(string destination, string? context)
    {
        try { await NavigateToPageAsync(destination, context); }
        catch (Exception error) { LauncherUi.State.ReportError(error.Message); }
    }

    public void NavigateToPage(string pageName)
    {
        // Non-detail routes still commit synchronously when no flush is necessary.
        // The guarded path is observable through NavigateToPageAsync for callers that await it.
        var navigation = NavigateToPageAsync(pageName);
        if (!navigation.IsCompletedSuccessfully) _ = ObserveNavigationAsync(navigation);
    }

    /// <summary>任务收尾时在左上角提示（只对可取消的真实安装/下载任务提示，聚合型任务不刷屏）。</summary>
    private void OnTaskFinished(AppTask task, AppTaskState state)
    {
        if (!task.CanCancel) return;
        if (!Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() => OnTaskFinished(task, state));
            return;
        }
        switch (state)
        {
            case AppTaskState.Completed:
                Toast.Show($"{task.Title} 完成");
                break;
            case AppTaskState.Failed:
                Toast.Show($"{task.Title} 失败：{task.Detail}", ToastKind.Error, TimeSpan.FromSeconds(6));
                break;
            case AppTaskState.Cancelled:
                Toast.Show($"{task.Title} 已取消");
                break;
        }
    }

    private void OnNavigationChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_navigating && e.AddedItems.Count > 0 && e.AddedItems[0] is ShellRoute route)
            NavigateToPage(route.Id);
    }

    private void Shortcut_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: "Tasks" })
        {
            // 「任务中心」是侧栏之外的快捷页（InNav=false）：只从标题栏进入，按内容页方式横向进场。
            NavigateToPage("Tasks");
            return;
        }
        if (sender is Button { Tag: "Nova" } button)
        {
            var panel = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), RowSpacing = 12, Width = 420, Height = Math.Clamp(Bounds.Height - 110, 300, 650) };
            var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            header.Children.Add(new TextBlock { Text = "Nova", FontSize = 18, FontWeight = Avalonia.Media.FontWeight.SemiBold, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center });
            var settings = new Button { Content = "设置", Classes = { "subtle" } };
            Grid.SetColumn(settings, 1);
            header.Children.Add(settings);
            panel.Children.Add(header);
            var chat = new Starcloud.App.Views.Controls.NovaChatView();
            Grid.SetRow(chat, 1);
            panel.Children.Add(chat);
            var flyout = new Avalonia.Controls.Flyout { Content = panel, Placement = Avalonia.Controls.PlacementMode.BottomEdgeAlignedRight };
            settings.Click += (_, _) => { flyout.Hide(); NavigateToPage("Nova"); };
            flyout.ShowAt(button);
            return;
        }
        if (sender is Button { Tag: string route }) NavigateToPage(route);
    }

    private void NavigationToggle_Click(object? sender, RoutedEventArgs e)
        => SetNavigationPaneOpen(!IsNavigationPaneOpen);

    private void NavigationDismiss_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        SetNavigationPaneOpen(false);
        e.Handled = true;
    }

    private void SetNavigationPaneOpen(bool open)
    {
        IsNavigationPaneOpen = open;
        var pane = this.FindControl<Grid>("NavigationPane")!;
        pane.Width = open ? 232 : 48;
        pane.Classes.Set("expanded", open);
        this.FindControl<Border>("NavigationDismissLayer")!.IsVisible = open;
    }

    private void TitleBar_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        // The original launcher has a fixed desktop layout; a double click must not maximize it.
        if (e.ClickCount == 1) BeginMoveDrag(e);
        e.Handled = true;
    }

    private void MinimizeButton_Click(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void CloseButton_Click(object? sender, RoutedEventArgs e) => Close();
}
