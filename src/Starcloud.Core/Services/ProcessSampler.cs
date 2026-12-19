// 游戏进程采样器：CPU / 内存 / 线程 / GPU 单点读数
// 设计：docs/designs/2026-09-26-game-running-status-panel-design.md §3
//
// 只读自己启动的这一局进程：不枚举全机器进程，不做历史聚合。
// CPU% 口径与 NovaFpsWatcher 一致（TotalProcessorTime 差分 ÷ 间隔 ÷ 核数）；
// GPU% 复用同程序集的 internal PdhNative，任何失败返回 null（不写 0，避免与"真的 0%"混淆）。

using System.Diagnostics;

namespace Starcloud.Core.Services;

/// <summary>一次采样的读数；<see cref="GpuPercent"/> = null 表示计数器不可用</summary>
public readonly record struct GameRunSample(
    DateTime At,
    double CpuPercent,
    long WorkingSetBytes,
    long PeakWorkingSetBytes,
    int ThreadCount,
    double? GpuPercent);

/// <summary>单个游戏进程的连续采样器（持有一次进程句柄，进程退出后 <see cref="TrySample"/> 恒 false）</summary>
public sealed class ProcessSampler : IDisposable
{
    private readonly Process? _process;
    private TimeSpan _lastCpuTime;
    private DateTime _lastSampleAt;
    private int _gpuCollectFailStreak;
    private bool _gpuBroken; // GPU 链路判死（连续失败）后本局不再尝试
    private bool _disposed;

    public ProcessSampler(int pid)
    {
        try
        {
            _process = Process.GetProcessById(pid);
            _lastCpuTime = _process.TotalProcessorTime;
            _lastSampleAt = DateTime.UtcNow;
        }
        catch
        {
            _process = null; // pid 已失效：不采样，不抛
        }
    }

    /// <summary>本次采样是否成功（进程已退出 / 句柄失效 → false，不抛异常）</summary>
    public bool TrySample(bool collectGpu, out GameRunSample sample)
    {
        sample = default;
        var proc = _process;
        if (proc is null) return false;
        try
        {
            if (proc.HasExited) return false;
            proc.Refresh();
        }
        catch
        {
            return false;
        }

        // 各项独立取值，单项失败回退 0，不整条失败
        var workingSet = TryRead(() => proc.WorkingSet64);
        var peak = TryRead(() => proc.PeakWorkingSet64);
        var threads = (int)TryRead(() => proc.Threads.Count);

        // CPU%：与 NovaFpsWatcher 同口径（间隔过短时不给差分，避免除零与假尖峰）
        double cpu = 0;
        try
        {
            var nowCpu = proc.TotalProcessorTime;
            var nowAt = DateTime.UtcNow;
            var elapsed = (nowAt - _lastSampleAt).TotalSeconds;
            if (elapsed > 0.5)
            {
                cpu = (nowCpu - _lastCpuTime).TotalSeconds
                      / elapsed / Environment.ProcessorCount * 100.0;
                cpu = Math.Clamp(cpu, 0, 100);
                _lastCpuTime = nowCpu;
                _lastSampleAt = nowAt;
            }
        }
        catch { cpu = 0; }

        sample = new GameRunSample(
            DateTime.Now, cpu, workingSet, peak, threads,
            collectGpu ? SampleGpuPercent(proc.Id) : null);
        return true;
    }

    private static long TryRead(Func<long> read)
    {
        try { return read(); } catch { return 0; }
    }

    // ── PDH GPU Engine 采样（best-effort：任何失败返回 null，连续失败判死本局不再试） ──
    // 计数器路径与降级口径同 NovaFpsWatcher.SampleGpuPercent。

    private double? SampleGpuPercent(int pid)
    {
        if (!OperatingSystem.IsWindows()) return null;
        if (_gpuBroken) return null;
        var paths = ExpandGpuInstances(pid);
        if (paths.Count == 0)
        {
            MarkGpuFail();
            return null;
        }
        if (!PdhNative.TryCollectSum(paths, out var sum))
        {
            MarkGpuFail();
            return null;
        }
        _gpuCollectFailStreak = 0;
        return Math.Clamp(sum, 0, 100);
    }

    private void MarkGpuFail()
    {
        if (++_gpuCollectFailStreak >= 2) _gpuBroken = true; // 两次失败即判死，省开销
    }

