// 顶部滑入提示条（Toast）：替代各页面自带的横幅式「状态提示」。
//
// 为什么放在 UI 库而不是某个页面：提示条是跨页面的通用反馈，页面只该关心「说什么」，
// 不该各自维护一条会挤占布局的横幅。
//
// 形态：独立的非模态窗口（见 ToastWindow），不是页面内的浮层。这样提示浮在主窗口之上，
// 不参与任何布局，也不会因为页面滚动/切换而错位；ShowActivated=false + 点击穿透保证
// 它不打断用户正在做的事。
//
// 材质跟随主题（AppSurfaceBrush / AppBorderBrush / AppTextBrush）：它浮在卡片上，
// 必须和卡片是同一套观感，而不是一块突兀的深色方块。
//
// 用法：Toast.Show(this, "已登录 Starcloud ID：alice", ToastKind.Success);

using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Starcloud.App.Ui.Controls;

/// <summary>提示条类型：只影响左侧色条，文案由调用方决定。</summary>
public enum ToastKind
{
    Info,
    Success,
    Warning,
    Error,
}

/// <summary>
/// 从主窗口顶部左侧滑入的非模态提示。同一窗口内纵向堆叠，最多同时显示 3 条，
/// 超出的按加入顺序挤掉最旧的一条。
/// </summary>
public static class Toast
{
    private const int MaxVisible = 3;

    /// <summary>内容区起点：紧贴自绘标题栏（约 40px）的下沿。</summary>
    private const double TopInset = 44;

    /// <summary>提示条与内容区左边缘的留白。</summary>
    private const double SideInset = 16;

    /// <summary>卡片四周留给投影的透明边，窗口内容比卡片大这一圈。</summary>
    private const double ShadowPad = 18;

    private const double CardHeight = 40;
    private const double Gap = 8;

    /// <summary>
    /// 纵向重排的弹簧参数：阻尼比约 0.74，略欠阻尼，收尾带一点回弹。
    /// 单靠直接改窗口坐标会「瞬间跳位」，所以用弹簧逼近目标位置，形成弹性缓动。
    /// </summary>
    private const double SpringStiffness = 220;
    private const double SpringDamping = 22;
    private const double SpringStep = 0.016;

    private static readonly List<Entry> Active = [];
    private static DispatcherTimer? _reflowTimer;

    private sealed class Entry
    {
        public required ToastWindow Window { get; init; }
        public required Border Card { get; init; }
        public required Window Owner { get; init; }
        /// <summary>提示条左边缘在主窗口内容坐标系里的位置（逻辑像素）。</summary>
        public double Left { get; init; }
        /// <summary>窗口当前纵向位置（主窗口坐标系，逻辑像素）。</summary>
        public double Top;
        /// <summary>按堆叠顺序算出的目标纵向位置。</summary>
        public double Target;
        /// <summary>弹簧速度，仅重排缓动期间非零。</summary>
        public double Velocity;
    }

