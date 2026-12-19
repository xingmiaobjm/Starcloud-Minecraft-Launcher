// 任务中心：全局任务总线。下载（聚合速度）/ 游戏启动 / Java 搜索等长任务在此登记，
// UI（任务中心页面）订阅 Changed 定时快照刷新。线程安全；任务列表保留最近 60 条。

using System.Collections.ObjectModel;

namespace Starcloud.Core.Services;

/// <summary>任务中心任务状态</summary>
public enum AppTaskState
{
    Running,
    Completed,
    Failed,
    Cancelled,
}

/// <summary>竞速下载的单源贡献（TotalBytes 预留：竞速分片无每源预期总量，显示为贡献占比）</summary>
public sealed record AppTaskMirror(string Name, long Bytes, long? TotalBytes);

/// <summary>任务步骤状态</summary>
public enum AppTaskStepState
{
    Pending,
    Running,
    Done,
    Failed,
    Cancelled,
}

/// <summary>任务步骤（真实安装/下载流程的逐阶段清单，进度 null = 不确定进度）</summary>
public sealed class AppTaskStep
{
    public string Title { get; internal set; } = "";
    public AppTaskStepState State { get; internal set; } = AppTaskStepState.Pending;
    public double? Progress { get; internal set; }          // 0 ~ 1，仅 Running 有意义
}

/// <summary>
/// 任务步骤上报入口（可选）：安装/下载流程通过它把真实阶段写入任务中心的步骤清单。
/// 调用方拿到的仍是 <see cref="IProgress{BatchProgress}"/>，用 <c>as ITaskStepReporter</c> 探测即可。
/// </summary>
public interface ITaskStepReporter
{
    /// <summary>预先登记接下来会执行的步骤（保持现有状态，只追加缺失项为 Pending）</summary>
    void PlanSteps(params string[] titles);
    /// <summary>开始一个步骤（之前 Running 的步骤自动收尾为 Done）</summary>
    void StartStep(string title);
    /// <summary>更新当前 Running 步骤的进度（0~1）</summary>
    void UpdateStepProgress(double? progress);
    /// <summary>完成指定步骤</summary>
    void CompleteStep(string title);
}

/// <summary>任务中心的一条任务（进度 null = 不确定进度；Detail 为速度或阶段文本）</summary>
public sealed class AppTask
{
    public string Id { get; } = Guid.NewGuid().ToString("N");
    public string Title { get; internal set; } = "";
    public AppTaskState State { get; internal set; } = AppTaskState.Running;
    public double? Progress { get; internal set; }          // 0 ~ 1
    public string Detail { get; internal set; } = "";       // 速度 / 阶段 / 结果
    public DateTimeOffset StartedAt { get; } = DateTimeOffset.Now;
    public CancellationTokenSource Cts { get; } = new();

    /// <summary>竞速下载各源实时贡献（非竞速任务为空）</summary>
    public List<AppTaskMirror> Mirrors { get; internal set; } = [];

    /// <summary>真实流程步骤清单（列表实例在结构变化时整体替换，读取方不会与写入竞争）</summary>
    public List<AppTaskStep> Steps { get; internal set; } = [];

    /// <summary>当前批次剩余文件数（来自真实 BatchProgress 的 TotalFiles - DoneFiles；未知为 null）</summary>
    public int? RemainingFiles { get; internal set; }

    /// <summary>内部聚合任务（「资源下载」「多源竞速下载」）：只用于速度/统计采样，不在任务中心渲染卡片</summary>
    public bool IsAggregate { get; internal set; }

    /// <summary>
    /// 任务中心要不要展示「取消」按钮。
    /// <para>只有把 <see cref="Cts"/> 真正接进执行链的任务才置位——聚合型任务
    /// （「资源下载」是全部下载活动的总速度展示、「多源竞速下载」是竞速聚合）取消没有意义。</para>
    /// </summary>
    public bool CanCancel { get; set; }
}

