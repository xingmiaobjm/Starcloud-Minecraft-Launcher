using System.Diagnostics;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Starcloud.App.Services;
using global::Stellaria.Controls.Animations;

namespace Starcloud.App.Shell;

/// <summary>
/// 页面过渡，分两类：
/// <list type="bullet">
/// <item>一级页面（侧栏路由）：旧页快照按导航方向整页滑出（不淡出，避免半透明控件变灰），
/// 新页随后从相反方向淡入 + 小幅上浮，方向由侧栏顺序决定。</item>
/// <item>内容页 / 详情页：旧页羽化并向左（进入）或向右（返回）漂移消失，
/// 新页从右侧（进入）或左侧（返回）滑入并淡入，像从页面右侧展开的下一层。</item>
/// </list>
/// <para>导航逻辑保持同步提交（CurrentPage / PageHost.Content 立即更新），
/// 视觉动画只影响快照与页面透明度/位移，不破坏同步导航契约。</para>
/// </summary>
internal enum PageTransitionKind
{
    /// <summary>一级页面：按侧栏顺序纵向切换。</summary>
    Vertical,

    /// <summary>进入内容页：旧页左移羽化，新页从右侧滑入。</summary>
    ContentIn,

    /// <summary>内容页返回一级页面：旧页右移羽化，新页从左侧滑入。</summary>
    ContentOut,
}

internal static class PageTransitionAnimator
{
    private static readonly TimeSpan ExitDuration = TimeSpan.FromMilliseconds(160);
    private static readonly TimeSpan EnterDuration = TimeSpan.FromMilliseconds(240);
    private static readonly TimeSpan ContentExitDuration = TimeSpan.FromMilliseconds(130);
    private static readonly TimeSpan ContentEnterDuration = TimeSpan.FromMilliseconds(320);

    /// <summary>新页入场时的上浮距离。</summary>
    private const double EnterTravel = 28;

    /// <summary>内容页横向入场的位移距离。</summary>
    private const double ContentEnterTravel = 96;

    /// <summary>内容页横向入场曲线：比默认 FastOutSlowIn 平缓，滑动过程看得见。</summary>
    private static readonly Avalonia.Animation.Easings.Easing ContentEnterEasing =
        EasingMath.CubicBezier(0.22, 0.61, 0.36, 1);

    /// <summary>一级页面离场：二次方加速（先慢后快）。</summary>
    private static readonly Avalonia.Animation.Easings.Easing VerticalExitEasing =
        EasingMath.Power(2, easeIn: true, easeOut: false);

    /// <summary>一级页面入场：三次方减速（先快后慢，落位稳定）。</summary>
    private static readonly Avalonia.Animation.Easings.Easing VerticalEnterEasing =
        EasingMath.Power(3, easeIn: false, easeOut: true);

    /// <summary>内容页离场时旧页的横向漂移距离。</summary>
    private const double ContentExitTravel = 24;

    /// <summary>每个新页面实例的入场完成信号；页面可在加载后用它决定内容揭示时机。</summary>
    private static readonly ConditionalWeakTable<Control, TaskCompletionSource> Gates = new();

    /// <summary>调试：STARCLOUD_PAGE_ANIM_SLOWDOWN=10 可把过渡放慢 10 倍便于观察。</summary>
    private static readonly double Slowdown =
        double.TryParse(Environment.GetEnvironmentVariable("STARCLOUD_PAGE_ANIM_SLOWDOWN"),
            System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture,
            out var factor) && factor > 0 ? factor : 1;

    private static TimeSpan Scaled(TimeSpan duration)
        => TimeSpan.FromTicks((long)(duration.Ticks * UiMotion.Speed * Slowdown));

    /// <summary>页面本次入场的完成任务；没有登记的页面返回已完成的 Task。</summary>
    public static Task EntranceTaskFor(Control page)
        => Gates.TryGetValue(page, out var gate) ? gate.Task : Task.CompletedTask;

