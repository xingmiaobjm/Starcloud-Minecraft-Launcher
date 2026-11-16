using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Media;
using Avalonia.Media.Transformation;
using Avalonia.Styling;
using System.Globalization;
using Avalonia.VisualTree;
using Starcloud.App.Services;
using Starcloud.App.Shell;
using Starcloud.App.ViewModels;
using Starcloud.App.Views.Dialogs;
using Starcloud.App.Views.Controls;
using Starcloud.Core.Services;
using Stellaria.Controls.Animations;
using Stellaria.Controls.Controls;

namespace Starcloud.App.Views;

public partial class HomePage : UserControl
{
    private bool _versionsCollapsed;
    private double _expandedCardWidth;
    private double _expandedCardHeight;
    private double _expandedAccountWidth;
    private double _expandedAccountHeight;
    private TimeSpan _cardAnimationDuration = TimeSpan.FromMilliseconds(300);
    private bool _accountCollapsed;
    private HomeLayoutConfig _layout = HomeLayoutConfig.Default();
    private ToolboxWindow? _toolbox;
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
            PlayCardEntrance();
            // 首次布局完成后把选中滑动块摆到当前项（不做动画）。
            Avalonia.Threading.Dispatcher.UIThread.Post(() => SyncAccountPill(animate: false),
                Avalonia.Threading.DispatcherPriority.Loaded);
            if (versionList is not null) ListReveal.FeatherIn(this, versionList);
        };
        Unloaded += (_, _) =>
        {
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
        var targetX = position.Value.X + 6;
        // 滑块在格子内左右各缩 6px、上下各缩 2px；高度下限不能高于 (项高-4)，
        // 否则下限生效会把底部吞掉、只剩顶部大间隙（上下不对称）。
        var targetY = position.Value.Y + 2;
        var targetWidth = Math.Max(32, item.Bounds.Width - 12);
        var targetHeight = Math.Max(24, item.Bounds.Height - 4);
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
        try
        {
            var duration = UiMotion.Scale(TimeSpan.FromMilliseconds(180));
            var animations = new List<Task>
            {
                // 关键：动画目标必须是 Pill 本身（Visual 有时钟）；直接动画 TranslateTransform 对象
                // 没有时钟，RunAsync 永不完成，整条滑动链会卡死——之前块停在旧位置就是这个原因。
                AnimateTransformAsync(pill, fromX, fromY, toX, toY, duration),
            };
            if (Math.Abs(fromWidth - toWidth) > 0.1)
                animations.Add(AnimateValueAsync(pill, Avalonia.Layout.Layoutable.WidthProperty, fromWidth, toWidth, duration));
            if (Math.Abs(fromHeight - toHeight) > 0.1)
                animations.Add(AnimateValueAsync(pill, Avalonia.Layout.Layoutable.HeightProperty, fromHeight, toHeight, duration));
            await Task.WhenAll(animations);
        }
        catch { }
    }

    private static Task AnimateTransformAsync(Visual target, double fromX, double fromY,
        double toX, double toY, TimeSpan duration)
    {
        var final = Translate(toX, toY);
        // 先把本地终态写好：动画（不设 FillMode）结束释放属性时直接落位，不会回弹；
        // 也不用 Forward 常驻动画——多轮动画叠加持有终值会互相打架。
        target.RenderTransform = final;
        var animation = new Animation
        {
            Duration = duration,
            Easing = new CubicEaseOut(),
        };
        animation.Children.Add(new KeyFrame
        {
            Cue = new Cue(0),
            Setters = { new Setter(Visual.RenderTransformProperty, Translate(fromX, fromY)) },
        });
        animation.Children.Add(new KeyFrame
        {
            Cue = new Cue(1),
            Setters = { new Setter(Visual.RenderTransformProperty, final) },
        });
        return animation.RunAsync(target);
    }

    private static TransformOperations Translate(double x, double y) => TransformOperations.Parse(
        "translate(" + x.ToString("0.#", CultureInfo.InvariantCulture) + "px," +
        y.ToString("0.#", CultureInfo.InvariantCulture) + "px)");

    /// <summary>显式关键帧动画（FillMode.Forward 保证落位后不回弹；RunAsync 本身不保证）。</summary>
    private static Task AnimateValueAsync(Animatable target, AvaloniaProperty property,
        double from, double to, TimeSpan duration)
    {
        if (Math.Abs(from - to) < 0.1)
        {
            target.SetValue(property, to);
            return Task.CompletedTask;
        }
        // 本地终态先写好，动画只负责过渡；结束后释放属性即落位。
        target.SetValue(property, to);
        var animation = new Animation
        {
            Duration = duration,
            Easing = new CubicEaseOut(),
        };
        animation.Children.Add(new KeyFrame { Cue = new Cue(0), Setters = { new Setter(property, from) } });
        animation.Children.Add(new KeyFrame { Cue = new Cue(1), Setters = { new Setter(property, to) } });
        return animation.RunAsync(target);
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
            card.HorizontalAlignment = HorizontalAlignment.Right;
            card.VerticalAlignment = VerticalAlignment.Bottom;
        }

        this.FindControl<Grid>("VersionHeader")!.IsVisible = !_versionsCollapsed;
        this.FindControl<Grid>("VersionListArea")!.IsVisible = !_versionsCollapsed;
        this.FindControl<Grid>("CompactVersionArea")!.IsVisible = _versionsCollapsed;

        _ = AnimateCardAsync(
            card,
            fromWidth,
            fromHeight,
            _versionsCollapsed ? 280 : _expandedCardWidth,
            _versionsCollapsed ? 88 : _expandedCardHeight,
            _versionsCollapsed);
    }

    /// <summary>用关键帧动画改宽高：Transitions 对 NaN/首次赋值不可靠，这里显式 from→to。</summary>
    private async Task AnimateCardAsync(
        Border card, double fromWidth, double fromHeight, double toWidth, double toHeight, bool collapse)
    {
        try
        {
            if (fromWidth > 0 && fromHeight > 0 && _cardAnimationDuration > TimeSpan.Zero)
            {
                card.Width = fromWidth;
                card.Height = fromHeight;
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
    private void CollapseAccount_Click(object? sender, RoutedEventArgs e)
    {
        _accountCollapsed = !_accountCollapsed;
        var card = this.FindControl<Border>("AccountCard")!;
        _cardAnimationDuration = UiMotion.Scale(TimeSpan.FromMilliseconds(300));
        var fromWidth = card.Bounds.Width;
        var fromHeight = card.Bounds.Height;
        if (_accountCollapsed)
        {
            _expandedAccountWidth = fromWidth;
            _expandedAccountHeight = fromHeight;
            // 左对齐：折叠后紧挨着左边的版本卡片。
            card.HorizontalAlignment = HorizontalAlignment.Left;
            card.VerticalAlignment = VerticalAlignment.Bottom;
        }

        this.FindControl<ListBox>("AccountModeBar")!.IsVisible = !_accountCollapsed;
        this.FindControl<Grid>("AccountArea")!.IsVisible = !_accountCollapsed;
        this.FindControl<StackPanel>("LaunchStatusArea")!.MaxHeight = _accountCollapsed ? 0 : double.PositiveInfinity;

        // 折叠尺寸与版本卡片一致：280 × 88。
        _ = AnimateCardAsync(
            card,
            fromWidth,
            fromHeight,
            _accountCollapsed ? 280 : _expandedAccountWidth,
            _accountCollapsed ? 88 : _expandedAccountHeight,
            _accountCollapsed);
    }
}
