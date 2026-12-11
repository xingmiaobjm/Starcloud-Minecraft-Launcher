using System.Buffers;
using System.Diagnostics;

namespace Starcloud.SeedMap;

/// <summary>一次视图请求：种子 / 版本 / 维度 / 缩放 / 中心与视口像素尺寸。</summary>
public readonly record struct SeedMapView(
    long Seed,
    int Mc,
    int Dim,
    int Bpp,
    double CenterX,
    double CenterZ,
    int ViewportWidth,
    int ViewportHeight,
    int PaddingTiles = 1);

public enum SeedMapTileKind
{
    /// <summary>当前缩放的 64px 预览，覆盖与正式瓦片相同的方块范围。</summary>
    Preview,

    /// <summary>256px 正式瓦片。</summary>
    Full,
}

/// <summary>瓦片键。同一张瓦片在屏幕上始终占 256px（预览会被放大绘制）。</summary>
public readonly record struct SeedMapTileKey(int Bpp, int TileX, int TileZ, SeedMapTileKind Kind)
{
    public static int PixelsOf(SeedMapTileKind kind) =>
        kind == SeedMapTileKind.Full ? SeedMapTileEngine.TilePixels : SeedMapTileEngine.PreviewPixels;

    /// <summary>采样缩放：Preview 为 bpp*4，Full 为 bpp。</summary>
    public int SampleScale => Kind == SeedMapTileKind.Full ? Bpp : SeedMapTileEngine.PreviewBpp(Bpp);

    /// <summary>这张瓦片覆盖的方块宽度。</summary>
    public int TileBlocks => PixelsOf(Kind) * SampleScale;
}

public sealed class SeedMapTileEventArgs : EventArgs
{
    public SeedMapTileEventArgs(
        SeedMapTileKey key, SeedMapView view, int width, int height, int[] pixels, long elapsedMs)
    {
        Key = key;
        View = view;
        Width = width;
        Height = height;
        Pixels = pixels;
        ElapsedMs = elapsedMs;
    }

    public SeedMapTileKey Key { get; }
    public SeedMapView View { get; }
    public int Width { get; }
    public int Height { get; }

    /// <summary>BGRA8888（小端内存序为 B,G,R,A）像素；接收方用完必须调用 <see cref="SeedMapTileEngine.ReleaseBuffer"/>。</summary>
    public int[] Pixels { get; }

    public long ElapsedMs { get; }
}

/// <summary>
/// 整屏首图用的粗预览条带：固定 256 方块/像素，视口对齐，按行切给多个工作线程。
/// </summary>
public sealed class SeedMapViewPreviewEventArgs : EventArgs
{
    public SeedMapViewPreviewEventArgs(
        SeedMapView view, int epoch, int originX, int originZ, int width, int height, int[] pixels, long elapsedMs)
    {
        View = view;
        Epoch = epoch;
        OriginX = originX;
        OriginZ = originZ;
        Width = width;
        Height = height;
        Pixels = pixels;
        ElapsedMs = elapsedMs;
    }

    public SeedMapView View { get; }
    public int Epoch { get; }
    public int OriginX { get; }
    public int OriginZ { get; }
    public int Width { get; }
    public int Height { get; }
    public int[] Pixels { get; }
    public long ElapsedMs { get; }
}

/// <summary>
/// 固定工作线程池 + 优先级队列的瓦片引擎。
/// <para>每个线程只调用本线程栈上的 Cubiomes 生成函数（P/Invoke 内部每次都会新建 Generator），
/// 线程之间不共享 Generator；像素缓冲走 <see cref="ArrayPool{T}.Shared"/>，
/// 取消用 epoch 逐条带检查，可以在一张瓦片生成到一半时退出。</para>
/// </summary>
public sealed class SeedMapTileEngine : IDisposable
{
    public const int TilePixels = 256;
    public const int PreviewPixels = 64;
    public const int ViewPreviewScale = 256;

    public static readonly int[] ZoomLevels = [1, 4, 16, 64, 256];

    // 每张瓦片按行分带生成：epoch 在带与带之间检查，取消延迟约等于一条带的时间。
    private const int FullStripRows = 32;
    private const int PreviewStripRows = 16;

    // 粗预览只在放大到 16 格/像素以内时生成；再往外靠多层级缓存回退。
    private const int ViewPreviewMaxBpp = 16;
    private const long ViewPreviewMaxSamples = 250_000;

