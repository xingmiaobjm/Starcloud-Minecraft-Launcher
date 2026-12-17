using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia;
using Avalonia.Layout;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Starcloud.App.Services;
using Starcloud.App.Shell;
using Starcloud.App.ViewModels;
using Starcloud.App.Views.Dialogs;
using Starcloud.App.Views.Shared;
using Starcloud.App.Views.Controls;
using Starcloud.App.Views.Plugins;
using Starcloud.Core.Plugins;
using Starcloud.Core.Services;
using global::Stellaria.Controls.Animations;
using global::Stellaria.Controls.Controls;

namespace Starcloud.App.Views;

public partial class HomePage : UserControl
{
    private bool _versionsCollapsed;
    private double _expandedCardWidth;
    private double _expandedCardHeight;
    private double _expandedAccountWidth;
    private double _expandedAccountHeight;
    // 折叠前两张卡在网格里的槽位：折叠会把槽位临时拉成整行贴右，展开时要原样还原。
    private (int Column, int ColumnSpan) _expandedVersionCell = (0, 8);
    private (int Column, int ColumnSpan) _expandedAccountCell = (8, 4);
    private const double CollapsedCardWidth = 280;
    private const double CollapsedCardHeight = 88;
    private TimeSpan _cardAnimationDuration = TimeSpan.FromMilliseconds(300);
    private bool _accountCollapsed;
    private HomeLayoutConfig _layout = HomeLayoutConfig.Default();
    private ToolboxWindow? _toolbox;
    private PluginHost? _pluginCardHost;
    // 账户类型切换：点击前拍旧头像/ID 快照，切换后旧快照与新徽章按方向羽化交替。
    private Avalonia.Media.Imaging.RenderTargetBitmap? _accountModeSnapshot;
    private Rect _accountModeSnapshotBounds;
    private int _accountModeBeforeSwitch = -1;
    // 每轮切换一个代际：只有最新代际能落最终状态，快速连点不会互相覆盖。
    private int _accountSwitchGeneration;
    private bool _accountSwitchAnimating;
    private bool _accountPillInitialized;
    private Task _accountPillChain = Task.CompletedTask;
    private double _accountPillX, _accountPillY;
    private LauncherViewModel State => LauncherUi.State;
    public HomePage()
    {
        AvaloniaXamlLoader.Load(this);
        ModPackDropHandler.Attach(this);
        DataContext = State;
        if (this.FindControl<ListBox>("AccountModeBar") is { } modeBar)
        {
            // 隧道阶段先于子项/绑定处理，能拿到"切换前"的画面。
            modeBar.AddHandler(PointerPressedEvent, OnAccountModePressed, RoutingStrategies.Tunnel);
            modeBar.SelectionChanged += OnAccountModeChanged;
            modeBar.SizeChanged += (_, _) => SyncAccountPill(animate: false);
        }
        BuildOptionalCards();
        Loaded += async (_, _) =>
        {
            State.PropertyChanged -= OnStatePropertyChanged;
            State.PropertyChanged += OnStatePropertyChanged;
            // 置顶/收藏：先羽化旧列表，数据重排后再逐条羽化入场。
            State.FlagTransitionOut = ExitVersionListAsync;
            State.FlagTransitionIn += OnFlagTransitionIn;
            var versionList = this.FindControl<StellariaList>("HomeVersionList");
            if (versionList is not null)
            {
                versionList.SelectionBarAnimationDuration = UiMotion.Scale(TimeSpan.FromMilliseconds(180));
                // 入场期间列表与选择条都先藏起来，揭示时再一起出现。
                versionList.Opacity = 0;
                ListReveal.HideSelectionBar(versionList);
            }
            _layout = new HomeLayoutStore().Load();
            await State.InitializeAsync();
            ApplySavedLayout();
            PluginsPageRuntimeBinding.Changed += OnPluginRuntimeChanged;
            RefreshPluginHomeCards();
            PlayCardEntrance();
            // 首次布局完成后把选中滑动块摆到当前项（不做动画）。
            Avalonia.Threading.Dispatcher.UIThread.Post(() => SyncAccountPill(animate: false),
                Avalonia.Threading.DispatcherPriority.Loaded);
            if (versionList is not null) ListReveal.FeatherIn(this, versionList);
        };
        Unloaded += (_, _) =>
        {
            State.PropertyChanged -= OnStatePropertyChanged;
            State.FlagTransitionOut = null;
            State.FlagTransitionIn -= OnFlagTransitionIn;
            // 离场/交错入场中途切走页面时恢复可见，避免缓存页回来时是透明的。
            if (this.FindControl<StellariaList>("HomeVersionList") is { } list)
            {
                list.Opacity = 1;
                foreach (var row in list.GetRealizedContainers()) row.Opacity = 1;
            }
            // 离场时清掉账户切换快照，避免缓存页残留旧画面；代际 +1 让在途动画不再落状态。
            ++_accountSwitchGeneration;
            _accountSwitchAnimating = false;
            _accountModeSnapshot?.Dispose();
            _accountModeSnapshot = null;
            if (this.FindControl<Panel>("AccountBadgeOverlay") is { } overlay) overlay.Children.Clear();
            if (this.FindControl<StackPanel>("AccountBadge") is { } badge) badge.Opacity = 1;
            PluginsPageRuntimeBinding.Changed -= OnPluginRuntimeChanged;
            if (_pluginCardHost is not null) _pluginCardHost.ContributionsChanged -= OnPluginContributionsChanged;
            _pluginCardHost = null;
            CloseToolbox();
        };
    }