    /// <summary>
    /// 在导航禁用 PageHost 之前预先捕获旧页快照。异步导航（如版本详情加载）
    /// 会让禁用样式先渲染出来，提交时再取快照就会拍到灰掉的控件底。
    /// 未交给 <see cref="Play"/> 的返回值必须释放。
    /// </summary>
    public static IDisposable? CaptureSnapshot(Window window, ContentControl host, Control? content)
        => content is null ? null : TryCapture(window, host, content);

    /// <summary>播放一次页面切换。旧内容会被快照覆盖层替代，原控件立即交给 host 替换。</summary>
    public static void Play(
        Window window,
        ContentControl host,
        Control? oldContent,
        Control? newContent,
        bool forward,
        PageTransitionKind kind = PageTransitionKind.Vertical,
        IDisposable? preparedSnapshot = null)
    {
        // gate 必须在 Content 赋值前登记：页面会在挂载瞬间读取它。
        var gate = newContent is null ? null : RegisterGate(newContent);

        var snapshot = preparedSnapshot as OverlaySnapshot
                       ?? (oldContent is null ? null : TryCapture(window, host, oldContent));
        if (!ReferenceEquals(snapshot, preparedSnapshot)) preparedSnapshot?.Dispose();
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
        _ = RunAsync(snapshot, newContent, forward, kind, gate);
    }

