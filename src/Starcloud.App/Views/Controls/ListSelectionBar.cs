using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Starcloud.App.Views.Controls;

/// <summary>
/// 列表选中标注条。与列表同层（同一 Grid，位于列表之上），按选中行的位置用
/// RenderTransform 做跨行滑动。
///
/// 不用 StellariaList 自带的 SelectionBarOverlay：它挂在 Window 的 OverlayLayer 上，
/// 不参与任何容器裁剪，列表滚到底时会画到卡片圆角外。
/// 不用行内条：行内条随行裁剪，换行时只能「消失 + 出现」，做不出连贯滑动。
///
/// 整条寿命内只有这一个 Border 在动，且只写 RenderTransform（_offset 的 X/Y），
/// 不碰 Width/Height/Margin 等布局属性，滑动期间不触发行重排。
/// </summary>
public class ListSelectionBar : Border
{
    /// <summary>条相对行左边缘的偏移（与行内条位置一致：行内容左内边距 10 - 7）。</summary>
    private const double BarOffsetX = 3;

    private static readonly TimeSpan SlideDuration = TimeSpan.FromMilliseconds(220);
    private static readonly TimeSpan FrameInterval = TimeSpan.FromMilliseconds(16);

    public static readonly StyledProperty<ListBox?> TargetProperty =
        AvaloniaProperty.Register<ListSelectionBar, ListBox?>(nameof(Target));

    /// <summary>要跟随的列表，由 XAML 绑定（<c>Target="{Binding #列表名}"</c>）。</summary>
    public ListBox? Target
    {
        get => GetValue(TargetProperty);
        set => SetValue(TargetProperty, value);
    }

    private readonly TranslateTransform _offset = new();
    private ListBox? _hooked;
    private DispatcherTimer? _timer;
    private double _fromX, _fromY, _toX, _toY;
    private long _startedAt;

    public ListSelectionBar()
    {
        IsHitTestVisible = false;
        IsVisible = false;
        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left;
        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top;
        RenderTransform = _offset;
        RenderTransformOrigin = new RelativePoint(0, 0, RelativeUnit.Absolute);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != TargetProperty) return;
        if (_hooked is not null) Unhook(_hooked);
        _hooked = Target;
        if (_hooked is not null) Hook(_hooked);
        Sync(animate: false);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        // 虚拟化容器的生成晚于本控件挂载：下一轮布局再落一次位。
        Dispatcher.UIThread.Post(() => Sync(animate: false), DispatcherPriority.Loaded);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Hide();
        base.OnDetachedFromVisualTree(e);
    }

    private void Hook(ListBox list)
    {
        list.SelectionChanged += OnSelectionChanged;
        list.SizeChanged += OnListSizeChanged;
        list.PropertyChanged += OnListPropertyChanged;
        // ScrollChanged 是冒泡路由事件：内部 ScrollViewer 滚动时在这里收到，条跟着行走。
        list.AddHandler(ScrollViewer.ScrollChangedEvent, OnScrollChanged);
    }

    private void Unhook(ListBox list)
    {
        list.SelectionChanged -= OnSelectionChanged;
        list.SizeChanged -= OnListSizeChanged;
        list.PropertyChanged -= OnListPropertyChanged;
        list.RemoveHandler(ScrollViewer.ScrollChangedEvent, OnScrollChanged);
    }

    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        Sync(animate: true);
        // 新容器可能在本轮选中通知之后才生成（虚拟化重建），下一轮布局再确认一次。
        Dispatcher.UIThread.Post(() => Sync(animate: true), DispatcherPriority.Loaded);
    }

    private void OnScrollChanged(object? sender, ScrollChangedEventArgs e) => Sync(animate: false);

    private void OnListSizeChanged(object? sender, SizeChangedEventArgs e) => Sync(animate: false);

    private void OnListPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        // 换数据源（筛选、刷新）时旧选中项可能已不存在，重新落位。
        if (e.Property == ItemsControl.ItemsSourceProperty) Sync(animate: false);
    }

    private void Sync(bool animate)
    {
        if (Target is not { } list || Parent is not Visual parent || parent.Bounds.Height <= 0)
        {
            Hide();
            return;
        }

        var item = FindSelectedContainer(list);
        if (item is null)
        {
            Hide();
            return;
        }

        var origin = item.TranslatePoint(new Point(0, 0), parent);
        if (origin is null)
        {
            Hide();
            return;
        }

        var itemHeight = item.Bounds.Height;
        var barHeight = double.IsNaN(Height) ? 32 : Height;

        // 选中行整个滚出视口（虚拟化只保留可见行）：藏掉，避免条贴在边缘像错位的装饰。
        if (origin.Value.Y + itemHeight <= 0) { Hide(); return; }
        if (origin.Value.Y >= parent.Bounds.Height) { Hide(); return; }

        // 条宽 3px、行高 60（列表项 MinHeight），垂直居中。
        // 1px 的居中误差来自行内容 Border 与列表项模板边距之差，肉眼不可见。
        var x = origin.Value.X + BarOffsetX;
        var y = origin.Value.Y + (itemHeight - barHeight) / 2;

        var wasHidden = !IsVisible;
        IsVisible = true;

        // 首帧、从隐藏恢复（滚动回来 / 换列表）或跨大半屏的跳变：直接落位，不滑。
        if (!animate || wasHidden || Math.Abs(y - _offset.Y) > parent.Bounds.Height * 0.75)
        {
            Place(x, y);
            return;
        }

        if (Math.Abs(x - _offset.X) < 0.5 && Math.Abs(y - _offset.Y) < 0.5) return;
        StartSlide(x, y);
    }

    private static ListBoxItem? FindSelectedContainer(ListBox list)
    {
        if (list.SelectedIndex >= 0 && list.ContainerFromIndex(list.SelectedIndex) is ListBoxItem byIndex)
            return byIndex;
        foreach (var visual in list.GetVisualDescendants())
            if (visual is ListBoxItem { IsSelected: true } selected)
                return selected;
        return null;
    }

    private void Hide()
    {
        StopTimer();
        IsVisible = false;
    }

    private void Place(double x, double y)
    {
        StopTimer();
        _offset.X = x;
        _offset.Y = y;
    }

    private void StartSlide(double toX, double toY)
    {
        // 起点取当前视觉位置：上一段滑动还没跑完又来了新目标时，从中间接着滑，不跳。
        _fromX = _offset.X;
        _fromY = _offset.Y;
        _toX = toX;
        _toY = toY;
        _startedAt = Stopwatch.GetTimestamp();

        if (_timer is null)
        {
            _timer = new DispatcherTimer { Interval = FrameInterval };
            _timer.Tick += OnFrame;
        }
        _timer.Start();
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        var elapsed = (Stopwatch.GetTimestamp() - _startedAt) * 1000.0 / Stopwatch.Frequency;
        var t = Math.Clamp(elapsed / SlideDuration.TotalMilliseconds, 0.0, 1.0);
        var eased = 1 - Math.Pow(1 - t, 3); // CubicEaseOut
        _offset.X = _fromX + (_toX - _fromX) * eased;
        _offset.Y = _fromY + (_toY - _fromY) * eased;
        if (t < 1) return;
        _offset.X = _toX;
        _offset.Y = _toY;
        StopTimer();
    }

    private void StopTimer()
    {
        if (_timer is null) return;
        _timer.Stop();
    }
}
