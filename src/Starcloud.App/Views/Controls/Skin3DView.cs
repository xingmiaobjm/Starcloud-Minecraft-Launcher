using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Starcloud.Core.Rendering;

namespace Starcloud.App.Views.Controls;

/// <summary>
/// 3D 皮肤预览：用 Core 的软件光栅化逐帧渲染，开启走路动画时以 30fps 播放。
/// <para>渲染跑在专用后台线程，UI 线程只做「登记最新相机」和一次位图上传（约 300KB memcpy）。
/// 拖动时鼠标每秒能来 100+ 次事件，同步渲染哪怕只要几毫秒也会把 UI 线程堵满，
/// 鼠标就会明显跟不上；放到后台线程后，UI 线程每帧的开销降到微秒级。</para>
/// </summary>
public class Skin3DView : Control
{
    /// <summary>软件光栅化的固定出图尺寸（CPU 一帧几十毫秒，只能按这个分辨率跑）。</summary>
    private const int SoftwareWidth = 240;
    private const int SoftwareHeight = 336;
    private static readonly TimeSpan FrameInterval = TimeSpan.FromSeconds(1.0 / 30.0);

    /// <summary>一次渲染请求：UI 线程快照，后台线程消费。</summary>
    private readonly record struct RenderJob(
        SkinModel? Skin, Camera Camera, Pose? Pose, int PixelWidth, int PixelHeight);

    // 与后台线程的交接：_ready 是「已渲染好、等 UI 拷贝」的一帧；
    // 两个 target 交替使用，保证 UI 在拷贝 A 时后台线程写的是 B。
    private readonly object _gate = new();
    private readonly SkinRenderTarget[] _targets = [new(), new()];
    private readonly SemaphoreSlim _wake = new(0, 1);
    private readonly DispatcherTimer _timer;
    private BitmapFrame? _ready;
    private int _slot;
    private bool _hasPending;
    private RenderJob _pending;
    private CancellationTokenSource? _workerCts;
    private SkinGpuRenderer? _gpu;          // 非空 = 走 D3D11；null = 软件光栅化
    private bool _gpuUnavailable;           // 试过且失败 / 设备丢失：不再重试
    private Size _lastRenderSize;

    private WriteableBitmap? _bitmap;
    private SkinModel? _skin;
    private Camera _camera = new(25, 8, 72);
    private bool _walkEnabled;
    private bool _attached;
    private double _seconds;
    private bool _dragging;
    private readonly System.Diagnostics.Stopwatch _walkClock = new();
    private Point _dragStart;
    private double _dragYaw;
    private double _dragPitch;

    public Skin3DView()
    {
        ClipToBounds = true;
        Cursor = new Cursor(StandardCursorType.SizeAll);
        _timer = new DispatcherTimer { Interval = FrameInterval };
        _timer.Tick += (_, _) =>
        {
            // 窗口最小化 / 页面被遮住时不做无意义的整帧渲染（走路动画是常驻 30fps 的）。
            if (!IsEffectivelyVisible) return;
            RequestRender();   // 相位由 RequestRender 从真实时钟取，定时器只负责推动帧
        };
    }

    /// <summary>要预览的皮肤；null 时清空画面。</summary>
    public SkinModel? Skin
    {
        get => _skin;
        set
        {
            _skin = value;
            _seconds = 0;
            _walkClock.Restart();
            RequestRender();
            UpdateTimer();
        }
    }

    /// <summary>是否播放走路动画（对应设置 AccountWalkAnimation）。</summary>
    public bool WalkEnabled
    {
        get => _walkEnabled;
        set
        {
            if (_walkEnabled == value) return;
            _walkEnabled = value;
            _seconds = 0;
            _walkClock.Restart();
            UpdateTimer();
            RequestRender();
        }
    }

    /// <summary>相机：默认与账户页原静态预览一致（yaw 25° / pitch 8° / distance 72）。</summary>
    public Camera Camera
    {
        get => _camera;
        set
        {
            _camera = value;
            RequestRender();
        }
    }

    /// <summary>页面卸载时释放位图并停止动画。</summary>
    public void Release()
    {
        _timer.Stop();
        StopWorker();
        _bitmap?.Dispose();
        _bitmap = null;
        _skin = null;
        InvalidateVisual();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        StartWorker();
        RequestRender();
        UpdateTimer();
    }