    /// <summary>在 <paramref name="anchor"/> 所属窗口的顶部弹出一条提示。</summary>
    /// <param name="anchor">页面里任意已在可视树中的控件，用来定位所属窗口与内容区左边缘。</param>
    /// <param name="duration">停留时长；省略时 3.2 秒。</param>
    public static void Show(
        Visual anchor, string? message, ToastKind kind = ToastKind.Success, TimeSpan? duration = null)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        // 调用方可能在后台线程（例如下载完成回调）：统一回到 UI 线程再建窗口。
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => Show(anchor, message, kind, duration));
            return;
        }

        if (TopLevel.GetTopLevel(anchor) is not Window owner || !owner.IsVisible) return;
        if (anchor.TranslatePoint(new Point(0, 0), owner) is not { } origin) return;

        var card = Build(message, kind);
        var window = new ToastWindow
        {
            // 卡片自带投影，窗口四周留一圈透明边，否则阴影会被窗口边界裁掉。
            Content = new Border
            {
                Padding = new Thickness(ShadowPad),
                Background = Brushes.Transparent,
                Child = card,
            },
        };
        var entry = new Entry
        {
            Window = window,
            Card = card,
            Owner = owner,
            Left = origin.X + SideInset,
        };

        Active.Add(entry);
        while (Active.Count > MaxVisible) Remove(Active[0]);
        owner.PositionChanged -= OnOwnerMoved;
        owner.PositionChanged += OnOwnerMoved;

        UpdateTargets();
        // 新条目直接就位：横向滑入由卡片自身动画完成，纵向不参与重排缓动。
        entry.Top = entry.Target;
        Place(entry, owner);
        window.Show(owner);
        // SizeToContent 定稿后窗口位置会被重置一次，再对一次，避免首帧抖动。
        entry.Top = entry.Target;
        Place(entry, owner);
        Reflow();
        _ = RunAsync(entry, duration ?? TimeSpan.FromSeconds(3.2));
    }

    /// <summary>主窗口移动后提示窗口跟随（独立窗口不会自动跟随 owner）；跟随时直接贴齐，不做缓动。</summary>
    private static void OnOwnerMoved(object? sender, PixelPointEventArgs e)
    {
        if (Active.Count == 0) return;
        var owner = Active[0].Owner;
        foreach (var entry in Active)
        {
            entry.Top = entry.Target;
            entry.Velocity = 0;
            Place(entry, owner);
        }
    }

    /// <summary>按堆叠顺序刷新每条提示的目标纵向位置。</summary>
    private static void UpdateTargets()
    {
        for (var i = 0; i < Active.Count; i++)
            Active[i].Target = TopInset + i * (CardHeight + Gap) - ShadowPad;
    }

    /// <summary>把提示窗口摆到它当前的纵向位置。</summary>
    private static void Place(Entry entry, Window owner)
    {
        var scale = owner.RenderScaling;
        entry.Window.Position = new PixelPoint(
            owner.Position.X + (int)Math.Round((entry.Left - ShadowPad) * scale),
            owner.Position.Y + (int)Math.Round(entry.Top * scale));
    }

    /// <summary>所有提示向各自目标位置弹过去；已经就位就不启动时钟。</summary>
    private static void Reflow()
    {
        if (Active.Count == 0) return;
        foreach (var entry in Active)
        {
            if (Math.Abs(entry.Target - entry.Top) > 0.5)
            {
                StartReflowTimer();
                return;
            }
        }
    }

    private static void StartReflowTimer()
    {
        if (_reflowTimer is null)
        {
            _reflowTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(SpringStep * 1000) };
            _reflowTimer.Tick += (_, _) => StepReflow();
        }
        if (!_reflowTimer.IsEnabled) _reflowTimer.Start();
    }

    /// <summary>一帧弹簧积分：前面的提示消失后，后面的会滑上来而不是闪现。</summary>
    private static void StepReflow()
    {
        if (Active.Count == 0) { _reflowTimer?.Stop(); return; }
        var owner = Active[0].Owner;
        var settled = true;
        foreach (var entry in Active)
        {
            var delta = entry.Target - entry.Top;
            if (Math.Abs(delta) < 0.15 && Math.Abs(entry.Velocity) < 6)
            {
                entry.Top = entry.Target;
                entry.Velocity = 0;
            }
            else
            {
                settled = false;
                entry.Velocity += (delta * SpringStiffness - entry.Velocity * SpringDamping) * SpringStep;
                entry.Top += entry.Velocity * SpringStep;
            }
            Place(entry, owner);
        }
        if (settled) _reflowTimer?.Stop();
    }

    private static void Remove(Entry entry)
    {
        if (!Active.Remove(entry)) return;
        entry.Window.Close();
        if (Active.Count == 0)
        {
            entry.Owner.PositionChanged -= OnOwnerMoved;
            _reflowTimer?.Stop();
            return;
        }
        UpdateTargets();
        Reflow();
    }

    private static Border Build(string message, ToastKind kind)
    {
        var bar = new Border
        {
            Width = 3,
            Height = 16,
            CornerRadius = new CornerRadius(2),
            Background = new SolidColorBrush(Color.Parse(AccentOf(kind))),
            Margin = new Thickness(0, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var text = new TextBlock
        {
            Text = message,
            Foreground = ThemeBrush("AppTextBrush", "#1B1B1B"),
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 460,
        };
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        row.Children.Add(bar);
        row.Children.Add(text);
        Grid.SetColumn(text, 1);

        var translate = new TranslateTransform(-32, 0);
        var scale = new ScaleTransform(0.96, 0.96);
        var transform = new TransformGroup();
        transform.Children.Add(scale);
        transform.Children.Add(translate);

        return new Border
        {
            MinWidth = 180,
            MaxWidth = 520,
            Height = CardHeight,
            Padding = new Thickness(12, 0, 16, 0),
            CornerRadius = new CornerRadius(10),
            // 与卡片同材质：半透明表面 + 细描边，浅色/深色主题各自成立。
            Background = ThemeBrush("AppSurfaceBrush", "#F7FFFFFF"),
            BorderBrush = ThemeBrush("AppBorderBrush", "#14000000"),
            BorderThickness = new Thickness(1),
            BoxShadow = new BoxShadows(new BoxShadow
            {
                Blur = 18,
                OffsetY = 4,
                Color = Color.FromArgb(40, 0, 0, 0),
            }),
            Child = row,
            HorizontalAlignment = HorizontalAlignment.Left, // 左对齐：宽度随文案收缩
            Opacity = 0,
            RenderTransform = transform,
            // 从左侧中线开始放大，回弹时不会纵向偏移。
            RenderTransformOrigin = new RelativePoint(0, 0.5, RelativeUnit.Relative),
        };
    }

    private static async Task RunAsync(Entry entry, TimeSpan duration)
    {
        // 进场：从左往右滑入，BackEaseOut 让位移与缩放都带一次 overshoot（回弹）。
        if (entry.Card.RenderTransform is TransformGroup group)
        {
            var ease = new BackEaseOut();
            foreach (var child in group.Children)
            {
                switch (child)
                {
                    case TranslateTransform translate:
                        translate.Transitions = new Transitions
                        {
                            new DoubleTransition
                            {
                                Property = TranslateTransform.XProperty,
                                Duration = TimeSpan.FromMilliseconds(460),
                                Easing = ease,
                            },
                        };
                        break;
                    case ScaleTransform scale:
                        scale.Transitions = new Transitions
                        {
                            new DoubleTransition
                            {
                                Property = ScaleTransform.ScaleXProperty,
                                Duration = TimeSpan.FromMilliseconds(460),
                                Easing = ease,
                            },
                            new DoubleTransition
                            {
                                Property = ScaleTransform.ScaleYProperty,
                                Duration = TimeSpan.FromMilliseconds(460),
                                Easing = ease,
                            },
                        };
                        break;
                }
            }
        }
        entry.Card.Transitions = new Transitions
        {
            new DoubleTransition
            {
                Property = Visual.OpacityProperty,
                Duration = TimeSpan.FromMilliseconds(180),
            },
        };

        // 窗口刚 Show 时动画时钟还没启动，直接改值会跳变；等一帧再滑入。
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
        if (entry.Card.RenderTransform is TransformGroup target)
        {
            foreach (var child in target.Children)
            {
                if (child is TranslateTransform translate) translate.X = 0;
                else if (child is ScaleTransform scale) { scale.ScaleX = 1; scale.ScaleY = 1; }
            }
        }
        entry.Card.Opacity = 1;

        await Task.Delay(duration);
        entry.Card.Opacity = 0;
        await Task.Delay(240);
        Remove(entry);
    }

    /// <summary>取当前主题下的画刷；宿主没有这套资源时回落到中性色。</summary>
    private static IBrush ThemeBrush(string key, string fallback)
    {
        if (Application.Current is { } app &&
            app.Resources.TryGetResource(key, app.ActualThemeVariant, out var value) &&
            value is IBrush brush)
        {
            return brush;
        }
        return new SolidColorBrush(Color.Parse(fallback));
    }

    private static string AccentOf(ToastKind kind) => kind switch
    {
        ToastKind.Success => "#FFB900",
        ToastKind.Warning => "#FFB020",
        ToastKind.Error => "#D92D20",
        _ => "#4E8CF0",
    };
}