    private static readonly Lazy<byte[]> Palette = new(() =>
    {
        var rgb = new byte[256 * 3];
        SeedMapNative.BiomeColors(rgb);
        return rgb;
    }, LazyThreadSafetyMode.ExecutionAndPublication);

    private readonly object _gate = new();
    private readonly PriorityQueue<Job, double> _queue = new();
    private readonly Thread[] _threads;
    private readonly CancellationTokenSource _cts = new();
    private readonly Action<string>? _log;
    private long _lastFrameMicros;

    private int _epoch;
    private int _pending;
    private int _faultReported;
    private bool _disposed;

    private readonly record struct Job(
        SeedMapView View,
        int Epoch,
        bool IsTile,
        SeedMapTileKey Key,
        int OriginX,
        int OriginZ,
        int Width,
        int Height);

    private readonly record struct ViewPreviewLayout(
        int OriginX, int OriginZ, int Width, int Height, int BandRows, int BandCount);

    public SeedMapTileEngine(int? workerCount = null, Action<string>? log = null)
    {
        WorkerCount = Math.Max(1, workerCount ?? Environment.ProcessorCount);
        _log = log;
        _threads = new Thread[WorkerCount];
        for (var i = 0; i < _threads.Length; i++)
        {
            var thread = new Thread(WorkerLoop)
            {
                IsBackground = true,
                Name = "seedmap-tile-" + i,
            };
            _threads[i] = thread;
            thread.Start();
        }
    }

    public int WorkerCount { get; }

    public int PendingCount => Math.Max(0, Volatile.Read(ref _pending));

    /// <summary>最近一次成功生成的瓦片耗时（毫秒）。</summary>
    public double LastTileMs => Interlocked.Read(ref _lastFrameMicros) / 1000.0;

    public event Action<SeedMapTileEventArgs>? TileReady;
    public event Action<SeedMapViewPreviewEventArgs>? ViewPreviewReady;
    public event Action<string>? Faulted;

    public static int ZoomIndex(int bpp)
    {
        var index = Array.IndexOf(ZoomLevels, bpp);
        return index >= 0 ? index : 1;
    }

    public static int PreviewBpp(int bpp) => Math.Min(256, bpp * 4);

    /// <summary>当前视图会生成多少条整屏粗预览（0 表示该缩放不生成）。</summary>
    public static int ViewPreviewBandCount(SeedMapView view, int workerCount) =>
        ComputeViewPreview(view, workerCount).BandCount;

    private static ViewPreviewLayout ComputeViewPreview(SeedMapView view, int workerCount)
    {
        if (view.Bpp <= 0 || view.Bpp > ViewPreviewMaxBpp) return default;

        var halfWidth = view.ViewportWidth * 0.5 * view.Bpp;
        var halfHeight = view.ViewportHeight * 0.5 * view.Bpp;
        var left = view.CenterX - halfWidth;
        var top = view.CenterZ - halfHeight;
        var right = view.CenterX + halfWidth;
        var bottom = view.CenterZ + halfHeight;
        var originX = (int)Math.Floor(left / ViewPreviewScale) * ViewPreviewScale;
        var originZ = (int)Math.Floor(top / ViewPreviewScale) * ViewPreviewScale;
        var width = Math.Max(1, (int)Math.Ceiling((right - originX) / ViewPreviewScale));
        var height = Math.Max(1, (int)Math.Ceiling((bottom - originZ) / ViewPreviewScale));

        if ((long)width * height > ViewPreviewMaxSamples) return default;

        var bands = Math.Min(Math.Max(1, workerCount), height);
        var bandRows = (height + bands - 1) / bands;
        var bandCount = (height + bandRows - 1) / bandRows;
        return new ViewPreviewLayout(originX, originZ, width, height, bandRows, bandCount);
    }

