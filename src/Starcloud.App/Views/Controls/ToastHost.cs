// 外壳提示条宿主：由 MainWindow 放在页面之上，统一承载 Toast.Show 的提示。
//
// 形态：外壳内的左上角浮层（非模态、不参与页面布局），纵向堆叠，最多同时显示 3 条，
// 超出的按加入顺序挤掉最旧的一条；停一会儿自动淡出。
//
// 动效只走 RenderTransform 与 Opacity（见 AGENTS.md 动效规范），不碰布局属性。

using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Starcloud.App.Views.Controls;

/// <summary>主窗口外壳里的提示条宿主。</summary>
public sealed class ToastHost : StackPanel
{
    private const int MaxVisible = 3;
    private const double CardHeight = 40;
    private const double HiddenOffset = -32;

    private static readonly TimeSpan EnterDuration = TimeSpan.FromMilliseconds(220);
    private static readonly TimeSpan FadeInDuration = TimeSpan.FromMilliseconds(180);
    private static readonly TimeSpan FadeOutDuration = TimeSpan.FromMilliseconds(160);
    private static readonly TimeSpan FadeOutDelay = TimeSpan.FromMilliseconds(180);

    private readonly Dictionary<Border, CancellationTokenSource> _cards = new();

    public ToastHost()
    {
        Orientation = Orientation.Vertical;
        Spacing = 8;
        IsHitTestVisible = false;
        ClipToBounds = false;
    }

    internal int ActiveCount => _cards.Count;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Toast.AttachHost(this);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Toast.DetachHost(this);
        foreach (var cts in _cards.Values) cts.Cancel();
        _cards.Clear();
        Children.Clear();
        base.OnDetachedFromVisualTree(e);
    }

    internal void Push(string message, ToastKind kind, TimeSpan duration)
    {
        while (Children.Count >= MaxVisible)
        {
            if (Children[0] is Border oldest && _cards.Remove(oldest, out var oldCts))
                oldCts.Cancel();
            Children.RemoveAt(0);
        }

        var card = BuildCard(message, kind, out var translate, out var scale);
        var cts = new CancellationTokenSource();
        _cards[card] = cts;
        Children.Add(card);
        _ = RunAsync(card, translate, scale, duration, cts);
    }

    private async Task RunAsync(Border card, TranslateTransform translate, ScaleTransform scale,
        TimeSpan duration, CancellationTokenSource cts)
    {
        try
        {
            // 等一帧让初始状态（透明、左移）先落地，再触发过渡，避免首帧直接跳到终值。
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
            cts.Token.ThrowIfCancellationRequested();

            translate.Transitions = new Transitions
            {
                new DoubleTransition
                {
                    Property = TranslateTransform.XProperty,
                    Duration = EnterDuration,
                    Easing = new CubicEaseOut(),
                },
            };
            scale.Transitions = new Transitions
            {
                new DoubleTransition
                {
                    Property = ScaleTransform.ScaleXProperty,
                    Duration = EnterDuration,
                    Easing = new CubicEaseOut(),
                },
                new DoubleTransition
                {
                    Property = ScaleTransform.ScaleYProperty,
                    Duration = EnterDuration,
                    Easing = new CubicEaseOut(),
                },
            };
            card.Transitions = new Transitions
            {
                new DoubleTransition
                {
                    Property = Visual.OpacityProperty,
                    Duration = FadeInDuration,
                    Easing = new CubicEaseOut(),
                },
            };
            translate.X = 0;
            scale.ScaleX = 1;
            scale.ScaleY = 1;
            card.Opacity = 1;

            await Task.Delay(duration, cts.Token);

            card.Transitions = new Transitions
            {
                new DoubleTransition
                {
                    Property = Visual.OpacityProperty,
                    Duration = FadeOutDuration,
                    Easing = new CubicEaseIn(),
                },
            };
            card.Opacity = 0;
            await Task.Delay(FadeOutDelay, cts.Token);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (_cards.TryGetValue(card, out var registered) && ReferenceEquals(registered, cts))
            {
                _cards.Remove(card);
                Children.Remove(card);
            }
            cts.Dispose();
        }
    }

    private static Border BuildCard(string message, ToastKind kind, out TranslateTransform translate, out ScaleTransform scale)
    {
        var bar = new Border
        {
            Width = 3,
            Height = 16,
            CornerRadius = new CornerRadius(2),
            Background = new SolidColorBrush(Color.Parse(kind == ToastKind.Error ? "#D92D20" : "#FFB900")),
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

        translate = new TranslateTransform(HiddenOffset, 0);
        scale = new ScaleTransform(0.96, 0.96);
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
            RenderTransformOrigin = new RelativePoint(0, 0.5, RelativeUnit.Relative),
        };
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
}