    /// <summary>控件尺寸变化（含高 DPI 缩放）时按新尺寸重新出图；尺寸没变就不重画。</summary>
    protected override Size ArrangeOverride(Size finalSize)
    {
        var size = base.ArrangeOverride(finalSize);
        if (size != _lastRenderSize)
        {
            _lastRenderSize = size;
            RequestRender();
        }
        return size;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _attached = false;
        _timer.Stop();
        StopWorker();
        base.OnDetachedFromVisualTree(e);
    }

    /// <summary>按住拖动：横向绕 yaw 旋转，纵向调整 pitch。</summary>
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _dragging = true;
        _dragStart = e.GetPosition(this);
        _dragYaw = _camera.YawDeg;
        _dragPitch = _camera.PitchDeg;
        e.Pointer.Capture(this);
        // 拖动期间走路照常播（GPU 一帧 ~1ms，拖动请求和动画帧共用同一个合并队列，不会互相拖慢）
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!_dragging) return;
        var point = e.GetPosition(this);
        var yaw = _dragYaw + (point.X - _dragStart.X) * 0.6;
        var pitch = Math.Clamp(_dragPitch + (point.Y - _dragStart.Y) * 0.45, -55, 55);
        _camera = _camera with
        {
            YawDeg = ((yaw % 360) + 360) % 360,
            PitchDeg = pitch,
        };
        RequestRender();
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!_dragging) return;
        _dragging = false;
        e.Pointer.Capture(null);
        RequestRender();
        UpdateTimer();
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        if (_dragging)
        {
            _dragging = false;
            RequestRender();
            UpdateTimer();
        }
        base.OnPointerCaptureLost(e);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (_bitmap is not { } bitmap || Bounds.Width <= 0 || Bounds.Height <= 0) return;
        var pixelWidth = bitmap.PixelSize.Width;
        var pixelHeight = bitmap.PixelSize.Height;
        if (pixelWidth <= 0 || pixelHeight <= 0) return;
        var scale = Math.Min(Bounds.Width / pixelWidth, Bounds.Height / pixelHeight);
        var width = pixelWidth * scale;
        var height = pixelHeight * scale;
        context.DrawImage(bitmap, new Rect(0, 0, pixelWidth, pixelHeight),
            new Rect((Bounds.Width - width) / 2, (Bounds.Height - height) / 2, width, height));
    }

    private void UpdateTimer()
    {
        if (_attached && _walkEnabled && _skin is not null)
        {
            if (!_timer.IsEnabled) _timer.Start();
        }
        else
        {
            _timer.Stop();
        }
    }

    /// <summary>
    /// 登记一次渲染请求。后台线程忙时只有最后一次状态会被渲染（天然丢帧合并），
    /// UI 线程只写几个字段，不做任何像素工作。
    /// <para>出图尺寸在这里算（UI 线程能拿到 Bounds 与窗口缩放比）：GPU 路径按控件
    /// 物理像素 1:1 出图（一帧约 1ms，不必降分辨率）；软件路径固定 240×336。</para>
    /// </summary>
    private void RequestRender()
    {
        var scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;
        var pixelWidth = Math.Max(64, (int)Math.Round(Math.Max(Bounds.Width, 1) * scaling));
        var pixelHeight = Math.Max(64, (int)Math.Round(Math.Max(Bounds.Height, 1) * scaling));
        // 走路相位一律取真实时钟：定时器只推动帧、不推进时间，
        // 这样拖动（定时器照常跑）和帧率波动都不会让步速变快变慢。
        if (_walkEnabled) _seconds = _walkClock.Elapsed.TotalSeconds;
        lock (_gate)
        {
            _pending = new RenderJob(_skin, _camera, _walkEnabled ? WalkAnimator.At(_seconds) : null,
                pixelWidth, pixelHeight);
            _hasPending = true;
        }
        TryWake();
    }

    private void TryWake()
    {
        try
        {
            _wake.Release();
        }
        catch (SemaphoreFullException)
        {
            // 已经有一次待处理唤醒，不用再排。
        }
    }

    private void StartWorker()
    {
        if (_workerCts is not null) return;
        var cts = new CancellationTokenSource();
        _workerCts = cts;
        _ = Task.Run(() => RenderLoop(cts.Token), cts.Token);
    }

    private void StopWorker()
    {
        var cts = _workerCts;
        if (cts is null) return;
        _workerCts = null;
        cts.Cancel();
        TryWake();
        lock (_gate)
        {
            _ready = null;
            _hasPending = false;
        }
    }

    private void RenderLoop(CancellationToken token)
    {
        try
        {
            RunRenderLoop(token);
        }
        finally
        {
            // 线程退出时在后台线程放掉 D3D11 设备（Dispose 会等正在跑的那一帧收尾，不能放 UI 线程）
            _gpu?.Dispose();
            _gpu = null;
            _gpuUnavailable = false;
        }
    }

    private void RunRenderLoop(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                _wake.Wait(token);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            while (!token.IsCancellationRequested)
            {
                RenderJob job;
                int slot;
                lock (_gate)
                {
                    // 上一帧还没被 UI 拷走 / 没有新请求：先停下，等 UI 拷完再唤醒。
                    if (!_hasPending || _ready is not null) break;
                    job = _pending;
                    _hasPending = false;
                    slot = _slot;
                    _slot ^= 1;
                }

                if (job.Skin is null)
                {
                    Dispatcher.UIThread.Post(InvalidateVisual);
                    continue;
                }

                var options = new Starcloud.Core.Rendering.RenderOptions(job.Camera);
                var gpu = EnsureGpu();
                BitmapFrame frame;
                try
                {
                    frame = gpu is not null
                        ? gpu.Render(job.Skin, options, job.PixelWidth, job.PixelHeight, job.Pose)
                        : SkinRenderer.Render(job.Skin, options, SoftwareWidth, SoftwareHeight,
                            job.Pose, _targets[slot]);
                }
                catch (Exception ex) when (gpu is not null)
                {
                    // 设备丢失 / 驱动异常：放掉设备、此后固定走软件路径，并把这一帧重排给 CPU。
                    Starcloud.Core.Services.LauncherLog.Error("player3d", "GPU 渲染失败，回退软件光栅化", ex);
                    _gpuUnavailable = true;
                    _gpu = null;
                    gpu.Dispose();
                    lock (_gate)
                    {
                        _pending = job;
                        _hasPending = true;
                    }
                    continue;
                }

                lock (_gate)
                {
                    if (token.IsCancellationRequested) return;
                    _ready = frame;
                }
                Dispatcher.UIThread.Post(UploadReady);
            }
        }
    }

    /// <summary>
    /// 取 GPU 渲染器；只尝试一次（失败就一直用软件路径）。在后台线程创建：
    /// 建 D3D11 设备 + 编译着色器要几十毫秒，压在 UI 线程上会卡一下。
    /// </summary>
    private SkinGpuRenderer? EnsureGpu()
    {
        if (_gpu is not null || _gpuUnavailable) return _gpu;
        _gpuUnavailable = true;   // 先置位，避免反复重试；创建成功再清掉
        var gpu = SkinGpuRenderer.TryCreate();
        if (gpu is null) return null;
        _gpu = gpu;
        _gpuUnavailable = false;
        Starcloud.Core.Services.LauncherLog.Write("player3d",
            $"皮肤预览启用 GPU 硬件加速（{gpu.DriverName}）");
        return gpu;
    }

    private void UploadReady()
    {
        var uploaded = false;
        lock (_gate)
        {
            if (_ready is { } frame)
            {
                _ready = null;
                Upload(frame);
                uploaded = true;
            }
            if (_hasPending) TryWake();
        }
        if (uploaded) InvalidateVisual();
    }

    private void Upload(BitmapFrame frame)
    {
        if (_bitmap is null || _bitmap.PixelSize.Width != frame.Width
            || _bitmap.PixelSize.Height != frame.Height)
        {
            _bitmap?.Dispose();
            _bitmap = new WriteableBitmap(new PixelSize(frame.Width, frame.Height),
                new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        }

        using var buffer = _bitmap.Lock();
        var rowBytes = frame.Width * 4;
        if (buffer.RowBytes == rowBytes)
        {
            // 连续内存：一次拷完整帧（逐行 Marshal.Copy 有 336 次调用的开销）
            Marshal.Copy(frame.Bgra, 0, buffer.Address, frame.Bgra.Length);
        }
        else
        {
            for (var y = 0; y < frame.Height; y++)
                Marshal.Copy(frame.Bgra, y * rowBytes, buffer.Address + y * buffer.RowBytes, rowBytes);
        }
    }
}