/// <summary>任务中心（单例）：Begin 登记 → Update 报告进度 → Complete / Fail 收尾。</summary>
public sealed class TaskCenterService
{
    public static TaskCenterService Instance { get; } = new();

    private readonly object _gate = new();
    private readonly List<AppTask> _tasks = [];
    private const int MaxKept = 60;

    /// <summary>任意变化（新增 / 进度 / 收尾）后触发；UI 侧应节流刷新（定时快照）</summary>
    public event Action? Changed;

    /// <summary>任务收尾（完成 / 失败 / 取消）后触发，供外壳弹左上角反馈。</summary>
    public event Action<AppTask, AppTaskState>? Finished;

    /// <summary>登记新任务；已存在同标题的运行中任务时直接复用（避免 Java 搜索等高频重复登记）</summary>
    public AppTask Begin(string title)
    {
        lock (_gate)
        {
            var existing = _tasks.FirstOrDefault(t =>
                t.State == AppTaskState.Running && t.Title == title);
            if (existing is not null) return existing;
            var task = new AppTask { Title = title };
            _tasks.Insert(0, task);
            if (_tasks.Count > MaxKept) _tasks.RemoveAt(_tasks.Count - 1);
            Changed?.Invoke();
            return task;
        }
    }

    /// <summary>更新进度与详情（均可选，null = 保持不变）</summary>
    public void Update(AppTask task, double? progress = null, string? detail = null, int? remainingFiles = null)
    {
        lock (_gate)
        {
            task.Progress = progress ?? task.Progress;
            if (detail is not null) task.Detail = detail;
            if (remainingFiles is not null) task.RemainingFiles = Math.Max(0, remainingFiles.Value);
            Changed?.Invoke();
        }
    }

    // ── 任务步骤：登记 / 开始 / 推进度 / 完成 ──

    /// <summary>追加待执行步骤（已存在的同名步骤保持原状态，不重复添加）</summary>
    public void PlanSteps(AppTask task, IEnumerable<string> titles)
    {
        lock (_gate)
        {
            if (task.State != AppTaskState.Running) return;
            var steps = task.Steps.ToList();
            var changed = false;
            foreach (var title in titles)
            {
                if (string.IsNullOrWhiteSpace(title)) continue;
                if (steps.Any(s => s.Title == title)) continue;
                steps.Add(new AppTaskStep { Title = title });
                changed = true;
            }
            if (!changed) return;
            task.Steps = steps;
            Changed?.Invoke();
        }
    }

    /// <summary>开始一个步骤；之前处于 Running 的步骤自动记为 Done。</summary>
    public void StartStep(AppTask task, string title)
    {
        if (string.IsNullOrWhiteSpace(title)) return;
        lock (_gate)
        {
            if (task.State != AppTaskState.Running) return;
            var steps = task.Steps.ToList();
            foreach (var step in steps)
                if (step.State == AppTaskStepState.Running) step.State = AppTaskStepState.Done;
            var current = steps.FirstOrDefault(s => s.Title == title);
            if (current is null)
            {
                current = new AppTaskStep { Title = title };
                steps.Add(current);
            }
            current.State = AppTaskStepState.Running;
            current.Progress = null;
            task.Steps = steps;
            Changed?.Invoke();
        }
    }

    /// <summary>更新当前 Running 步骤的进度（0~1）</summary>
    public void UpdateStepProgress(AppTask task, double? progress)
    {
        lock (_gate)
        {
            if (task.State != AppTaskState.Running) return;
            var current = task.Steps.FirstOrDefault(s => s.State == AppTaskStepState.Running);
            if (current is null) return;
            current.Progress = progress;
            Changed?.Invoke();
        }
    }

    /// <summary>按阶段名更新对应 Running 步骤的进度（阶段名不匹配时保持现状）</summary>
    public void SetStepProgress(AppTask task, string title, double? progress)
    {
        lock (_gate)
        {
            if (task.State != AppTaskState.Running) return;
            var step = task.Steps.FirstOrDefault(s => s.Title == title);
            if (step is null || step.State != AppTaskStepState.Running) return;
            step.Progress = progress;
            Changed?.Invoke();
        }
    }