    /// <summary>提交新视图：递增 epoch、清空旧任务、按优先级入队（整屏粗预览 → 64px 预览 → 正式瓦片）。</summary>
    public int SetView(SeedMapView view)
    {
        var epoch = Interlocked.Increment(ref _epoch);
        lock (_gate)
        {
            _queue.Clear();
            _pending = 0;
            if (_disposed) return epoch;

            var bpp = Math.Max(1, view.Bpp);
            var halfWidth = view.ViewportWidth * 0.5 * bpp;
            var halfHeight = view.ViewportHeight * 0.5 * bpp;

            // 1) 整屏粗预览：256 方块/像素，视口对齐，按行切条并行生成。
            //    1280x800 在 4 格/像素下只有约 20x14 个采样点，能在首帧预算内铺满整屏。
            var previewLayout = ComputeViewPreview(view, WorkerCount);
            if (previewLayout.BandCount > 0)
            {
                for (var band = 0; band < previewLayout.BandCount; band++)
                {
                    var startRow = band * previewLayout.BandRows;
                    var rows = Math.Min(previewLayout.BandRows, previewLayout.Height - startRow);
                    if (rows <= 0) continue;

                    _queue.Enqueue(
                        new Job(view, epoch, false, default,
                            previewLayout.OriginX,
                            previewLayout.OriginZ + startRow * ViewPreviewScale,
                            previewLayout.Width, rows),
                        -3_000_000.0 + band);
                    _pending++;
                }
            }

            // 2) 当前层级的 64px 预览 + 256px 正式瓦片，按到视口中心距离排序。
            var tileSpan = (double)TilePixels * bpp;
            var tilePadding = Math.Max(0, view.PaddingTiles) * tileSpan;
            var minTx = (int)Math.Floor((view.CenterX - halfWidth - tilePadding) / tileSpan);
            var maxTx = (int)Math.Floor((view.CenterX + halfWidth + tilePadding) / tileSpan);
            var minTz = (int)Math.Floor((view.CenterZ - halfHeight - tilePadding) / tileSpan);
            var maxTz = (int)Math.Floor((view.CenterZ + halfHeight + tilePadding) / tileSpan);
            var centerTileX = view.CenterX / tileSpan;
            var centerTileZ = view.CenterZ / tileSpan;
            var wantsPreview = PreviewBpp(bpp) != bpp;

            for (var tx = minTx; tx <= maxTx; tx++)
            {
                for (var tz = minTz; tz <= maxTz; tz++)
                {
                    var distance = (tx + 0.5 - centerTileX) * (tx + 0.5 - centerTileX) +
                                   (tz + 0.5 - centerTileZ) * (tz + 0.5 - centerTileZ);

                    if (wantsPreview)
                    {
                        EnqueueTile(new SeedMapTileKey(bpp, tx, tz, SeedMapTileKind.Preview),
                            view, epoch, distance - 1_000_000.0);
                    }

                    EnqueueTile(new SeedMapTileKey(bpp, tx, tz, SeedMapTileKind.Full),
                        view, epoch, distance);
                }
            }

            Monitor.PulseAll(_gate);
        }

        return epoch;
    }

    private void EnqueueTile(SeedMapTileKey key, SeedMapView view, int epoch, double priority)
    {
        _queue.Enqueue(new Job(view, epoch, true, key, 0, 0, 0, 0), priority);
        _pending++;
    }

    /// <summary>把接收方用完的像素数组还回池子。</summary>
    public void ReleaseBuffer(int[] buffer) => ArrayPool<int>.Shared.Return(buffer);

    private void WorkerLoop()
    {
        while (!_cts.IsCancellationRequested)
        {
            Job job;
            lock (_gate)
            {
                while (_queue.Count == 0 && !_cts.IsCancellationRequested)
                    Monitor.Wait(_gate);

                if (_cts.IsCancellationRequested) return;
                if (!_queue.TryDequeue(out job, out _)) continue;
                if (_pending > 0) _pending--;
            }

            if (job.Epoch != Volatile.Read(ref _epoch)) continue;

            try
            {
                if (job.IsTile) GenerateTile(job);
                else GenerateViewPreview(job);
            }
            catch (Exception ex)
            {
                ReportFault(ex);
            }
        }
    }

