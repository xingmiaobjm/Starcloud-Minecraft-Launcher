using Avalonia.Controls;

using Avalonia;
using Avalonia.Controls.Shapes;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Starcloud.App.Services;
using Starcloud.App.Services.Contracts;
using Starcloud.App.Views.Controls;
using Starcloud.Core.Services;

namespace Starcloud.App.Views;

public partial class RunningStatusPage : UserControl
{
    private readonly IRunningStatusServices _monitor;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool _active, _filling, _readingLog;
    private int _pendingKillPid, _lastPid;
    /// <summary>上一条已提示的错误：日志轮询每秒跑一次，同一错误只提示一遍，避免刷屏。</summary>
    private string? _lastError;
    private int[] _pids = [];
    private sealed record SessionChoice(int Pid, string Version) { public override string ToString() => $"{Version} · PID {Pid}"; }

    public RunningStatusPage() : this(new AppRunningStatusServices(AppServices.Instance)) { }

    public RunningStatusPage(IRunningStatusServices monitor)
    {
        _monitor = monitor ?? throw new ArgumentNullException(nameof(monitor));
        AvaloniaXamlLoader.Load(this);
        Loaded += OnLoaded;
        Unloaded += (_, _) => { _active = false; _timer.Stop(); _monitor.Changed -= RuntimeChanged; };
        _timer.Tick += async (_, _) => { Render(); await ReadLiveLogAsync(); };
    }

    private async void OnLoaded(object? sender, RoutedEventArgs e)
    {
        _active = true;
        try
        {
            await _monitor.EnsureInitializedAsync();
            if (!_active) return;
            // The shared monitor discovers genuine session registrations, including games
            // launched before this page opened or before the launcher restarted.
            await Task.Run(() =>
            {
                _monitor.Configure(() => _monitor.DotMinecraft);
                _monitor.Start();
            });
            if (!_active) return;
            _monitor.Changed -= RuntimeChanged;
            _monitor.Changed += RuntimeChanged;
            _timer.Start();
            Render();
            await ReadLiveLogAsync();
        }
        catch (Exception ex) { if (_active) ShowError($"无法读取游戏运行状态：{ex.Message}"); }
    }

    private void RuntimeChanged(GameRunInfo? info) => Dispatcher.UIThread.Post(() => { if (_active) Render(); });
    private void Render()
    {
        if (!_active) return;
        var current = _monitor.Current;
        var instances = _monitor.Instances;
        var combo = this.FindControl<ComboBox>("InstanceCombo")!;
        var pids = instances.Select(i => i.Pid).ToArray();
        if (!_pids.SequenceEqual(pids))
        {
            _pids = pids;
            _filling = true;
            try { combo.ItemsSource = instances.Select(i => new SessionChoice(i.Pid, i.VersionId)).ToArray(); }
            finally { _filling = false; }
        }
        _filling = true;
        try { combo.SelectedIndex = Array.IndexOf(pids, current?.Pid ?? 0); }
        finally { _filling = false; }
        this.FindControl<Border>("EmptyCard")!.IsVisible = current is null;
        this.FindControl<Border>("HeroCard")!.IsVisible = current is not null;
        this.FindControl<Grid>("PerfGrid")!.IsVisible = current is not null;
        this.FindControl<Grid>("DetailGrid")!.IsVisible = current is not null;
        if (current?.Pid != _lastPid)
        {
            _lastPid = current?.Pid ?? 0;
            _pendingKillPid = 0;
            this.FindControl<Border>("KillConfirmation")!.IsVisible = false;
            this.FindControl<SelectableTextBlock>("LiveLogText")!.Text = "";
        }
        if (current is null) return;
        var duration = DateTime.Now - current.StartedAt;
        SetText("UptimeText", $"已运行 {(int)duration.TotalHours:00}:{duration.Minutes:00}:{duration.Seconds:00}");
        SetText("SessionText", $"启动时间 {current.StartedAt:yyyy-MM-dd HH:mm:ss}" + (current.RecoveredFromLock ? " · 从会话记录恢复" : "") + (_monitor.SamplingPaused ? " · 采样已暂停，请点击刷新重试" : ""));
        var sample = current.Latest;
        var sampled = sample.At != default;
        SetText("CpuValue", sampled ? $"{sample.CpuPercent:F1}%" : "--");
        SetText("MemoryValue", sampled ? $"{sample.WorkingSetBytes / 1048576d:F0} MB" : "--");
        SetText("GpuValue", sampled && _monitor.CollectGpu && sample.GpuPercent is { } gpu ? $"{gpu:F1}%" : "--");
        SetText("CpuSub", sampled ? $"{sample.ThreadCount} 个线程 · 每 {_monitor.IntervalMs / 1000d:g} 秒采样" : "等待首次采样");
        SetText("MemorySub", sampled ? $"峰值 {sample.PeakWorkingSetBytes / 1048576d:F0} MB" : "等待首次采样");
        SetText("GpuSub", !_monitor.CollectGpu ? "GPU 采集已关闭" : sample.GpuPercent is null ? "当前无法获取 GPU 计数器" : "游戏进程的 GPU 占用");
        this.FindControl<MenuItem>("GpuMenu")!.Header = _monitor.CollectGpu ? "✓ 采集 GPU 占用" : "采集 GPU 占用";
        var ctx = _monitor.LaunchContext;
        this.FindControl<SelectableTextBlock>("ConfigText")!.Text = ctx is null
            ? "此会话没有可用的启动上下文。\n实际 JVM、内存上限和窗口参数未记录。"
            : $"Java  {ctx.JavaPath}\n内存  {ctx.MinMemoryMb}–{ctx.MaxMemoryMb} MB\n实例模式  {(ctx.Isolation == "isolated" ? "版本隔离" : "共享目录")}\n窗口  {(ctx.Fullscreen ? "全屏" : $"{ctx.WindowWidth} × {ctx.WindowHeight}")}\nJVM 参数\n{string.Join(Environment.NewLine, ctx.ExtraJvmArgs)}";
        SetText("ContentText", ctx is null ? "未记录本局内容计数" : $"模组 {ctx.ModCount} · 光影包 {ctx.ShaderPackCount} · 资源包 {ctx.ResourcePackCount}");
        DrawSparks();
    }