    /// <summary>完成指定步骤（不存在或任务已收尾时忽略）</summary>
    public void CompleteStep(AppTask task, string title)
    {
        lock (_gate)
        {
            if (task.State != AppTaskState.Running) return;
            var step = task.Steps.FirstOrDefault(s => s.Title == title);
            if (step is null) return;
            step.State = AppTaskStepState.Done;
            step.Progress = null;
            Changed?.Invoke();
        }
    }

    /// <summary>登记并跟踪一条任务：取消/失败统一收尾，异常原样抛出。</summary>
    public async Task<T> RunTrackedAsync<T>(string title,
        Func<AppTask, CancellationToken, Task<T>> body,
        Func<T, string> completeDetail,
        CancellationToken ct = default)
    {
        var task = Begin(title);
        task.CanCancel = true;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, task.Cts.Token);
        try
        {
            var result = await body(task, linked.Token);
            Complete(task, completeDetail(result));
            return result;
        }
        catch (OperationCanceledException)
        {
            Cancel(task);
            throw;
        }
        catch (Exception ex)
        {
            Fail(task, ex.Message);
            throw;
        }
    }

    /// <summary>收尾：完成（带结果文本）</summary>
    public void Complete(AppTask task, string? detail = null)
    {
        Finish(task, AppTaskState.Completed, detail);
    }

    /// <summary>收尾：失败（原因进 Detail）</summary>
    public void Fail(AppTask task, string message)
    {
        Finish(task, AppTaskState.Failed, message);
    }

    private void Finish(AppTask task, AppTaskState state, string? detail)
    {
        lock (_gate)
        {
            if (task.State != AppTaskState.Running) return;
            task.State = state;
            task.RemainingFiles = 0;
            foreach (var step in task.Steps)
            {
                if (step.State != AppTaskStepState.Running) continue;
                step.State = state switch
                {
                    AppTaskState.Completed => AppTaskStepState.Done,
                    AppTaskState.Failed => AppTaskStepState.Failed,
                    _ => AppTaskStepState.Cancelled,
                };
                step.Progress = null;
            }
            if (detail is not null) task.Detail = detail;
            else if (state == AppTaskState.Completed) task.Detail = "完成";
            else if (state == AppTaskState.Cancelled) task.Detail = "已取消";
            try { task.Cts.Cancel(); } catch { /* 已释放 */ }
            Changed?.Invoke();
        }
        // 历史通知：任务结束不再留在队列里，而是落成一条带时间的记录（锁外调用，避免与通知中心交叉持锁）
        NotifyFinished(task, state);
        Finished?.Invoke(task, state);
    }

    /// <summary>任务收尾 → 通知文案（Core 产出简体中文，UI 经 Loc.TCore 本地化）</summary>
    private static void NotifyFinished(AppTask task, AppTaskState state)
    {
        var notices = NotificationCenter.Instance;
        switch (state)
        {
            case AppTaskState.Completed:
                notices.Info(string.IsNullOrEmpty(task.Detail) || task.Detail == "完成"
                    ? $"{task.Title} 完成"
                    : $"{task.Title} 完成（{task.Detail}）");
                break;
            case AppTaskState.Failed:
                notices.Error($"{task.Title} 失败（{task.Detail}）");
                break;
            case AppTaskState.Cancelled:
                notices.Warn($"{task.Title} 已取消");
                break;
        }
    }

    /// <summary>请求取消任务（下载流 / 阶段循环会在下一个检查点退出）</summary>
    public void Cancel(AppTask task)
    {
        if (task.State != AppTaskState.Running) return;
        Finish(task, AppTaskState.Cancelled, "已取消");
    }

    /// <summary>当前任务快照（最新在前）</summary>
    public ReadOnlyCollection<AppTask> Snapshot()
    {
        lock (_gate) return _tasks.ToList().AsReadOnly();
    }

    /// <summary>清空全部任务历史（启动器启动时调用：面板只保留本次会话的任务）</summary>
    public void ClearAll()
    {
        lock (_gate)
        {
            _tasks.Clear();
            _downloadTask = null;
            _racingTask = null;
            _racingBytes.Clear();
        }
        Changed?.Invoke();
    }

    /// <summary>运行中任务数（导航徽标 / 任务中心「运行中」统计）</summary>
    public int RunningCount
    {
        get { lock (_gate) return _tasks.Count(t => t.State == AppTaskState.Running); }
    }

    /// <summary>
    /// 运行中任务的聚合进度（0~1，仅统计有确定进度的任务）。
    /// <para>取平均而不是按字节加权：各任务的体量在总线上不可知，硬加权等于编数据。
    /// 没有确定进度的任务（如聚合速度的「资源下载」）不参与，全都不确定时返回 null → 界面显示「—」。</para>
    /// </summary>
    public double? AggregateProgress
    {
        get
        {
            lock (_gate)
            {
                double sum = 0;
                var count = 0;
                foreach (var task in _tasks)
                {
                    if (task.State != AppTaskState.Running) continue;
                    if (task.Progress is not { } progress) continue;
                    sum += progress;
                    count++;
                }
                return count == 0 ? null : sum / count;
            }
        }
    }

    /// <summary>当前聚合下载速度（字节/秒）；没有下载活动时为 0。任务中心「下载速度」统计使用。</summary>
    public double DownloadSpeedBytesPerSecond
    {
        get { lock (_gate) return _emaSpeed; }
    }

    /// <summary>
    /// 剩余文件数（所有运行中任务当前批次的 TotalFiles - DoneFiles 之和）。
    /// 没有运行中任务时为 0；运行中任务都没有文件计数时返回 null → 界面显示「—」。
    /// </summary>
    public int? RemainingFiles
    {
        get
        {
            lock (_gate)
            {
                var running = _tasks.Where(t => t.State == AppTaskState.Running).ToList();
                if (running.Count == 0) return 0;
                var known = running.Where(t => t.RemainingFiles is not null).ToList();
                return known.Count == 0 ? null : known.Sum(t => t.RemainingFiles!.Value);
            }
        }
    }

    // ── 下载聚合（常驻「资源下载」任务：任意下载活动期间显示总速度） ──

    private AppTask? _downloadTask;
    private double _emaSpeed;                // 指数滑动平均速度（字节/秒）
    private long _windowBytes;               // 当前采样窗口内累计的字节
    private long _windowStart;               // 当前采样窗口的起点（TickCount64）
    private int _active;                    // 活动下载计数（>0 期间任务保持 Running）
    private int _closeLoop;                 // 收尾循环单飞标志（1 = 已在跑）

    /// <summary>下载字节上报（DownloadService 各路径调用，n 为本次增量字节）。
    /// 首次调用自动登记常驻任务；活动结束约 3 秒后自动完成。
    /// <para>调用方已按 10 Hz 聚合上报，这里不再做逐次去抖；收尾循环是单飞的
    /// （原来每次上报都 `_ = CloseWhenIdleAsync()`，满速下载时每秒几百个睡眠任务）。</para>
    /// <para>速度按「固定采样窗口」结算，而不是按「距上次任意上报的间隔」：
    /// 多个下载线程的窗口边界天然对齐，第 1 个上报时 dt≈100 ms（算得对），
    /// 紧接着其余几个 dt≈0 ms 而字节数仍是完整窗口的量 → 瞬时速度被放大十倍上百倍，
    /// 面板上就表现为速度疯狂跳动。改成固定窗口后，读数才是真实吞吐。</para></summary>
    public void ReportDownloadBytes(long n)
    {
        if (n <= 0) return;
        AppTask task;
        lock (_gate)
        {
            _downloadTask ??= BeginUnsafe("资源下载", aggregate: true);
            task = _downloadTask;
            Volatile.Write(ref _active, Volatile.Read(ref _active) + 1);

            var now = Environment.TickCount64;
            if (_windowStart == 0)
            {
                _windowStart = now;
                _windowBytes = 0;
            }
            _windowBytes += n;

            // 采样窗口到 200 ms 结算一次：用「窗口字节 ÷ 窗口时长」得到这段时间的真实吞吐
            var windowMs = now - _windowStart;
            if (windowMs >= 200)
            {
                var inst = _windowBytes * 1000.0 / windowMs;
                _emaSpeed = _emaSpeed <= 0 ? inst : (_emaSpeed * 3 + inst) / 4;
                _windowStart = now;
                _windowBytes = 0;
                task.Detail = FormatSpeed(_emaSpeed);
            }
            else if (_emaSpeed > 0)
            {
                // 窗口内沿用上一轮的值，只更新显示
                task.Detail = FormatSpeed(_emaSpeed);
            }
        }
        Changed?.Invoke();
        EnsureCloseLoop();
    }

    /// <summary>启动单飞的收尾循环（已在跑就直接返回）</summary>
    private void EnsureCloseLoop()
    {
        if (Interlocked.CompareExchange(ref _closeLoop, 1, 0) != 0) return;
        _ = CloseWhenIdleAsync();
    }

    /// <summary>
    /// 活动归零后延迟收尾：每 3 秒结算一次计数，归零即完成常驻任务。
    /// 只要期间还有上报（_active > 0）就继续等，所以实现是「一个循环 + 计数器」，而不是「每次上报一个任务」。
    /// </summary>
    private async Task CloseWhenIdleAsync()
    {
        try
        {
            while (true)
            {
                await Task.Delay(3000);
                AppTask task;
                lock (_gate)
                {
                    var pending = Volatile.Read(ref _active);
                    if (pending > 0)
                    {
                        Volatile.Write(ref _active, 0); // 本轮活动已结算，继续等下一轮
                        continue;
                    }
                    if (_downloadTask is null) return;  // 已被清空：收工
                    task = _downloadTask;
                    _downloadTask = null;
                    _windowStart = 0;
                    _windowBytes = 0;
                    _emaSpeed = 0;
                }
                Finish(task, AppTaskState.Completed, "下载完成");
                return;
            }
        }
        finally
        {
            Interlocked.Exchange(ref _closeLoop, 0);
        }
    }

    private AppTask BeginUnsafe(string title, bool aggregate = false)
    {
        var task = new AppTask { Title = title, IsAggregate = aggregate };
        _tasks.Insert(0, task);
        if (_tasks.Count > MaxKept) _tasks.RemoveAt(_tasks.Count - 1);
        return task;
    }

    // ── 多源竞速下载（分片大文件：进度 = 各文件已完成分片 / 各文件总大小，Detail 列各源累计） ──
    //
    // 支持**多文件并发**（整合包安装时同时会有好几个大文件在分片）：每个在跑的文件带一个 token，
    // 只按 token 记账，最后一个文件收尾时才结束这条任务。早期版本是单文件全局字段，
    // 并发时后开始的文件会把前一个的进度清零（表现为进度条来回跳）。

    private sealed class RacingFile
    {
        public string Name = "";
        public long Size;
        public long Done;
    }

    private AppTask? _racingTask;
    private readonly Dictionary<object, RacingFile> _racingFiles = new();
    private readonly Dictionary<string, long> _racingBytes = new();
    private bool _racingFailed;

    /// <summary>竞速下载开始（文件总大小已知 → 显示确定进度）</summary>
    public void ReportRacingBegin(object token, string fileName, long totalSize)
    {
        AppTask task;
        lock (_gate)
        {
            _racingTask ??= BeginUnsafe("多源竞速下载", aggregate: true);
            task = _racingTask;
            if (_racingFiles.Count == 0)
            {
                _racingFailed = false;
                _racingBytes.Clear();
                task.Mirrors = [];
            }
            _racingFiles[token] = new RacingFile { Name = fileName, Size = Math.Max(0, totalSize) };
            UpdateRacingProgress();
        }
        Changed?.Invoke();
    }

    /// <summary>按源上报字节增量（FetchRangeAsync 每块调用）；只驱动每源贡献条，进度由分片完成量统计</summary>
    public void ReportSourceBytes(string sourceName, long n)
    {
        lock (_gate)
        {
            if (_racingTask is null) return;
            _racingBytes[sourceName] = _racingBytes.GetValueOrDefault(sourceName) + n;
            _racingTask.Mirrors = _racingBytes.OrderByDescending(kv => kv.Value)
                .Select(kv => new AppTaskMirror(kv.Key, kv.Value, null)).ToList();
        }
        Changed?.Invoke();
    }

    /// <summary>单个分片成功完成（FetchRangeAsync return true 前）：进度按分片去重累计，单调准确</summary>
    public void ReportChunkDone(object token, long chunkLength)
    {
        lock (_gate)
        {
            if (_racingTask is null) return;
            if (_racingFiles.TryGetValue(token, out var file)) file.Done += chunkLength;
            UpdateRacingProgress();
        }
        Changed?.Invoke();
    }

    /// <summary>竞速下载收尾（ok=false 显示失败，任务保留最近记录）；并发时等最后一个文件结束</summary>
    public void ReportRacingEnd(object token, bool ok, long actualBytes)
    {
        AppTask? task = null;
        List<AppTaskMirror>? mirrors = null;
        var failed = false;
        lock (_gate)
        {
            _racingFiles.Remove(token);
            if (!ok) _racingFailed = true;
            if (_racingFiles.Count > 0)
            {
                UpdateRacingProgress();
            }
            else
            {
                task = _racingTask;
                mirrors = task?.Mirrors.Count > 0 ? task.Mirrors : null;
                failed = _racingFailed;
                _racingTask = null;
                _racingBytes.Clear();
            }
        }
        if (task is null)
        {
            Changed?.Invoke();
            return;
        }

        // 完成态用实际收到的字节标注（探测的分母可能虚大，如「24/37 完成」= 分母错、文件实际 24MB）
        var done = mirrors?.Sum(m => m.Bytes) ?? actualBytes;
        if (!failed) Finish(task, AppTaskState.Completed,
            done > 0 ? $"下载完成（{done / 1048576.0:F1} MB）" : "下载完成");
        else Finish(task, AppTaskState.Failed, "竞速失败（已换源重试或整文件回退）");
    }

    /// <summary>按各在跑文件的分片完成量刷新进度与 Detail（调用方持锁）</summary>
    private void UpdateRacingProgress()
    {
        var task = _racingTask;
        if (task is null) return;
        var total = _racingFiles.Values.Sum(f => f.Size);
        var done = _racingFiles.Values.Sum(f => f.Done);
        task.Progress = total > 0 ? Math.Min(1.0, (double)done / total) : null;
        var name = _racingFiles.Count == 1 ? _racingFiles.Values.First().Name : "";
        task.Detail = total > 0
            ? $"已下载 {done / 1048576.0:F1} MB / {total / 1048576.0:F1} MB"
              + (name.Length > 0 ? $"（{name}）" : $"（{_racingFiles.Count} 个文件）")
            : $"已下载 {done / 1048576.0:F1} MB";
    }

    /// <summary>速度文本（任务中心与任务卡片共用；0 表示还没有字节进来）</summary>
    public static string FormatSpeed(double bytesPerSec) => bytesPerSec switch
    {
        >= 1L << 30 => $"{bytesPerSec / (double)(1L << 30):F1} GB/s",
        >= 1 << 20 => $"{bytesPerSec / 1048576.0:F1} MB/s",
        >= 1024 => $"{bytesPerSec / 1024.0:F0} KB/s",
        > 0 => $"{bytesPerSec:F0} B/s",
        _ => "连接中…",
    };
}