    private static List<string> ExpandGpuInstances(int pid)
    {
        var pattern = $@"\GPU Engine(pid_{pid}_*)\Utilization Percentage";
        return PdhNative.ExpandWildcard(pattern);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _process?.Dispose(); } catch { /* 已退出忽略 */ }
    }
}

/// <summary>PDH P/Invoke（同程序集 internal，供 NovaFpsWatcher 与 ProcessSampler 共用）。所有失败静默返回 false/null，由上层降级。</summary>
internal static class PdhNative
{
    private const int PDH_MORE_DATA = unchecked((int)0x800007D2);

    public static List<string> ExpandWildcard(string englishPath)
    {
        var result = new List<string>();
        try
        {
            uint size = 0;
            var hr = PdhExpandWildCardPathW(null, englishPath, null, ref size, 0);
            if (hr != PDH_MORE_DATA || size == 0) return result;

            var buf = new char[size];
            hr = PdhExpandWildCardPathW(null, englishPath, buf, ref size, 0);
            if (hr != 0) return result;

            // 双 \0 分隔的多字符串
            var start = 0;
            for (var i = 0; i < size && buf[i] != '\0' || start < i; i++)
            {
                if (buf[i] == '\0')
                {
                    if (i > start) result.Add(new string(buf, start, i - start));
                    start = i + 1;
                    if (i + 1 < size && buf[i + 1] == '\0') break; // 列表结束
                }
            }
        }
        catch
        {
            result.Clear();
        }
        return result;
    }

    /// <summary>一次性收集：为每个实例建 counter，collect 一轮后求和。3s 一次，开销可忽略。</summary>
    public static bool TryCollectSum(List<string> paths, out double sum)
    {
        sum = 0;
        if (paths.Count == 0 || paths.Count > 128) return false; // 异常膨胀直接放弃
        IntPtr query = IntPtr.Zero;
        var counters = new List<IntPtr>(paths.Count);
        try
        {
            if (PdhOpenQueryW(null, 0, out query) != 0) return false;
            foreach (var p in paths)
            {
                if (PdhAddEnglishCounterW(query, p, IntPtr.Zero, out var h) != 0) return false;
                counters.Add(h);
            }
            if (PdhCollectQueryData(query) != 0) return false;

            // GPU Utilization 是 double 采样值（非差值型），单轮即可读
            foreach (var h in counters)
            {
                if (PdhGetFormattedCounterValueD(h, out var v) == 0) sum += v;
            }
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            foreach (var h in counters) PdhRemoveCounter(h);
            if (query != IntPtr.Zero) PdhCloseQuery(query);
        }
    }

    [System.Runtime.InteropServices.DllImport("pdh.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int PdhExpandWildCardPathW(string? szDataSource, string szPath,
        char[]? mszPathList, ref uint pcchPathList, uint dwFlags);

    [System.Runtime.InteropServices.DllImport("pdh.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int PdhOpenQueryW(string? szDataSource, IntPtr dwUserData, out IntPtr phQuery);

    [System.Runtime.InteropServices.DllImport("pdh.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int PdhAddEnglishCounterW(IntPtr hQuery, string szFullCounterPath,
        IntPtr dwUserData, out IntPtr phCounter);

    [System.Runtime.InteropServices.DllImport("pdh.dll")]
    private static extern int PdhCollectQueryData(IntPtr hQuery);

    [System.Runtime.InteropServices.DllImport("pdh.dll")]
    private static extern int PdhGetFormattedCounterValue(IntPtr hCounter, uint dwFormat,
        IntPtr lpdwType, out PDH_FMT_COUNTERVALUE pValue);

    [System.Runtime.InteropServices.DllImport("pdh.dll")]
    private static extern int PdhRemoveCounter(IntPtr hCounter);

    [System.Runtime.InteropServices.DllImport("pdh.dll")]
    private static extern int PdhCloseQuery(IntPtr hQuery);

    private const uint PDH_FMT_DOUBLE = 0x00000200;

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct PDH_FMT_COUNTERVALUE
    {
        public uint CStatus;
        public double doubleValue;
    }

    private static int PdhGetFormattedCounterValueD(IntPtr hCounter, out double value)
    {
        var hr = PdhGetFormattedCounterValue(hCounter, PDH_FMT_DOUBLE, IntPtr.Zero, out var v);
        value = v.doubleValue;
        return hr;
    }
}
