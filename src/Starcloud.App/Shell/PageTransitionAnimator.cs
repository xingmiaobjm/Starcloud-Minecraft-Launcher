using System.Diagnostics;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Stellaria.Controls.Animations;

namespace Starcloud.App.Shell;

/// <summary>
/// 页面顺序过渡：旧页快照沿导航方向羽化离场，新页从相反方向羽化进入。
/// <para>导航逻辑保持同步提交（CurrentPage / PageHost.Content 立即更新），
/// 只有视觉走顺序动画，所以既满足"先消失再出现"的观感，也不破坏同步导航契约。</para>
/// <para>方向由侧栏顺序决定：目标在下方 → 旧页向上离场、新页自下方进入；
/// 目标在上方则相反。</para>
/// </summary>
internal static class PageTransitionAnimator
{
    private static readonly TimeSpan ExitDuration = TimeSpan.FromMilliseconds(130);
    private static readonly TimeSpan EnterDuration = TimeSpan.FromMilliseconds(240);

    // 顺序播放：旧页离场结束后再开始新页入场。
    // 重叠入场会让两层文字同时可见，工具栏等细字区域出现明显的重影/破碎感。
    private const double Travel = 28;

    /// <summary>
    /// 快照分辨率系数：必须为 1。RenderTargetBitmap 按逻辑尺寸 1:1 绘制，
    /// 小于 1 会把页面裁掉右下角再被 Image 拉伸（表现为内容被放大）。
    /// </summary>
    private const double SnapshotScale = 1.0;

    /// <summary>调试：STARCLOUD_PAGE_ANIM_SLOWDOWN=10 可把过渡放慢 10 倍便于观察。</summary>
    private static readonly double Slowdown =
        double.TryParse(Environment.GetEnvironmentVariable("STARCLOUD_PAGE_ANIM_SLOWDOWN"),
            System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture,
            out var factor) && factor > 0 ? factor : 1;

    private static TimeSpan Scaled(TimeSpan duration)
        => TimeSpan.FromTicks((long)(duration.Ticks * Slowdown));

    /// <summary>每个新页面实例的入场完成信号；页面可在加载后用它决定内容揭示时机。</summary>
    private static readonly ConditionalWeakTable<Control, TaskCompletionSource> Gates = new();

    /// <summary>页面本次入场的完成任务；没有登记的页面返回已完成的 Task。</summary>
    public static Task EntranceTaskFor(Control page)
        => Gates.TryGetValue(page, out var gate) ? gate.Task : Task.CompletedTask;

    /// <summary>播放一次页面切换。旧内容会被快照覆盖层替代，原控件立即交给 host 替换。</summary>
    public static void Play(Window window, ContentControl host, Control? oldContent, Control? newContent, bool forward)
    {
        // gate 必须在 Content 赋值前登记：页面会在挂载瞬间读取它。
        var gate = newContent is null ? null : RegisterGate(newContent);

        var snapshot = oldContent is null ? null : TryCapture(window, oldContent, forward);
        host.Content = newContent;

        if (newContent is null || gate is null)
        {
            snapshot?.Dispose();
            return;
        }

        if (snapshot is null)
        {
            // 无法取快照（未渲染/无覆盖层）：直接落到可见终态。
            newContent.Opacity = 1;
            gate.TrySetResult();
            return;
        }

        newContent.Opacity = 0;
        _ = RunAsync(snapshot, newContent, forward, gate);
    }

