using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Threading;
using SkiaSharp;
using Starcloud.SeedMap;

namespace Starcloud.App.Views.Controls;

/// <summary>
/// 桌面种子地图画布：Avalonia 控件 + Skia 直绘。
/// <para>群系瓦片由 <see cref="SeedMapTileEngine"/> 在后台线程生成；拖动只复用已缓存位图，
/// 松手后才提交新的中心点并重新请求瓦片。结构、出生点、史莱姆区块都画在同一块 SKCanvas 上。</para>
/// </summary>
public sealed class SeedMapCanvas : Control, IDisposable
{
    private readonly SeedMapTileEngine _engine;
    private readonly Action<string>? _log;
    private readonly object _sync = new();
    private readonly DispatcherTimer _hudTimer;

    private readonly Dictionary<SeedMapTileKey, SKBitmap> _tiles = [];
    private readonly Dictionary<(int OriginX, int OriginZ), SKBitmap> _viewPreview = [];
    // 绘制顺序：粗层级在下，细层级在上；同一层级先预览后正式。
    private static readonly int[] LevelsDescending = [256, 64, 16, 4, 1];
    private readonly Dictionary<uint, SKPaint> _markerPaints = [];
    private readonly SKPaint _tilePaint = new() { FilterQuality = SKFilterQuality.None };
    private readonly SKPaint _markerBorderPaint = new()
    {
        Style = SKPaintStyle.Stroke,
        StrokeWidth = 1,
        Color = new SKColor(0, 0, 0, 160),
        IsAntialias = true,
    };

    private SeedMapStructureMarker[] _markers = [];
    private (int X, int Z)? _spawn;

    private bool _active;
    private bool _firstFramePending;
    private long _viewStarted;
    private long _firstFrameMicros;
    private long _lastFrameMicros;
    private long _dragPeakMicros;

    private double _dragX;
    private double _dragY;
    private double _pressX;
    private double _pressY;
    private bool _pressed;
    private bool _dragMoved;

    private int _hoverX;
    private int _hoverZ;
    private int? _hoverBiome;
    private long _lastProbeTick;

    private int _overlayEpoch;
    private int _spawnEpoch;
    private int _probeEpoch;
    private int _viewEpoch;
    private int _expectedViewBands;
    private int _viewBandsArrived;
    private Border? _inputHost;

    public SeedMapCanvas(Action<string>? log = null)
    {
        _log = log;
        Focusable = true;
        ClipToBounds = true;
        // 自己不做命中测试，由 CreateHost 的 Border 背景接收指针事件，避免事件重复进入。
        IsHitTestVisible = false;
        _engine = new SeedMapTileEngine(log: log);
        _engine.TileReady += OnTileReady;
        _engine.ViewPreviewReady += OnViewPreviewReady;
        _engine.Faulted += message => Dispatcher.UIThread.Post(() => StatusChanged?.Invoke("绘制失败：" + message));

        _hudTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _hudTimer.Tick += (_, _) => RaiseHud();
        _hudTimer.Start();
    }

    public event Action<string>? StatusChanged;
    public event Action<string>? HudChanged;
    public event Action<int>? ZoomChanged;

    public long Seed { get; private set; }
    public int Mc { get; private set; } = SeedMapVersionTable.Default.CubiomesId!.Value;
    public int Dim { get; private set; }
    public int Bpp { get; private set; } = 4;
    public double CenterX { get; private set; }
    public double CenterZ { get; private set; }
    public SeedMapCapabilities Capabilities { get; private set; } = SeedMapCapabilities.None;
    public bool ShowStructures { get; private set; } = true;
    public bool ShowSlime { get; private set; }

    public int WorkerCount => _engine.WorkerCount;