    private void GenerateTile(Job job)
    {
        var view = job.View;
        var key = job.Key;
        var size = SeedMapTileKey.PixelsOf(key.Kind);
        var sampleScale = key.SampleScale;
        var tileBlocks = key.TileBlocks;

        var originX = (long)key.TileX * tileBlocks;
        var originZ = (long)key.TileZ * tileBlocks;
        if (originX is < int.MinValue or > int.MaxValue || originZ is < int.MinValue or > int.MaxValue)
            return;

        var stripRows = key.Kind == SeedMapTileKind.Full ? FullStripRows : PreviewStripRows;
        var pixels = ArrayPool<int>.Shared.Rent(size * size);
        var strip = ArrayPool<short>.Shared.Rent(size * stripRows);
        var started = Stopwatch.GetTimestamp();

        try
        {
            var colors = Palette.Value;
            for (var row = 0; row < size; row += stripRows)
            {
                // 取消检查放在原生调用之间：一张瓦片生成到一半也能退出。
                if (job.Epoch != Volatile.Read(ref _epoch)) return;

                var rows = Math.Min(stripRows, size - row);
                var rc = SeedMapNative.Biomes(
                    view.Mc, view.Seed, view.Dim, sampleScale,
                    (int)originX, (int)(originZ + (long)row * sampleScale),
                    size, rows, strip);
                if (rc != 0)
                {
                    ReportFault(new InvalidOperationException($"群系生成失败（{rc}）"));
                    return;
                }

                var offset = row * size;
                var count = size * rows;
                for (var i = 0; i < count; i++)
                {
                    var id = strip[i];
                    if ((uint)id >= 256u) id = 0;
                    var c = id * 3;
                    pixels[offset + i] = unchecked((int)0xFF000000)
                        | (colors[c] << 16)
                        | (colors[c + 1] << 8)
                        | colors[c + 2];
                }
            }

            if (job.Epoch != Volatile.Read(ref _epoch)) return;

            var micros = (long)((Stopwatch.GetTimestamp() - started) * 1_000_000.0 / Stopwatch.Frequency);
            Interlocked.Exchange(ref _lastFrameMicros, micros);
            TileReady?.Invoke(new SeedMapTileEventArgs(
                key, view, size, size, pixels, micros / 1000));
            pixels = null!; // 所有权转移给接收方
        }
        finally
        {
            ArrayPool<short>.Shared.Return(strip);
            if (pixels is not null) ArrayPool<int>.Shared.Return(pixels);
        }
    }

    private void GenerateViewPreview(Job job)
    {
        var view = job.View;
        var width = job.Width;
        var height = job.Height;
        var pixels = ArrayPool<int>.Shared.Rent(width * height);
        var strip = ArrayPool<short>.Shared.Rent(width * height);
        var started = Stopwatch.GetTimestamp();

        try
        {
            var colors = Palette.Value;
            var rc = SeedMapNative.Biomes(
                view.Mc, view.Seed, view.Dim, ViewPreviewScale,
                job.OriginX, job.OriginZ, width, height, strip);
            if (rc != 0)
            {
                ReportFault(new InvalidOperationException($"粗预览生成失败（{rc}）"));
                return;
            }

            var count = width * height;
            for (var i = 0; i < count; i++)
            {
                var id = strip[i];
                if ((uint)id >= 256u) id = 0;
                var c = id * 3;
                pixels[i] = unchecked((int)0xFF000000)
                    | (colors[c] << 16)
                    | (colors[c + 1] << 8)
                    | colors[c + 2];
            }

            if (job.Epoch != Volatile.Read(ref _epoch)) return;

            var micros = (long)((Stopwatch.GetTimestamp() - started) * 1_000_000.0 / Stopwatch.Frequency);
            Interlocked.Exchange(ref _lastFrameMicros, micros);
            ViewPreviewReady?.Invoke(new SeedMapViewPreviewEventArgs(
                view, job.Epoch, job.OriginX, job.OriginZ, width, height, pixels, micros / 1000));
            pixels = null!;
        }
        finally
        {
            ArrayPool<short>.Shared.Return(strip);
            if (pixels is not null) ArrayPool<int>.Shared.Return(pixels);
        }
    }

    private void ReportFault(Exception ex)
    {
        _log?.Invoke("seedmap tile: " + ex.Message);
        if (Interlocked.Exchange(ref _faultReported, 1) == 0)
            Faulted?.Invoke(ex.Message);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Interlocked.Increment(ref _epoch);
        try { _cts.Cancel(); } catch { }

        lock (_gate)
        {
            _queue.Clear();
            _pending = 0;
            Monitor.PulseAll(_gate);
        }

        foreach (var thread in _threads)
        {
            try { thread.Join(1000); } catch { }
        }

        _cts.Dispose();
    }
}