    private static TaskCompletionSource RegisterGate(Control page)
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Gates.Remove(page);
        Gates.Add(page, gate);
        return gate;
    }

    private static async Task RunAsync(OverlaySnapshot snapshot, Control newContent, bool forward, TaskCompletionSource gate)
    {
        try
        {
            // 1) 旧页按导航方向羽化离场：向下导航时向上离开，向上导航时向下离开。
            await StellariaAnim.ExitAsync(
                snapshot.Image,
                MotionPresets.PageExit.With(
                    direction: forward ? MotionDirection.FromTop : MotionDirection.FromBottom,
                    distance: Travel,
                    duration: Scaled(ExitDuration))).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[PageTransition] 旧页离场动画失败: {ex.Message}");
        }
        finally
        {
            snapshot.Dispose();
        }

        try
        {
            // 2) 新页淡入。不对整页做位移：页内 TextBox/ComboBox/Tab 在合成层位移动画里
            //    会重栅格化出错（文字破碎、底色叠加）。方向感由旧页快照的位移提供。
            await StellariaAnim.EnterAsync(
                newContent,
                MotionPresets.Fade.With(duration: Scaled(EnterDuration))).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[PageTransition] 新页入场动画失败: {ex.Message}");
        }
        finally
        {
            // 动画不可用/被中断时兜底可见。
            newContent.Opacity = 1;
            gate.TrySetResult();
        }
    }

    private static OverlaySnapshot? TryCapture(Window window, Control source, bool forward)
    {
        try
        {
            if (!window.IsVisible) return null;
            var layer = OverlayLayer.GetOverlayLayer(window);
            if (layer is null) return null;

            var size = source.Bounds.Size;
            if (size.Width < 1 || size.Height < 1) return null;

            var position = source.TranslatePoint(new Point(0, 0), layer);
            if (position is null) return null;

            // 按 1:1 逻辑尺寸捕获：Avalonia 的 Image 会按像素尺寸排版快照，
            // 用 RenderScaling 放大捕获会导致旧页瞬间被放大到 1.5 倍。
            var pixelSize = new PixelSize(
                Math.Max(1, (int)Math.Ceiling(size.Width * SnapshotScale)),
                Math.Max(1, (int)Math.Ceiling(size.Height * SnapshotScale)));
            var bitmap = new RenderTargetBitmap(pixelSize, new Vector(96, 96));
            // 透明底上做亚像素抗锯齿，混色后笔画会发彩、发碎；
            // 捕获期间临时降为灰度抗锯齿，淡出时文字保持干净。
            var previousTextMode = RenderOptions.GetTextRenderingMode(source);
            RenderOptions.SetTextRenderingMode(source, TextRenderingMode.Antialias);
            try
            {
                bitmap.Render(source);
            }
            finally
            {
                RenderOptions.SetTextRenderingMode(source, previousTextMode);
            }

            var image = new Image
            {
                Source = bitmap,
                Width = size.Width,
                Height = size.Height,
                Stretch = Stretch.Fill,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(position.Value.X, position.Value.Y, 0, 0),
                IsHitTestVisible = false,
                OpacityMask = CreateFeatherMask(forward),
            };

            layer.Children.Add(image);
            return new OverlaySnapshot(image, bitmap);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[PageTransition] 旧页快照失败，退化为瞬时切换: {ex.Message}");
            return null;
        }
    }

    /// <summary>沿运动方向的渐变遮罩：尾部羽化，避免硬边。</summary>
    private static IBrush CreateFeatherMask(bool forward) => new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
        GradientStops = forward
            ? new GradientStops
            {
                new(Colors.White, 0),
                new(Colors.White, 0.82),
                new(Color.FromArgb(0, 255, 255, 255), 1),
            }
            : new GradientStops
            {
                new(Color.FromArgb(0, 255, 255, 255), 0),
                new(Colors.White, 0.18),
                new(Colors.White, 1),
            },
    };

    private sealed class OverlaySnapshot : IDisposable
    {
        private readonly RenderTargetBitmap _bitmap;
        private bool _disposed;

        public OverlaySnapshot(Image image, RenderTargetBitmap bitmap)
        {
            Image = image;
            _bitmap = bitmap;
        }

        public Image Image { get; }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            if (Image.Parent is Panel { } layer)
            {
                layer.Children.Remove(Image);
            }

            Image.Source = null;
            _bitmap.Dispose();
        }
    }
}