    // ── 账户类型切换：旧头像/ID 快照按方向羽化退出，新徽章从反方向羽化进入 ──
    private void OnAccountModePressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (this.FindControl<ListBox>("AccountModeBar") is not { } bar) return;
        if (e.Source is not Visual source ||
            source.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not { } item) return;
        var index = bar.IndexFromContainer(item);
        // 每一次用户发起的切换都要记录（动画中也要能继续切换）；
        // 但动画进行中不拍快照——徽章正处于半透明/位移中间态，拍下来会变成脏影。
        var requested = index >= 0 && index != State.AccountModeIndex;
        _accountModeBeforeSwitch = requested ? State.AccountModeIndex : -1;
        if (!requested) return;
        if (!_accountSwitchAnimating) CaptureAccountBadgeSnapshot();
    }

    private void CaptureAccountBadgeSnapshot()
    {
        if (this.FindControl<StackPanel>("AccountBadge") is not { } badge ||
            badge.Bounds.Width < 1 || badge.Bounds.Height < 1) return;
        // RenderTargetBitmap 按逻辑单位绘制：位图尺寸必须与逻辑尺寸 1:1、DPI 固定 96，
        // 否则内容只占位图一角，再被 Image 拉伸后表现为"突然放大"（与转场器同一约定）。
        var pixelSize = new PixelSize(
            Math.Max(1, (int)Math.Ceiling(badge.Bounds.Width)),
            Math.Max(1, (int)Math.Ceiling(badge.Bounds.Height)));
        var bitmap = new Avalonia.Media.Imaging.RenderTargetBitmap(pixelSize, new Vector(96, 96));
        // 透明底上做亚像素抗锯齿，混色后笔画会发彩、发碎（运动中表现为"拖影"）；
        // 捕获期间降为灰度抗锯齿（与转场器 TryCapture 同一处理）。
        var previousTextMode = TextOptions.GetTextRenderingMode(badge);
        TextOptions.SetTextRenderingMode(badge, TextRenderingMode.Antialias);
        try
        {
            bitmap.Render(badge);
        }
        finally
        {
            TextOptions.SetTextRenderingMode(badge, previousTextMode);
        }
        _accountModeSnapshot?.Dispose();
        _accountModeSnapshot = bitmap;
        _accountModeSnapshotBounds = badge.Bounds;
    }

    private void OnAccountModeChanged(object? sender, SelectionChangedEventArgs e)
    {
        var newIndex = (sender as ListBox)?.SelectedIndex ?? State.AccountModeIndex;
        var oldIndex = _accountModeBeforeSwitch;
        _accountModeBeforeSwitch = -1;
        var snapshot = _accountModeSnapshot;
        _accountModeSnapshot = null;
        var requested = oldIndex >= 0 && newIndex >= 0 && IsLoaded;
        // 选中滑动块跟随（用户切换带滑动动画，程序化切换直接落位）。
        SyncAccountPill(animate: requested);
        // 只对"用户点击触发"的切换播放内容动画；程序化设置（启动/重排）保持原样。
        if (!requested)
        {
            snapshot?.Dispose();
            return;
        }
        if (this.FindControl<StackPanel>("AccountBadge") is not { } badge ||
            this.FindControl<Panel>("AccountBadgeOverlay") is not { } overlay) return;
        var forward = newIndex > oldIndex;
        var generation = ++_accountSwitchGeneration;
        _accountSwitchAnimating = true;
        overlay.Children.Clear();
        if (snapshot is not null)
        {
            var image = new Image
            {
                Source = snapshot,
                Width = _accountModeSnapshotBounds.Width,
                Height = _accountModeSnapshotBounds.Height,
                Stretch = Avalonia.Media.Stretch.Fill,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            overlay.Children.Add(image);
            _ = ExitAccountSnapshotAsync(overlay, image, snapshot, forward);
        }
        _ = EnterAccountBadgeAsync(badge, forward, generation);
    }

    /// <summary>把选中滑动块摆到当前选中项；animate=false 时直接落位（首帧/尺寸变化）。</summary>
    private void SyncAccountPill(bool animate)
    {
        if (this.FindControl<ListBox>("AccountModeBar") is not { } bar ||
            this.FindControl<Border>("AccountModePill") is not { } pill) return;
        if (bar.SelectedIndex < 0 || bar.ContainerFromIndex(bar.SelectedIndex) is not Control item)
        {
            pill.IsVisible = false;
            return;
        }
        // 滑块与列表同层（同一 Grid），坐标必须换算到滑块的父容器；
        // 之前对 host 取坐标漏算了 Border+Padding 的 (9,7) 偏移，滑块整体右移下移、压出容器边框。
        if (pill.Parent is not Visual pillParent) return;
        var position = item.TranslatePoint(new Point(0, 0), pillParent);
        if (position is null) return;
        var targetX = position.Value.X + 3;
        // 滑块在格子内左右各缩 3px、上下各缩 1px；高度下限不能高于 (项高-2)，
        // 否则下限生效会把底部吞掉、只剩顶部大间隙（上下不对称）。
        var targetY = position.Value.Y + 1;
        var targetWidth = Math.Max(32, item.Bounds.Width - 6);
        var targetHeight = Math.Max(24, item.Bounds.Height - 2);
        pill.IsVisible = true;
        if (!animate || !_accountPillInitialized)
        {
            pill.RenderTransform = new TranslateTransform(targetX, targetY);
            pill.Width = targetWidth;
            pill.Height = targetHeight;
            _accountPillX = targetX;
            _accountPillY = targetY;
            _accountPillInitialized = true;
            return;
        }
        // 串行化滑动：快速连点时前一段先落位，再滑向新目标，不会互相抢属性。
        var previous = _accountPillChain;
        var fromX = _accountPillX;
        var fromY = _accountPillY;
        var fromWidth = pill.Width;
        var fromHeight = pill.Height;
        _accountPillX = targetX;
        _accountPillY = targetY;
        _accountPillChain = AnimateAccountPillAsync(previous, pill,
            fromX, fromY, targetX, targetY, fromWidth, fromHeight, targetWidth, targetHeight);
    }

    private static async Task AnimateAccountPillAsync(Task previous, Border pill,
        double fromX, double fromY, double toX, double toY,
        double fromWidth, double fromHeight, double toWidth, double toHeight)
    {
        try { await previous.WaitAsync(TimeSpan.FromSeconds(1)); } catch { }
        await TweenAccountPillAsync(pill, fromX, fromY, toX, toY,
            fromWidth, fromHeight, toWidth, toHeight,
            UiMotion.Scale(TimeSpan.FromMilliseconds(180)));
    }

    /// <summary>
    /// DispatcherTimer 驱动的补间（CubicEaseOut，约 60fps）。Avalonia 12 里
    /// Animation.RunAsync 对 RenderTransformProperty 不产出中间帧（点击瞬间落终点），
    /// RequestAnimationFrame 在无渲染循环时又会同步跑完整段；这里用定时器显式插值，
    /// 真实窗口与 headless 都能稳定看到滑动。
    /// </summary>
    private static async Task TweenAccountPillAsync(Border pill,
        double fromX, double fromY, double toX, double toY,
        double fromWidth, double fromHeight, double toWidth, double toHeight, TimeSpan duration)
    {
        var totalMs = Math.Max(1.0, duration.TotalMilliseconds);
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Apply(double t)
        {
            var eased = 1 - Math.Pow(1 - t, 3);
            pill.RenderTransform = new TranslateTransform(
                fromX + (toX - fromX) * eased, fromY + (toY - fromY) * eased);
            if (Math.Abs(fromWidth - toWidth) > 0.1)
                pill.Width = fromWidth + (toWidth - fromWidth) * eased;
            if (Math.Abs(fromHeight - toHeight) > 0.1)
                pill.Height = fromHeight + (toHeight - fromHeight) * eased;
        }
        // 先把滑块钉在起点，避免第一个 tick 之前仍停在旧终值上。
        Apply(0);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        timer.Tick += (_, _) =>
        {
            var t = 1.0;
            try
            {
                var elapsed = (System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000.0 /
                              System.Diagnostics.Stopwatch.Frequency;
                t = Math.Clamp(elapsed / totalMs, 0.0, 1.0);
                Apply(t);
            }
            catch { }
            if (t >= 1)
            {
                timer.Stop();
                completion.TrySetResult();
            }
        };
        timer.Start();
        await completion.Task;
    }

    private static async Task ExitAccountSnapshotAsync(Panel overlay, Image image,
        Avalonia.Media.Imaging.RenderTargetBitmap snapshot, bool forward)
    {
        try
        {
            // forward（如 正版→离线）：旧徽章向左羽化退出；返回方向相反。
            await StellariaAnim.ExitAsync(image, MotionPresets.PageExit.With(
                direction: forward ? MotionDirection.FromLeft : MotionDirection.FromRight,
                distance: 64,
                duration: UiMotion.Scale(TimeSpan.FromMilliseconds(180)),
                fromOpacity: 0));
        }
        catch { }
        finally
        {
            overlay.Children.Remove(image);
            snapshot.Dispose();
        }
    }

    private async Task EnterAccountBadgeAsync(StackPanel badge, bool forward, int generation)
    {
        try
        {
            badge.Opacity = 0;
            // 旧徽章先退一小段再进新的：两层文字错开出现，避免叠在一起读起来有重影。
            await Task.Delay(UiMotion.Scale(TimeSpan.FromMilliseconds(70)));
            if (generation != _accountSwitchGeneration) return; // 已被更新的切换取代
            await StellariaAnim.EnterAsync(badge, MotionPresets.PageEnter.With(
                direction: forward ? MotionDirection.FromRight : MotionDirection.FromLeft,
                distance: 64,
                duration: UiMotion.Scale(TimeSpan.FromMilliseconds(260)),
                easing: new CubicEaseOut()));
        }
        catch { }
        finally
        {
            // 只有最新代际负责落最终可见状态；被取代的动画不能把新动画中的徽章提前点亮。
            if (generation == _accountSwitchGeneration)
            {
                badge.Opacity = 1;
                _accountSwitchAnimating = false;
            }
        }
    }

    private Task ExitVersionListAsync()
    {
        if (this.FindControl<StellariaList>("HomeVersionList") is not { IsVisible: true } list)
            return Task.CompletedTask;
        return StellariaAnim.ExitAsync(
            list,
            MotionPresets.PageExit.With(
                direction: MotionDirection.None,
                distance: 0,
                duration: UiMotion.Scale(TimeSpan.FromMilliseconds(130)),
                fromOpacity: 0));
    }

    private void OnFlagTransitionIn() => _ = EnterVersionListAsync();

    private async Task EnterVersionListAsync()
    {
        if (this.FindControl<StellariaList>("HomeVersionList") is not { } list) return;
        // 等 ItemsSource 重绑并完成一次布局，拿到新顺序的行容器。
        await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Loaded);
        var rows = list.GetRealizedContainers().OfType<Control>().Where(c => c.IsVisible).ToList();
        // 先压成透明再显示容器，避免重排后的列表闪一帧。
        foreach (var row in rows) row.Opacity = 0;
        list.Opacity = 1;
        if (rows.Count == 0) return;
        await StellariaAnim.EnterStaggeredAsync(
            rows,
            MotionPresets.ListFeatherLeft.With(
                duration: UiMotion.Scale(TimeSpan.FromMilliseconds(260)),
                distance: 18),
            UiMotion.Scale(TimeSpan.FromMilliseconds(24)));
    }

    private void BuildOptionalCards()
    {
        var grid = this.FindControl<CardGridPanel>("HomeCards");
        if (grid is null) return;
        foreach (var spec in HomeCardCatalog.All.Skip(2))
        {
            var card = HomeOptionalCardFactory.Create(spec.Type, State, () => State.RequestNavigation("accounts"));
            CardGridPanel.SetCardId(card, spec.Type);
            CardGridPanel.SetCardType(card, spec.Type);
            CardGridPanel.SetColumn(card, 0);
            CardGridPanel.SetRow(card, 0);
            CardGridPanel.SetColumnSpan(card, spec.DefaultColumnSpan);
            CardGridPanel.SetRowSpan(card, spec.DefaultRowSpan);
            card.IsVisible = false;
            grid.Children.Add(card);
        }
    }

    /// <summary>插件宿主重新绑定（启动完成/关闭）时刷新首页卡片。</summary>
    private void OnPluginRuntimeChanged() => Dispatcher.UIThread.Post(RefreshPluginHomeCards);

    private void OnPluginContributionsChanged() => Dispatcher.UIThread.Post(() =>
    {
        if (IsLoaded) RefreshPluginHomeCards();
    });

    /// <summary>
    /// 渲染插件声明的首页卡片（规范 2.0 §6.2 contributes.homeCards）：一张卡片一个带边框容器，
    /// 内容走声明式视图；插件加载完成或停用后由 ContributionsChanged 触发重建。
    /// </summary>
    private void RefreshPluginHomeCards()
    {
        if (this.FindControl<ScrollViewer>("PluginHomeCardsHost") is not { } hostHost ||
            this.FindControl<WrapPanel>("PluginHomeCards") is not { } panel) return;
        var pluginHost = PluginsPageRuntimeBinding.Current?.Host;
        if (!ReferenceEquals(pluginHost, _pluginCardHost))
        {
            if (_pluginCardHost is not null) _pluginCardHost.ContributionsChanged -= OnPluginContributionsChanged;
            _pluginCardHost = pluginHost;
            if (_pluginCardHost is not null) _pluginCardHost.ContributionsChanged += OnPluginContributionsChanged;
        }

        panel.Children.Clear();
        if (pluginHost is not null)
        {
            foreach (var card in pluginHost.GetHomeCards())
            {
                var content = new StackPanel { Spacing = 8, MinWidth = 220, MaxWidth = 420 };
                content.Children.Add(new TextBlock
                {
                    Text = card.Title,
                    FontSize = 14,
                    FontWeight = FontWeight.Medium,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                });
                content.Children.Add(PluginContributedView.Create(pluginHost, card.PluginId, card.EntryPath));
                var border = new Border
                {
                    CornerRadius = new CornerRadius(14),
                    Padding = new Thickness(14),
                    Child = content,
                };
                if (this.TryFindResource("AppSurfaceBrush", out var background) && background is IBrush backgroundBrush)
                    border.Background = backgroundBrush;
                if (this.TryFindResource("AppBorderBrush", out var borderStroke) && borderStroke is IBrush stroke)
                {
                    border.BorderBrush = stroke;
                    border.BorderThickness = new Thickness(1);
                }
                panel.Children.Add(border);
            }
        }
        hostHost.IsVisible = panel.Children.Count > 0;
    }
    private void Download_Click(object? sender, RoutedEventArgs e) => State.RequestNavigation("download");
    private bool _cardsEntered;

    /// <summary>首页卡片依次浮起（只在页面首次加载时播放，缓存页重新挂载不重播）。</summary>
    private void PlayCardEntrance()
    {
        if (_cardsEntered) return;
        var grid = this.FindControl<CardGridPanel>("HomeCards");
        if (grid is null) return;

        var cards = grid.Children.OfType<Control>().Where(c => c.IsVisible).ToList();
        if (cards.Count == 0) return;

        _cardsEntered = true;
        _ = StellariaAnim.EnterStaggeredAsync(
            cards,
            MotionPresets.CardRise.With(duration: UiMotion.Scale(TimeSpan.FromMilliseconds(260)), distance: 18),
            UiMotion.Scale(TimeSpan.FromMilliseconds(40)));
    }

    private void ApplySavedLayout()
    {
        var grid = this.FindControl<CardGridPanel>("HomeCards");
        if (grid is null) return;
        grid.IsEditing = false;
        grid.ApplyLayout(_layout);
    }
    private void Accounts_Click(object? sender, RoutedEventArgs e) => State.RequestNavigation("accounts");
    private void SwitchAccount_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button button) return;
        var menu = new ContextMenu();
        foreach (var account in State.ModeAccounts)
        {
            var item = new MenuItem { Header = account.Username };
            item.Click += (_, _) => State.SelectedAccount = account;
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var manage = new MenuItem { Header = "管理账户" };
        manage.Click += (_, _) => State.RequestNavigation("accounts");
        menu.Items.Add(manage);
        menu.Open(button);
    }
    private void HomeLayout_Click(object? sender, RoutedEventArgs e)
    {
        var grid = this.FindControl<CardGridPanel>("HomeCards");
        if (grid is null) return;
        if (_toolbox is { IsVisible: true }) { CloseToolbox(); return; }
        grid.IsEditing = true;
        _toolbox = new ToolboxWindow();
        _toolbox.SizeRequested += (_, size) =>
        {
            if (grid.SelectedCard is { } card) grid.TryApplyCardSize(card, size.ColumnSpan, size.RowSpan);
            Grid_SelectionChanged(grid, EventArgs.Empty);
        };
        _toolbox.RemoveRequested += (_, id) => grid.RemoveCard(id);
        _toolbox.SelectionRequested += (_, id) => grid.SelectCard(id);
        _toolbox.CardDragMoved += (type, screen) => grid.ShowDropPreviewAtScreenPoint(type, screen);
        _toolbox.CardDragEnded += (type, screen, released) =>
        {
            if (!released || !grid.IsScreenPointInside(screen))
            {
                grid.CancelDrop();
                return;
            }
            grid.ShowDropPreviewAtScreenPoint(type, screen);
            grid.CommitDrop(type);
        };
        grid.SelectionChanged += Grid_SelectionChanged;
        grid.LayoutChanged += Grid_LayoutChanged;
        _toolbox.Closed += (_, _) =>
        {
            grid.CancelDrop();
            grid.IsEditing = false;
            grid.SelectionChanged -= Grid_SelectionChanged;
            grid.LayoutChanged -= Grid_LayoutChanged;
            _toolbox = null;
        };
        if (TopLevel.GetTopLevel(this) is Window owner) _toolbox.Show(owner);
        else _toolbox.Show();
        Grid_SelectionChanged(grid, EventArgs.Empty);
    }


    private void Grid_SelectionChanged(object? sender, EventArgs e)
    {
        if (_toolbox is null) return;
        var grid = (CardGridPanel)sender!;
        var card = grid.SelectedCard;
        _toolbox.SelectCard(card is null ? null : CardGridPanel.GetCardId(card), card is null ? null : new CardSize(CardGridPanel.GetColumnSpan(card), CardGridPanel.GetRowSpan(card)));
    }

    private void Grid_LayoutChanged(object? sender, EventArgs e)
    {
        var grid = (CardGridPanel)sender!;
        Grid_SelectionChanged(grid, EventArgs.Empty);
        _layout = grid.CaptureLayout(_layout);
        new HomeLayoutStore().Save(_layout);
    }

    private void CloseToolbox()
    {
        if (_toolbox is { IsVisible: true } toolbox) toolbox.Close();
    }
    private async void HomeMode_Click(object? sender, RoutedEventArgs e)
    { if ((sender as MenuItem)?.Tag is string mode) await State.SetHomeModeAsync(mode); }
    private async void Version_DoubleTapped(object? sender, TappedEventArgs e)
    { if (State.HomeSelection is { } item) await State.LaunchVersionAsync(item); }
    private void CollapseVersions_Click(object? sender, RoutedEventArgs e)
    {
        _versionsCollapsed = !_versionsCollapsed;
        var card = this.FindControl<Border>("VersionCard")!;
        _cardAnimationDuration = UiMotion.Scale(TimeSpan.FromMilliseconds(300));
        var fromWidth = card.Bounds.Width;
        var fromHeight = card.Bounds.Height;
        if (_versionsCollapsed)
        {
            _expandedCardWidth = fromWidth;
            _expandedCardHeight = fromHeight;
            _expandedVersionCell = (CardGridPanel.GetColumn(card), CardGridPanel.GetColumnSpan(card));
        }

        this.FindControl<Grid>("VersionHeader")!.IsVisible = !_versionsCollapsed;
        this.FindControl<Grid>("VersionListArea")!.IsVisible = !_versionsCollapsed;
        this.FindControl<Grid>("CompactVersionArea")!.IsVisible = _versionsCollapsed;

        ApplyCollapsedPlacement();
        var targetWidth = _versionsCollapsed ? CollapsedCardWidth : _expandedCardWidth;
        var targetHeight = _versionsCollapsed ? CollapsedCardHeight : _expandedCardHeight;
        if (!_versionsCollapsed) (targetWidth, targetHeight) = ExpandedSize(card);
        _ = AnimateCardAsync(
            card,
            fromWidth,
            fromHeight,
            targetWidth,
            targetHeight,
            _versionsCollapsed);
    }

    /// <summary>
    /// 展开动画的目标尺寸取网格实际算出来的值：折叠时记录的旧宽高在窗口缩放后会偏，
    /// 动画终点和真实布局对不上，最后一帧就会跳一下。
    /// </summary>
    private static (double Width, double Height) ExpandedSize(Border card)
    {
        var horizontal = card.HorizontalAlignment;
        var vertical = card.VerticalAlignment;
        var width = card.Width;
        var height = card.Height;
        card.HorizontalAlignment = HorizontalAlignment.Stretch;
        card.VerticalAlignment = VerticalAlignment.Stretch;
        card.Width = double.NaN;
        card.Height = double.NaN;
        card.UpdateLayout();
        var size = (card.Bounds.Width, card.Bounds.Height);
        card.HorizontalAlignment = horizontal;
        card.VerticalAlignment = vertical;
        card.Width = width;
        card.Height = height;
        return size;
    }

    /// <summary>用关键帧动画改宽高：Transitions 对 NaN/首次赋值不可靠，这里显式 from→to。</summary>
    private async Task AnimateCardAsync(
        Border card, double fromWidth, double fromHeight, double toWidth, double toHeight, bool collapse)
    {
        try
        {
            if (fromWidth > 0 && fromHeight > 0 && _cardAnimationDuration > TimeSpan.Zero)
            {
                if (!collapse)
                {
                    // 展开从折叠卡所在的位置长出来：动画期间锚定右下角，
                    // 否则 Stretch + 固定宽高会让卡片在单元格里居中，看起来像从中间撑开。
                    card.HorizontalAlignment = HorizontalAlignment.Right;
                    card.VerticalAlignment = VerticalAlignment.Bottom;
                }
                card.Width = fromWidth;
                card.Height = fromHeight;
                // 动画期间内容按最终尺寸布局，超出卡片的会被裁掉；
                // 不裁的话内容会溢出到卡片外，每帧重排，看起来像抽搐。
                card.ClipToBounds = true;
                var animation = new Animation
                {
                    Duration = _cardAnimationDuration,
                    Easing = new CubicEaseOut(),
                    FillMode = FillMode.Forward,
                    Children =
                    {
                        new KeyFrame
                        {
                            Cue = new Cue(0),
                            Setters =
                            {
                                new Setter(WidthProperty, fromWidth),
                                new Setter(HeightProperty, fromHeight),
                            },
                        },
                        new KeyFrame
                        {
                            Cue = new Cue(1),
                            Setters =
                            {
                                new Setter(WidthProperty, toWidth),
                                new Setter(HeightProperty, toHeight),
                            },
                        },
                    },
                };
                await animation.RunAsync(card);
                card.ClipToBounds = false;
            }

            card.Width = toWidth;
            card.Height = toHeight;
            if (!collapse)
            {
                // 展开后把尺寸交还给 CardGridPanel，布局编辑器改列宽时仍能自适应。
                card.Width = double.NaN;
                card.Height = double.NaN;
                card.HorizontalAlignment = HorizontalAlignment.Stretch;
                card.VerticalAlignment = VerticalAlignment.Stretch;
            }
        }
        catch
        {
            card.Width = toWidth;
            card.Height = toHeight;
            if (!collapse)
            {
                card.Width = double.NaN;
                card.Height = double.NaN;
                card.HorizontalAlignment = HorizontalAlignment.Stretch;
                card.VerticalAlignment = VerticalAlignment.Stretch;
            }
        }
    }
    private void OnStatePropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        // 折叠条只有 88 高，放不下启动中卡片；开始启动时自动展开，结束后保持展开。
        if (e.PropertyName == nameof(LauncherViewModel.IsLaunching) && State.IsLaunching && _accountCollapsed)
            Dispatcher.UIThread.Post(() => SetAccountCollapsed(false));
    }

    private void CollapseAccount_Click(object? sender, RoutedEventArgs e) => SetAccountCollapsed(!_accountCollapsed);

    private void SetAccountCollapsed(bool collapse)
    {
        if (_accountCollapsed == collapse) return;
        _accountCollapsed = collapse;
        var card = this.FindControl<Border>("AccountCard")!;
        _cardAnimationDuration = UiMotion.Scale(TimeSpan.FromMilliseconds(300));
        var fromWidth = card.Bounds.Width;
        var fromHeight = card.Bounds.Height;
        if (_accountCollapsed)
        {
            _expandedAccountWidth = fromWidth;
            _expandedAccountHeight = fromHeight;
            _expandedAccountCell = (CardGridPanel.GetColumn(card), CardGridPanel.GetColumnSpan(card));
        }

        // 折叠后只留启动按钮：模式条宿主本身有 52 的固定高度，只隐藏里面的 ListBox 会让
        // 内容总高（52 + 60）超过折叠卡片的 88，按钮被顶出卡片外。
        this.FindControl<Border>("AccountModeBarHost")!.IsVisible = !_accountCollapsed;
        this.FindControl<Grid>("AccountArea")!.IsVisible = !_accountCollapsed;

        ApplyCollapsedPlacement();
        // 折叠尺寸与版本卡片一致。
        var targetWidth = _accountCollapsed ? CollapsedCardWidth : _expandedAccountWidth;
        var targetHeight = _accountCollapsed ? CollapsedCardHeight : _expandedAccountHeight;
        if (!_accountCollapsed) (targetWidth, targetHeight) = ExpandedSize(card);
        _ = AnimateCardAsync(
            card,
            fromWidth,
            fromHeight,
            targetWidth,
            targetHeight,
            _accountCollapsed);
    }

    /// <summary>
    /// 折叠后的贴边位置：折叠条不停在自己原来的列里，而是靠到面板最右侧。
    /// 两张都折叠时，版本条让出账户条的宽度与间距，紧贴在它左边。
    /// 展开时把槽位还原成折叠前记录的位置，布局编辑器改过列位也不会被覆盖。
    /// </summary>
    private void ApplyCollapsedPlacement()
    {
        if (this.FindControl<CardGridPanel>("HomeCards") is not { } grid) return;
        var versions = this.FindControl<Border>("VersionCard");
        var account = this.FindControl<Border>("AccountCard");
        if (versions is null || account is null) return;

        if (_accountCollapsed)
        {
            CardGridPanel.SetColumn(account, 0);
            CardGridPanel.SetColumnSpan(account, grid.Columns);
            account.HorizontalAlignment = HorizontalAlignment.Right;
            account.VerticalAlignment = VerticalAlignment.Bottom;
        }
        else
        {
            CardGridPanel.SetColumn(account, _expandedAccountCell.Column);
            CardGridPanel.SetColumnSpan(account, _expandedAccountCell.ColumnSpan);
            // 对齐先不动：展开动画要从右下角（折叠时的位置）向外长，
            // 动画结束后由 AnimateCardAsync 交还给网格（Stretch + NaN）。
            account.Margin = default;
        }

        if (_versionsCollapsed)
        {
            // 账户卡展开时它占着右侧，版本条只在自己原来的列里靠右，避免压过去。
            CardGridPanel.SetColumn(versions, _accountCollapsed ? 0 : _expandedVersionCell.Column);
            CardGridPanel.SetColumnSpan(versions, _accountCollapsed ? grid.Columns : _expandedVersionCell.ColumnSpan);
            versions.HorizontalAlignment = HorizontalAlignment.Right;
            versions.VerticalAlignment = VerticalAlignment.Bottom;
            versions.Margin = _accountCollapsed
                ? new Thickness(0, 0, CollapsedCardWidth + grid.ColumnGap, 0)
                : default;
        }
        else
        {
            CardGridPanel.SetColumn(versions, _expandedVersionCell.Column);
            CardGridPanel.SetColumnSpan(versions, _expandedVersionCell.ColumnSpan);
            // 同账户卡：动画期间保持右下角锚点，结束后再恢复 Stretch。
            versions.Margin = default;
        }

        grid.InvalidateMeasure();
    }
}