    private void DrawSparks()
    {
        var samples = _monitor.Samples(60);
        Draw("Cpu", samples.Select(s => (double?)s.CpuPercent).ToArray(), 100);
        Draw("Memory", samples.Select(s => (double?)s.WorkingSetBytes).ToArray(), Math.Max(1, samples.Select(s => (double)s.WorkingSetBytes).DefaultIfEmpty(1).Max() * 1.1));
        Draw("Gpu", samples.Select(s => _monitor.CollectGpu ? s.GpuPercent : null).ToArray(), 100);
    }
    private void Draw(string prefix, double?[] values, double max)
    {
        var canvas = this.FindControl<Canvas>(prefix + "Canvas")!;
        var line = this.FindControl<Polyline>(prefix + "Spark")!;
        // Unknown GPU readings stay unknown; never draw them as zero utilization.
        if (values.Length < 2 || values.Any(v => !v.HasValue)) { line.Points = []; return; }
        var width = Math.Max(1, canvas.Bounds.Width);
        line.Points = values.Select((v, i) => new Point(i * width / (values.Length - 1), 42 - Math.Clamp(v!.Value / max, 0, 1) * 40)).ToList();
    }
    private async Task ReadLiveLogAsync()
    {
        if (_readingLog || !_active || _monitor.Current is not { } current) return;
        _readingLog = true;
        try
        {
            var lines = await Task.Run(() => _monitor.TailLog(200));
            if (!_active || _monitor.Current?.Pid != current.Pid) return;
            _lastError = null; // 读成功即视为恢复，下次再失败还能提示
            var text = string.Join(Environment.NewLine, lines);
            var block = this.FindControl<SelectableTextBlock>("LiveLogText")!;
            if (block.Text == text) return;
            var scroll = this.FindControl<ScrollViewer>("LiveLogScroll")!;
            var bottom = scroll.Offset.Y >= scroll.Extent.Height - scroll.Viewport.Height - 24;
            block.Text = text.Length == 0 ? "（此会话暂无日志）" : text;
            if (bottom) Dispatcher.UIThread.Post(scroll.ScrollToEnd, DispatcherPriority.Background);
        }
        catch (Exception ex) { if (_active) ShowError($"读取游戏日志失败：{ex.Message}"); }
        finally { _readingLog = false; }
    }
    private void SetText(string name, string value) => this.FindControl<TextBlock>(name)!.Text = value;
    private void ShowError(string message)
    {
        if (string.Equals(_lastError, message, StringComparison.Ordinal)) return;
        _lastError = message;
        Toast.Show(message, ToastKind.Error);
    }
    private void Spark_SizeChanged(object? sender, SizeChangedEventArgs e) { if (_active) DrawSparks(); }
    private void Instance_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    { if (!_filling && (sender as ComboBox)?.SelectedItem is SessionChoice choice) _monitor.Select(choice.Pid); }
    private void Retry_Click(object? sender, RoutedEventArgs e) { _monitor.Start(); Render(); }
    private void SampleMenu_Click(object? sender, RoutedEventArgs e) { if (sender is Button button) button.ContextMenu?.Open(button); }
    private void Interval_Click(object? sender, RoutedEventArgs e) { if (int.TryParse((sender as MenuItem)?.Tag?.ToString(), out var value)) _monitor.IntervalMs = value; Render(); }
    private void Gpu_Click(object? sender, RoutedEventArgs e) { _monitor.CollectGpu = !_monitor.CollectGpu; Render(); }
    private void GoHome_Click(object? sender, RoutedEventArgs e) => LauncherUi.State.RequestNavigation("home");
    private void OpenLogs_Click(object? sender, RoutedEventArgs e)
    {
        LogsPage.OpenGameSourceOnNextLoad = true;
        LauncherUi.State.RequestNavigation("logs", "game");
    }
    private void Kill_Click(object? sender, RoutedEventArgs e)
    {
        if (_monitor.Current is not { } current) return;
        _pendingKillPid = current.Pid;
        SetText("KillPrompt", $"结束 {current.VersionId}（PID {current.Pid}）？未保存的游戏进度可能丢失。");
        this.FindControl<Border>("KillConfirmation")!.IsVisible = true;
    }
    private void CancelKill_Click(object? sender, RoutedEventArgs e) { _pendingKillPid = 0; this.FindControl<Border>("KillConfirmation")!.IsVisible = false; }
    private void ConfirmKill_Click(object? sender, RoutedEventArgs e)
    {
        if (_pendingKillPid > 0 && _monitor.Instances.Any(i => i.Pid == _pendingKillPid)) _monitor.Kill(_pendingKillPid);
        CancelKill_Click(sender, e);
    }
}