    /// <summary>
    /// 用带背景的 Border 包住画布：Border 参与命中测试，画布本身只负责绘制。
    /// 这样鼠标拖动 / 滚轮在所有主题下都能稳定落到地图上。
    /// </summary>
    public Control CreateHost()
    {
        var host = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#0B1220")),
            ClipToBounds = true,
            Child = this,
        };
        _inputHost = host;
        host.PointerPressed += (_, e) => OnPointerPressed(e);
        host.PointerMoved += (_, e) => OnPointerMoved(e);
        host.PointerReleased += (_, e) => OnPointerReleased(e);
        host.PointerWheelChanged += (_, e) => OnPointerWheelChanged(e);
        return host;
    }

    /// <summary>页面每次应用种子 / 版本 / 维度时调用；内部按差异清理缓存。</summary>
    public void SetModel(long seed, int mc, int dim, SeedMapCapabilities capabilities)
    {
        var seedChanged = seed != Seed || mc != Mc;
        var dimChanged = dim != Dim;
        var modelChanged = seedChanged || dimChanged;

        Seed = seed;
        Mc = mc;
        Dim = dim;
        Capabilities = capabilities;

        if (modelChanged)
        {
            lock (_sync)
            {
                DisposeTiles(_tiles);
                DisposeBitmaps(_viewPreview);
                _markers = [];
                _spawn = null;
            }
        }

        RefreshSpawn();
        RequestView();
        InvalidateVisual();
    }

    public void SetStructures(bool enabled)
    {
        ShowStructures = enabled;
        RefreshOverlays();
        InvalidateVisual();
    }

    public void SetSlime(bool enabled)
    {
        ShowSlime = enabled;
        InvalidateVisual();
    }

    public void ZoomIn() => ZoomTo(SeedMapTileEngine.ZoomIndex(Bpp) - 1, Center());

    public void ZoomOut() => ZoomTo(SeedMapTileEngine.ZoomIndex(Bpp) + 1, Center());

    public void CenterOn(double x, double z)
    {
        CenterX = x;
        CenterZ = z;
        RequestView();
        InvalidateVisual();
    }

    private Point Center() => new(Bounds.Width / 2, Bounds.Height / 2);

    private void ZoomTo(int index, Point anchor)
    {
        var levels = SeedMapTileEngine.ZoomLevels;
        index = Math.Clamp(index, 0, levels.Length - 1);
        var next = levels[index];
        if (next == Bpp) return;

        var (worldX, worldZ) = ScreenToWorld(anchor);
        Bpp = next;
        ZoomChanged?.Invoke(next);
        var width = Bounds.Width;
        var height = Bounds.Height;
        CenterX = worldX - (anchor.X - width / 2) * next;
        CenterZ = worldZ - (anchor.Y - height / 2) * next;

        // 不清缓存：旧层级瓦片保留，按新缩放重绘，避免缩放瞬间出现空白。
        RequestView();
        InvalidateVisual();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _active = true;
        _hudTimer.Start();
        RequestView();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _active = false;
        _hudTimer.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        if (_active) RequestView();
    }

    public override void Render(DrawingContext context)
    {
        if (Bounds.Width <= 0 || Bounds.Height <= 0) return;
        context.Custom(new SeedMapDrawOperation(this, new Rect(0, 0, Bounds.Width, Bounds.Height)));
    }

    private SeedMapView BuildView() => new(
        Seed,
        Mc,
        Dim,
        Bpp,
        CenterX,
        CenterZ,
        Math.Max(1, (int)Bounds.Width),
        Math.Max(1, (int)Bounds.Height),
        1);

    private void RequestView()
    {
        if (!_active || Bounds.Width < 2 || Bounds.Height < 2) return;

        bool cacheEmpty;
        lock (_sync) cacheEmpty = _tiles.Count == 0;
        if (cacheEmpty)
        {
            _firstFramePending = true;
            _firstFrameMicros = 0;
            _viewStarted = Stopwatch.GetTimestamp();
        }

        var view = BuildView();
        _viewEpoch = _engine.SetView(view);
        _expectedViewBands = SeedMapTileEngine.ViewPreviewBandCount(view, _engine.WorkerCount);
        _viewBandsArrived = 0;
        PruneTiles();
        RefreshOverlays();
        RaiseHud();
    }

    private void PruneTiles()
    {
        var (x0, z0, x1, z1) = SeedMapOverlays.ViewBlockRect(BuildView());
        var margin = (long)SeedMapTileEngine.TilePixels * Bpp * 2;

        lock (_sync)
        {
            List<SeedMapTileKey>? remove = null;
            foreach (var key in _tiles.Keys)
            {
                long wx = (long)key.TileX * key.TileBlocks;
                long wz = (long)key.TileZ * key.TileBlocks;
                var span = key.TileBlocks;
                if (wx + span >= x0 - margin && wx <= x1 + margin &&
                    wz + span >= z0 - margin && wz <= z1 + margin)
                    continue;
                (remove ??= []).Add(key);
            }

            if (remove is not null)
            {
                foreach (var key in remove)
                {
                    _tiles[key].Dispose();
                    _tiles.Remove(key);
                }
            }

            List<(int OriginX, int OriginZ)>? removePreview = null;
            foreach (var (key, bitmap) in _viewPreview)
            {
                long wx = key.OriginX;
                long wz = key.OriginZ;
                long w = (long)bitmap.Width * SeedMapTileEngine.ViewPreviewScale;
                long h = (long)bitmap.Height * SeedMapTileEngine.ViewPreviewScale;
                if (wx + w >= x0 - margin && wx <= x1 + margin &&
                    wz + h >= z0 - margin && wz <= z1 + margin)
                    continue;
                (removePreview ??= []).Add(key);
            }

            if (removePreview is null) return;
            foreach (var key in removePreview)
            {
                _viewPreview[key].Dispose();
                _viewPreview.Remove(key);
            }
        }
    }

    private void OnTileReady(SeedMapTileEventArgs e)
    {
        Dispatcher.UIThread.Post(() => ApplyTile(e), DispatcherPriority.Render);
    }

    private void ApplyTile(SeedMapTileEventArgs e)
    {
        if (!_active ||
            e.View.Seed != Seed || e.View.Mc != Mc || e.View.Dim != Dim)
        {
            _engine.ReleaseBuffer(e.Pixels);
            return;
        }

        if (e.Key.Kind == SeedMapTileKind.Preview)
        {
            var fullKey = e.Key with { Kind = SeedMapTileKind.Full };
            lock (_sync)
            {
                if (_tiles.ContainsKey(fullKey))
                {
                    _engine.ReleaseBuffer(e.Pixels);
                    return;
                }
            }
        }

        var bitmap = new SKBitmap(new SKImageInfo(
            e.Width, e.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
        Marshal.Copy(e.Pixels, 0, bitmap.GetPixels(), e.Width * e.Height);
        _engine.ReleaseBuffer(e.Pixels);

        lock (_sync)
        {
            if (_tiles.TryGetValue(e.Key, out var old)) old.Dispose();
            _tiles[e.Key] = bitmap;

            if (e.Key.Kind == SeedMapTileKind.Full)
            {
                var previewKey = e.Key with { Kind = SeedMapTileKind.Preview };
                if (_tiles.Remove(previewKey, out var preview)) preview.Dispose();
            }
        }

        // 有整屏粗预览时，等粗预览铺满再记“首图”；否则以第一张瓦片为准。
        if (_expectedViewBands == 0) MarkFirstFrame();
        InvalidateVisual();
    }

    private void OnViewPreviewReady(SeedMapViewPreviewEventArgs e)
    {
        Dispatcher.UIThread.Post(() => ApplyViewPreview(e), DispatcherPriority.Render);
    }

    private void ApplyViewPreview(SeedMapViewPreviewEventArgs e)
    {
        if (!_active ||
            e.View.Seed != Seed || e.View.Mc != Mc || e.View.Dim != Dim)
        {
            _engine.ReleaseBuffer(e.Pixels);
            return;
        }

        var bitmap = new SKBitmap(new SKImageInfo(
            e.Width, e.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
        Marshal.Copy(e.Pixels, 0, bitmap.GetPixels(), e.Width * e.Height);
        _engine.ReleaseBuffer(e.Pixels);

        lock (_sync)
        {
            var key = (e.OriginX, e.OriginZ);
            if (_viewPreview.TryGetValue(key, out var old)) old.Dispose();
            _viewPreview[key] = bitmap;
        }

        if (e.Epoch == _viewEpoch && _expectedViewBands > 0)
        {
            _viewBandsArrived++;
            if (_viewBandsArrived >= _expectedViewBands) MarkFirstFrame();
        }

        InvalidateVisual();
    }

    private void MarkFirstFrame()
    {
        if (!_firstFramePending) return;
        _firstFrameMicros = (long)((Stopwatch.GetTimestamp() - _viewStarted) * 1_000_000.0 /
                                   Stopwatch.Frequency);
        _firstFramePending = false;
        RaiseHud();
    }

    private (double X, double Z) ScreenToWorld(Point point)
    {
        var x = CenterX + (point.X - Bounds.Width / 2) * Bpp;
        var z = CenterZ + (point.Y - Bounds.Height / 2) * Bpp;
        return (x, z);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _pressed = true;
        _dragMoved = false;
        _pressX = e.GetPosition(this).X;
        _pressY = e.GetPosition(this).Y;
        _dragX = 0;
        _dragY = 0;
        e.Pointer.Capture(_inputHost is null ? this : (Control)_inputHost);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var point = e.GetPosition(this);

        if (_pressed)
        {
            _dragX = point.X - _pressX;
            _dragY = point.Y - _pressY;
            if (!_dragMoved && Math.Abs(_dragX) + Math.Abs(_dragY) > 3)
            {
                _dragMoved = true;
                _dragPeakMicros = 0;
            }
            if (_dragMoved) InvalidateVisual();
            return;
        }

        UpdateHover(point);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!_pressed) return;
        _pressed = false;
        e.Pointer.Capture(null);

        if (_dragMoved)
        {
            CenterX -= _dragX * Bpp;
            CenterZ -= _dragY * Bpp;
            _dragX = 0;
            _dragY = 0;
            RequestView();
            InvalidateVisual();
        }
        else
        {
            HandleClick(e.GetPosition(this));
        }
        e.Handled = true;
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var delta = e.Delta.Y;
        if (Math.Abs(delta) < 0.01) return;
        var index = SeedMapTileEngine.ZoomIndex(Bpp);
        ZoomTo(delta > 0 ? index - 1 : index + 1, e.GetPosition(this));
        e.Handled = true;
    }

    private void HandleClick(Point point)
    {
        var (worldX, worldZ) = ScreenToWorld(point);
        var width = Bounds.Width;
        var height = Bounds.Height;

        SeedMapStructureMarker? best = null;
        var bestDistance = 12 * 12.0;
        foreach (var marker in _markers)
        {
            var sx = width / 2 + (marker.X - CenterX) / Bpp;
            var sy = height / 2 + (marker.Z - CenterZ) / Bpp;
            var dx = sx - point.X;
            var dy = sy - point.Y;
            var distance = dx * dx + dy * dy;
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = marker;
            }
        }

        if (best is not null)
        {
            StatusChanged?.Invoke($"{best.Name} · {best.X}, {best.Z}");
            return;
        }

        if (_spawn is { } spawn)
        {
            var sx = width / 2 + (spawn.X - CenterX) / Bpp;
            var sy = height / 2 + (spawn.Z - CenterZ) / Bpp;
            if (Distance(sx, sy, point.X, point.Y) <= 12)
            {
                StatusChanged?.Invoke($"出生点 · {spawn.X}, {spawn.Z}");
                return;
            }
        }

        StatusChanged?.Invoke($"{Math.Floor(worldX)}, {Math.Floor(worldZ)}");
    }

    private static double Distance(double x1, double y1, double x2, double y2)
    {
        var dx = x1 - x2;
        var dy = y1 - y2;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    private void UpdateHover(Point point)
    {
        var (worldX, worldZ) = ScreenToWorld(point);
        _hoverX = (int)Math.Floor(worldX);
        _hoverZ = (int)Math.Floor(worldZ);
        ProbeBiome(_hoverX, _hoverZ);
        RaiseHud();
    }

    /// <summary>群系探针限流到 ~8 次/秒，避免指针移动时反复压原生调用。</summary>
    private void ProbeBiome(int x, int z)
    {
        var now = Environment.TickCount64;
        if (now - _lastProbeTick < 120) return;
        _lastProbeTick = now;

        var epoch = ++_probeEpoch;
        var seed = Seed;
        var mc = Mc;
        var dim = Dim;
        _ = Task.Run(() =>
        {
            try { return (int?)SeedMapNative.BiomeAt(mc, seed, dim, x, z); }
            catch { return null; }
        }).ContinueWith(task =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (epoch != _probeEpoch) return;
                _hoverBiome = task.Result;
                RaiseHud();
            });
        }, TaskScheduler.Default);
    }

    private void RefreshOverlays()
    {
        var epoch = ++_overlayEpoch;
        var view = BuildView();
        var enabled = ShowStructures && Capabilities.Has(SeedMapCapabilities.Structures);

        if (!enabled || SeedMapStructureCatalog.MaskFor(Bpp) == 0)
        {
            lock (_sync) _markers = [];
            InvalidateVisual();
            return;
        }

        _ = Task.Run(() => SeedMapOverlays.QueryStructures(view, true))
            .ContinueWith(task =>
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (epoch != _overlayEpoch || !_active) return;
                    if (task.IsFaulted)
                    {
                        StatusChanged?.Invoke("结构查询失败");
                        return;
                    }

                    lock (_sync) _markers = task.Result;
                    InvalidateVisual();
                    RaiseHud();
                });
            }, TaskScheduler.Default);
    }

    private void RefreshSpawn()
    {
        var epoch = ++_spawnEpoch;
        if (Dim != 0 || !Capabilities.Has(SeedMapCapabilities.Dimensions))
        {
            lock (_sync) _spawn = null;
            return;
        }

        var seed = Seed;
        var mc = Mc;
        _ = Task.Run(() => SeedMapOverlays.QuerySpawn(seed, mc))
            .ContinueWith(task =>
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (epoch != _spawnEpoch || !_active || task.IsFaulted) return;
                    lock (_sync) _spawn = task.Result;
                    InvalidateVisual();
                });
            }, TaskScheduler.Default);
    }

    private void RaiseHud()
    {
        var biome = _hoverBiome is { } id ? SeedMapBiomeNames.NameOf(id) : "—";
        var first = _firstFrameMicros > 0 ? (_firstFrameMicros / 1000.0).ToString("F1") : "--";
        var frame = Interlocked.Read(ref _lastFrameMicros) / 1000.0;
        var peak = Interlocked.Read(ref _dragPeakMicros) / 1000.0;
        var peakText = peak > 0 ? peak.ToString("F1") : "--";

        HudChanged?.Invoke(
            $"光标 {_hoverX}, {_hoverZ} · 群系 {biome} · {Bpp} 方块/像素 · " +
            $"首图 {first} ms · 绘制 {frame:F1} ms（拖动峰值 {peakText}）· " +
            $"待生成 {_engine.PendingCount} · 结构 {_markers.Length} · 线程 {_engine.WorkerCount}");
    }

    /// <summary>Skia 直绘入口；渲染线程调用，所有缓存读写都在 <see cref="_sync"/> 下。</summary>
    private void Draw(SKCanvas canvas)
    {
        var started = Stopwatch.GetTimestamp();
        var width = (float)Bounds.Width;
        var height = (float)Bounds.Height;
        canvas.Clear(new SKColor(0x0B, 0x12, 0x20));
        if (width <= 0 || height <= 0) return;

        var effectiveCenterX = CenterX - _dragX * Bpp;
        var effectiveCenterZ = CenterZ - _dragY * Bpp;

        lock (_sync)
        {
            // 整屏粗预览垫底，然后从粗到细叠加瓦片；旧层级瓦片在这里作为回退画面。
            foreach (var ((originX, originZ), bitmap) in _viewPreview)
            {
                var sx = width / 2 + (float)((originX - effectiveCenterX) / Bpp);
                var sy = height / 2 + (float)((originZ - effectiveCenterZ) / Bpp);
                var dw = (float)((double)bitmap.Width * SeedMapTileEngine.ViewPreviewScale / Bpp);
                var dh = (float)((double)bitmap.Height * SeedMapTileEngine.ViewPreviewScale / Bpp);
                if (sx > width || sy > height || sx + dw < 0 || sy + dh < 0) continue;
                canvas.DrawBitmap(bitmap, new SKRect(sx, sy, sx + dw, sy + dh), _tilePaint);
            }

            foreach (var level in LevelsDescending)
            {
                foreach (var (key, bitmap) in _tiles)
                {
                    if (key.Kind == SeedMapTileKind.Preview && key.Bpp == level)
                        DrawTile(canvas, key, bitmap, effectiveCenterX, effectiveCenterZ, width, height);
                }

                foreach (var (key, bitmap) in _tiles)
                {
                    if (key.Kind == SeedMapTileKind.Full && key.Bpp == level)
                        DrawTile(canvas, key, bitmap, effectiveCenterX, effectiveCenterZ, width, height);
                }
            }

            DrawSlime(canvas, effectiveCenterX, effectiveCenterZ, width, height);

            if (_spawn is { } spawn)
            {
                var sx = width / 2 + (float)((spawn.X - effectiveCenterX) / Bpp);
                var sy = height / 2 + (float)((spawn.Z - effectiveCenterZ) / Bpp);
                if (sx > -12 && sy > -12 && sx < width + 12 && sy < height + 12)
                {
                    using var fill = new SKPaint { Color = SKColors.White, IsAntialias = true };
                    using var ring = new SKPaint
                    {
                        Color = new SKColor(0, 0, 0, 190),
                        Style = SKPaintStyle.Stroke,
                        StrokeWidth = 2,
                        IsAntialias = true,
                    };
                    canvas.DrawCircle(sx, sy, 6, fill);
                    canvas.DrawCircle(sx, sy, 6, ring);
                    canvas.DrawCircle(sx, sy, 2.5f, ring);
                }
            }

            foreach (var marker in _markers)
            {
                var sx = width / 2 + (float)((marker.X - effectiveCenterX) / Bpp);
                var sy = height / 2 + (float)((marker.Z - effectiveCenterZ) / Bpp);
                if (sx < -8 || sy < -8 || sx > width + 8 || sy > height + 8) continue;

                var paint = MarkerPaint(marker.ColorArgb);
                canvas.Save();
                canvas.Translate(sx, sy);
                canvas.RotateDegrees(45);
                var rect = new SKRect(-4.5f, -4.5f, 4.5f, 4.5f);
                canvas.DrawRect(rect, paint);
                canvas.DrawRect(rect, _markerBorderPaint);
                canvas.Restore();
            }
        }

        var micros = (long)((Stopwatch.GetTimestamp() - started) * 1_000_000.0 / Stopwatch.Frequency);
        Interlocked.Exchange(ref _lastFrameMicros, micros);
        if (_dragMoved && micros > Interlocked.Read(ref _dragPeakMicros))
            Interlocked.Exchange(ref _dragPeakMicros, micros);
    }

    private void DrawTile(SKCanvas canvas, SeedMapTileKey key, SKBitmap bitmap,
        double centerX, double centerZ, float width, float height)
    {
        var worldX = (double)key.TileX * key.TileBlocks;
        var worldZ = (double)key.TileZ * key.TileBlocks;
        var sx = width / 2 + (float)((worldX - centerX) / Bpp);
        var sy = height / 2 + (float)((worldZ - centerZ) / Bpp);
        var size = (float)((double)key.TileBlocks / Bpp);

        if (sx > width || sy > height || sx + size < 0 || sy + size < 0) return;
        canvas.DrawBitmap(bitmap, new SKRect(sx, sy, sx + size, sy + size), _tilePaint);
    }

    private void DrawSlime(SKCanvas canvas, double centerX, double centerZ, float width, float height)
    {
        if (!ShowSlime || Dim != 0 || Bpp > 4 ||
            !Capabilities.Has(SeedMapCapabilities.SlimeChunks))
            return;

        var worldX0 = centerX - width / 2.0 * Bpp;
        var worldZ0 = centerZ - height / 2.0 * Bpp;
        var worldX1 = centerX + width / 2.0 * Bpp;
        var worldZ1 = centerZ + height / 2.0 * Bpp;

        var chunkX0 = (int)Math.Floor(worldX0 / 16);
        var chunkX1 = (int)Math.Ceiling(worldX1 / 16);
        var chunkZ0 = (int)Math.Floor(worldZ0 / 16);
        var chunkZ1 = (int)Math.Ceiling(worldZ1 / 16);

        if ((long)(chunkX1 - chunkX0 + 1) * (chunkZ1 - chunkZ0 + 1) > 40_000) return;

        var seed32 = SeedMapSlime.Seed32(Seed);
        var cell = 16f / Bpp;
        using var paint = new SKPaint { Color = new SKColor(74, 222, 128, 76) };

        for (var chunkX = chunkX0; chunkX <= chunkX1; chunkX++)
        {
            for (var chunkZ = chunkZ0; chunkZ <= chunkZ1; chunkZ++)
            {
                if (!SeedMapSlime.IsSlimeChunk(chunkX, chunkZ, seed32)) continue;
                var sx = width / 2 + (float)((chunkX * 16 - centerX) / Bpp);
                var sy = height / 2 + (float)((chunkZ * 16 - centerZ) / Bpp);
                canvas.DrawRect(sx, sy, cell, cell, paint);
            }
        }
    }

    private SKPaint MarkerPaint(uint argb)
    {
        if (_markerPaints.TryGetValue(argb, out var paint)) return paint;
        paint = new SKPaint
        {
            Color = new SKColor(
                (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb, (byte)(argb >> 24)),
            IsAntialias = true,
        };
        _markerPaints[argb] = paint;
        return paint;
    }

    private static void DisposeTiles(Dictionary<SeedMapTileKey, SKBitmap> tiles) =>
        DisposeBitmaps(tiles);

    private static void DisposeBitmaps<TKey>(Dictionary<TKey, SKBitmap> bitmaps) where TKey : notnull
    {
        foreach (var bitmap in bitmaps.Values) bitmap.Dispose();
        bitmaps.Clear();
    }

    private bool _disposed;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _hudTimer.Stop();
        _engine.TileReady -= OnTileReady;
        _engine.ViewPreviewReady -= OnViewPreviewReady;
        _engine.Dispose();

        lock (_sync)
        {
            DisposeTiles(_tiles);
            DisposeBitmaps(_viewPreview);
            _markers = [];
            _spawn = null;
            foreach (var paint in _markerPaints.Values) paint.Dispose();
            _markerPaints.Clear();
        }

        _tilePaint.Dispose();
        _markerBorderPaint.Dispose();
    }

    private sealed class SeedMapDrawOperation : ICustomDrawOperation
    {
        private readonly SeedMapCanvas _owner;
        private readonly Rect _bounds;

        public SeedMapDrawOperation(SeedMapCanvas owner, Rect bounds)
        {
            _owner = owner;
            _bounds = bounds;
        }

        public Rect Bounds => _bounds;

        public void Dispose()
        {
        }

        public bool Equals(ICustomDrawOperation? other) => ReferenceEquals(this, other);

        public bool HitTest(Point p) => _bounds.Contains(p);

        public void Render(ImmediateDrawingContext context)
        {
            if (context.TryGetFeature(typeof(ISkiaSharpApiLeaseFeature)) is not ISkiaSharpApiLeaseFeature feature)
                return;
            using var lease = feature.Lease();
            _owner.Draw(lease.SkCanvas);
        }
    }
}