    private static TaskCompletionSource RegisterGate(Control page)
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Gates.Remove(page);
        Gates.Add(page, gate);
        return gate;
    }

    private static async Task RunAsync(
        OverlaySnapshot snapshot,
        Control newContent,
        bool forward,
        PageTransitionKind kind,
        TaskCompletionSource gate)
    {
        var exitSpec = kind switch
        {
            PageTransitionKind.ContentIn => MotionPresets.PageExit.With(
                direction: MotionDirection.FromLeft,
                distance: ContentExitTravel,
                duration: Scaled(ContentExitDuration),
                fromOpacity: 0),
            PageTransitionKind.ContentOut => MotionPresets.PageExit.With(
                direction: MotionDirection.FromRight,
                distance: ContentExitTravel,
                duration: Scaled(ContentExitDuration),
                fromOpacity: 0),
            _ => MotionPresets.PageExit.With(
                direction: forward ? MotionDirection.FromTop : MotionDirection.FromBottom,
                distance: snapshot.Travel,
                duration: Scaled(ExitDuration),
                easing: VerticalExitEasing,
                fromOpacity: 1),
        };

        var enterSpec = kind switch
        {
            PageTransitionKind.ContentIn => MotionPresets.PageEnter.With(
                direction: MotionDirection.FromRight,
                distance: ContentEnterTravel,
                duration: Scaled(ContentEnterDuration),
                easing: ContentEnterEasing),
            PageTransitionKind.ContentOut => MotionPresets.PageEnter.With(
                direction: MotionDirection.FromLeft,
                distance: ContentEnterTravel,
                duration: Scaled(ContentEnterDuration),
                easing: ContentEnterEasing),
            _ => MotionPresets.PageEnter.With(
                direction: forward ? MotionDirection.FromBottom : MotionDirection.FromTop,
                distance: EnterTravel,
                duration: Scaled(EnterDuration),
                easing: VerticalEnterEasing),
        };

        try
        {
            if (kind is PageTransitionKind.ContentIn or PageTransitionKind.ContentOut)
            {
                // 内容页（如版本详情）：旧页淡出与新页滑入并行重叠。
                // 串行等待旧页退完再进新页会在中间露出空档（整页空白）；同时跑时
                // 快照盖在上面淡出、新详情从右滑入，视觉上是连续的一体转场。
                await Task.WhenAll(RunExitAsync(), RunEnterAsync()).ConfigureAwait(true);
            }
            else
            {
                // 一级页面：维持先退后进（整页滑出，不淡出）。
                await RunExitAsync().ConfigureAwait(true);
                await RunEnterAsync().ConfigureAwait(true);
            }
        }
        finally
        {
            // 动画不可用/被中断时兜底可见。
            newContent.Opacity = 1;
            gate.TrySetResult();
        }

        async Task RunExitAsync()
        {
            try
            {
                // 1) 旧页离场：一级页面整页滑出（保持不透明）；内容页淡出并横向漂移。
                await StellariaAnim.ExitAsync(snapshot.Image, exitSpec).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"[PageTransition] 旧页离场动画失败: {ex.Message}");
            }
            finally
            {
                snapshot.Dispose();
            }
        }

        async Task RunEnterAsync()
        {
            try
            {
                // 2) 新页入场（实时渲染，不受快照限制）。
                await StellariaAnim.EnterAsync(newContent, enterSpec).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"[PageTransition] 新页入场动画失败: {ex.Message}");
            }
        }
    }

    private static OverlaySnapshot? TryCapture(Window window, ContentControl host, Control source)
    {
        try
        {
            if (!window.IsVisible) return null;
            var layer = OverlayLayer.GetOverlayLayer(window);
            if (layer is null) return null;

            // 渲染宿主而不是页面本身：页面根控件没有背景，只渲染页面时
            // RenderTargetBitmap 会把透明像素压暗（半透明控件底变灰）。
            // 宿主垫上窗口底色后一起渲染，快照才和实时画面一致。
            var size = host.Bounds.Size;
            if (size.Width < 1 || size.Height < 1) size = source.Bounds.Size;
            if (size.Width < 1 || size.Height < 1) return null;

            var position = host.TranslatePoint(new Point(0, 0), layer);
            if (position is null) return null;

            // RenderTargetBitmap 按逻辑单位绘制：位图尺寸必须与逻辑尺寸 1:1，
            // 否则内容只占位图一角，再被 Image 拉伸后表现为快照放大/错位。
            var pixelSize = new PixelSize(
                Math.Max(1, (int)Math.Ceiling(size.Width)),
                Math.Max(1, (int)Math.Ceiling(size.Height)));
            var bitmap = new RenderTargetBitmap(pixelSize, new Vector(96, 96));

            // 页面本身通常没有背景，而 RenderTargetBitmap 会把透明像素压暗：
            // 半透明控件底在快照里会变成灰色。捕获期间给 PageHost 垫上窗口底色，
            // 结束后原样恢复。
            var wasEnabled = host.IsEnabled;
            var previousBackground = host.Background;
            host.IsEnabled = true;
            host.Background = window.Background;
            // 透明底上做亚像素抗锯齿，混色后笔画会发彩、发碎；捕获期间降为灰度抗锯齿。
            var previousTextMode = TextOptions.GetTextRenderingMode(host);
            TextOptions.SetTextRenderingMode(host, TextRenderingMode.Antialias);
            try
            {
                bitmap.Render(host);
            }
            finally
            {
                TextOptions.SetTextRenderingMode(host, previousTextMode);
                host.Background = previousBackground;
                host.IsEnabled = wasEnabled;
            }

            var image = new Image
            {
                Source = bitmap,
                Width = size.Width,
                Height = size.Height,
                Stretch = Stretch.Fill,
                IsHitTestVisible = false,
            };

            // 固定裁剪容器：只显示页面区域，滑动时不会压到标题栏/侧栏。
            var clipHost = new Border
            {
                Width = size.Width,
                Height = size.Height,
                ClipToBounds = true,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(position.Value.X, position.Value.Y, 0, 0),
                IsHitTestVisible = false,
                Child = image,
            };

            layer.Children.Add(clipHost);
            return new OverlaySnapshot(clipHost, image, bitmap, size.Height + 32);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[PageTransition] 旧页快照失败，退化为瞬时切换: {ex.Message}");
            return null;
        }
    }

    private sealed class OverlaySnapshot : IDisposable
    {
        private readonly RenderTargetBitmap _bitmap;
        private bool _disposed;

        public OverlaySnapshot(Border host, Image image, RenderTargetBitmap bitmap, double travel)
        {
            Host = host;
            Image = image;
            _bitmap = bitmap;
            Travel = travel;
        }

        public Border Host { get; }
        public Image Image { get; }
        public double Travel { get; }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            if (Host.Parent is Panel { } layer)
            {
                layer.Children.Remove(Host);
            }

            Image.Source = null;
            _bitmap.Dispose();
        }
    }
}
