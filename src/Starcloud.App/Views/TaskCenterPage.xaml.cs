using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Starcloud.Core.Services;

namespace Starcloud.App.Views;

/// <summary>
/// 任务中心（独立页面）：左侧竖排三块实时统计（总进度 / 下载速度 / 剩余文件），
/// 右侧任务卡片与逐步骤清单，底部最近失败横幅；没有任务时空状态覆盖整页（含左侧统计）。
/// 数据全部来自 <see cref="TaskCenterService"/> 的真实快照。
/// <para>只在页面挂载期间订阅 Changed 并跑 300ms 刷新定时器，离开页面即停表，不做后台空转。</para>
/// </summary>
public partial class TaskCenterPage : UserControl
{
    private static readonly IBrush FailureBrush = new SolidColorBrush(Color.Parse("#BD392E"));

    private readonly Dictionary<string, TaskRow> _rows = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private readonly TextBlock _progressValue;
    private readonly TextBlock _speedValue;
    private readonly TextBlock _remainingValue;
    private readonly TextBlock _taskCount;
    private readonly Border _emptyOverlay;
    private readonly StackPanel _taskRows;
    private const int AutoExitDelayMs = 1200;
    private CancellationTokenSource? _autoExitCts;
    private bool _sawRunning;
    private int _dirty = 1;
    private bool _attached;

    public TaskCenterPage()
    {
        AvaloniaXamlLoader.Load(this);
        _progressValue = Need<TextBlock>("ProgressValue");
        _speedValue = Need<TextBlock>("SpeedValue");
        _remainingValue = Need<TextBlock>("RemainingValue");
        _taskCount = Need<TextBlock>("TaskCountText");
        _emptyOverlay = Need<Border>("EmptyOverlay");
        _taskRows = Need<StackPanel>("TaskRows");
        _timer.Tick += (_, _) => Refresh();
        AttachedToVisualTree += (_, _) =>
        {
            if (_attached) return;
            _attached = true;
            TaskCenterService.Instance.Changed += OnChanged;
            Interlocked.Exchange(ref _dirty, 1);
            Refresh();
            _timer.Start();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            _attached = false;
            _sawRunning = false;
            CancelAutoExit();
            _timer.Stop();
            TaskCenterService.Instance.Changed -= OnChanged;
        };
    }

    private void ScheduleAutoExit()
    {
        if (_autoExitCts is not null) return;
        var cts = new CancellationTokenSource();
        _autoExitCts = cts;
        _ = AutoExitAsync(cts);
    }

    private async Task AutoExitAsync(CancellationTokenSource cts)
    {
        try
        {
            await Task.Delay(AutoExitDelayMs, cts.Token);
        }
        catch (OperationCanceledException)
        {
            if (ReferenceEquals(_autoExitCts, cts)) _autoExitCts = null;
            cts.Dispose();
            return;
        }
        if (!ReferenceEquals(_autoExitCts, cts) || cts.IsCancellationRequested) return;
        _autoExitCts = null;
        cts.Dispose();
        if (!_attached) return;
        if (TopLevel.GetTopLevel(this) is MainWindow window)
            window.ExitTaskCenter();
    }

    private void CancelAutoExit()
    {
        if (_autoExitCts is not { } cts) return;
        _autoExitCts = null;
        try { cts.Cancel(); } catch { /* 已释放 */ }
    }

    private T Need<T>(string name)
        where T : Control =>
        this.FindControl<T>(name) ?? throw new InvalidOperationException($"任务中心缺少控件 {name}");

    private void OnChanged() => Interlocked.Exchange(ref _dirty, 1);

    private void Refresh()
    {
        if (Interlocked.Exchange(ref _dirty, 0) == 0) return;
        var center = TaskCenterService.Instance;
        // 内部聚合任务（「资源下载」「多源竞速下载」）只驱动左侧速度/统计，不作为卡片展示
        var tasks = center.Snapshot().Where(t => !t.IsAggregate).ToList();

        // 左侧统计
        var aggregate = center.AggregateProgress;
        _progressValue.Text = aggregate is { } progress ? $"{progress * 100:F2} %" : "—";
        var speed = center.DownloadSpeedBytesPerSecond;
        _speedValue.Text = speed > 0 ? TaskCenterService.FormatSpeed(speed) : "0 B/s";
        _remainingValue.Text = center.RemainingFiles is { } remaining ? remaining.ToString() : "—";
        _taskCount.Text = $"{tasks.Count} 条记录";

        // 所有任务结束后自动退出任务中心（只在本次进入期间观察过运行中任务时触发，避免回看历史时被踢出）
        var hasRunning = tasks.Any(t => t.State == AppTaskState.Running);
        if (hasRunning)
        {
            _sawRunning = true;
            CancelAutoExit();
        }
        else if (_sawRunning && tasks.Count > 0)
        {
            ScheduleAutoExit();
        }

        // 右侧任务卡片：按 Id 增量更新，避免每 300ms 重建整个列表
        _emptyOverlay.IsVisible = tasks.Count == 0;
        var ids = tasks.Select(t => t.Id).ToHashSet();
        foreach (var id in _rows.Keys.Where(id => !ids.Contains(id)).ToArray())
        {
            _taskRows.Children.Remove(_rows[id]);
            _rows.Remove(id);
        }
        for (var index = 0; index < tasks.Count; index++)
        {
            var task = tasks[index];
            if (!_rows.TryGetValue(task.Id, out var row))
            {
                _rows[task.Id] = row = new TaskRow(task);
                _taskRows.Children.Insert(Math.Min(index, _taskRows.Children.Count), row);
            }
            row.Update(task);
        }
    }

    /// <summary>
    /// 一条任务卡片：标题 + 状态/取消；有真实步骤时显示逐条步骤清单（✓ / 百分比 / ···），
    /// 没有步骤的任务保留详情 + 进度条。
    /// </summary>
    private sealed class TaskRow : Border
    {
        private readonly TextBlock _title = new()
        {
            FontSize = 15,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        private readonly TextBlock _state = new()
        {
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0),
        };
        private readonly Button _cancel = new()
        {
            Content = "✕",
            Classes = { "subtle" },
            Padding = new Thickness(8, 2),
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Top,
        };
        private readonly StackPanel _steps = new() { Spacing = 6, Margin = new Thickness(2, 12, 0, 2) };
        private readonly StackPanel _fallback = new() { Spacing = 8, Margin = new Thickness(0, 8, 0, 0) };
        private readonly TextBlock _detail = new() { FontSize = 12, Opacity = .7, TextWrapping = TextWrapping.Wrap };
        private readonly ProgressBar _progress = new() { Minimum = 0, Maximum = 1, Height = 4 };
        private readonly List<StepRow> _stepRows = [];
        private string? _lastTitle;
        private bool? _lastCancelVisible, _lastStepsVisible, _lastFallbackVisible, _lastStateVisible, _lastProgressVisible;
        private string? _lastStateText, _lastDetailText;
        private bool? _lastProgressIndeterminate;
        private double _lastProgressValue = double.NaN;
        private IBrush? _lastStateBrush;

        public TaskRow(AppTask task)
        {
            Padding = new Thickness(16);
            CornerRadius = new CornerRadius(16);
            BorderThickness = new Thickness(1);
            this.Bind(BackgroundProperty, this.GetResourceObservable("AppSurfaceBrush"));
            this.Bind(BorderBrushProperty, this.GetResourceObservable("AppBorderBrush"));
            ToolTip.SetTip(_cancel, "取消任务");

            var heading = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 6 };
            heading.Children.Add(_title);
            Grid.SetColumn(_state, 1);
            heading.Children.Add(_state);
            Grid.SetColumn(_cancel, 2);
            heading.Children.Add(_cancel);

            _fallback.Children.Add(_detail);
            _fallback.Children.Add(_progress);

            var content = new StackPanel();
            content.Children.Add(heading);
            content.Children.Add(_steps);
            content.Children.Add(_fallback);
            Child = content;

            _cancel.Click += (_, _) =>
            {
                if (task.CanCancel && task.State == AppTaskState.Running) TaskCenterService.Instance.Cancel(task);
            };
        }

        public void Update(AppTask task)
        {
            if (!string.Equals(_lastTitle, task.Title, StringComparison.Ordinal))
            {
                _lastTitle = task.Title;
                _title.Text = task.Title;
            }
            Set(ref _lastCancelVisible, task.CanCancel && task.State == AppTaskState.Running, v => _cancel.IsVisible = v);

            var steps = task.Steps;
            Set(ref _lastStepsVisible, steps.Count > 0, v => _steps.IsVisible = v);
            Set(ref _lastFallbackVisible, steps.Count == 0, v => _fallback.IsVisible = v);
            if (steps.Count > 0) UpdateSteps(steps);

            var stateText = task.State switch
            {
                AppTaskState.Running => steps.Count > 0 ? "" : task.Progress is { } progress ? $"{progress * 100:F0}%" : "",
                AppTaskState.Completed => "已完成",
                AppTaskState.Failed => "失败",
                _ => "已取消",
            };
            if (!string.Equals(_lastStateText, stateText, StringComparison.Ordinal))
            {
                _lastStateText = stateText;
                _state.Text = stateText;
            }
            Set(ref _lastStateVisible, stateText.Length > 0, v => _state.IsVisible = v);
            var brush = task.State == AppTaskState.Failed ? FailureBrush : null;
            if (!ReferenceEquals(_lastStateBrush, brush))
            {
                _lastStateBrush = brush;
                _state.Foreground = brush;
            }
            var opacity = task.State == AppTaskState.Running ? 1 : .7;
            if (_state.Opacity != opacity) _state.Opacity = opacity;

            var detail = string.IsNullOrWhiteSpace(task.Detail)
                ? task.State switch
                {
                    AppTaskState.Running => "正在执行",
                    AppTaskState.Completed => "已完成",
                    AppTaskState.Failed => "失败",
                    _ => "已取消",
                }
                : task.Detail;
            if (!string.Equals(_lastDetailText, detail, StringComparison.Ordinal))
            {
                _lastDetailText = detail;
                _detail.Text = detail;
            }
            Set(ref _lastProgressVisible, task.State == AppTaskState.Running, v => _progress.IsVisible = v);
            Set(ref _lastProgressIndeterminate, task.Progress is null, v => _progress.IsIndeterminate = v);
            var value = Math.Clamp(task.Progress ?? 0, 0, 1);
            if (_lastProgressValue != value)
            {
                _lastProgressValue = value;
                _progress.Value = value;
            }
        }

        private static void Set(ref bool? slot, bool value, Action<bool> apply)
        {
            if (slot == value) return;
            slot = value;
            apply(value);
        }

        private void UpdateSteps(List<AppTaskStep> steps)
        {
            while (_stepRows.Count < steps.Count)
            {
                var row = new StepRow();
                _stepRows.Add(row);
                _steps.Children.Add(row);
            }
            for (var i = steps.Count; i < _stepRows.Count; i++)
            {
                if (_stepRows[i].IsVisible) _stepRows[i].IsVisible = false;
            }
            for (var i = 0; i < steps.Count; i++)
            {
                var row = _stepRows[i];
                if (!row.IsVisible) row.IsVisible = true;
                row.Update(steps[i]);
            }
        }
    }

    /// <summary>一行步骤：左侧状态（✓ / 百分比 / ··· / ✕）+ 步骤标题。</summary>
    private sealed class StepRow : Grid
    {
        private readonly TextBlock _marker = new()
        {
            Classes = { "stepMarker" },
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 0, 10, 0),
        };
        private readonly TextBlock _title = new()
        {
            Classes = { "stepTitle" },
            VerticalAlignment = VerticalAlignment.Center,
        };
        private string? _lastTitle, _lastMarker, _lastMarkerClass;
        private bool _titleFailed;

        public StepRow()
        {
            ColumnDefinitions = new ColumnDefinitions("42,*");
            Children.Add(_marker);
            Grid.SetColumn(_title, 1);
            Children.Add(_title);
        }

        public void Update(AppTaskStep step)
        {
            if (!string.Equals(_lastTitle, step.Title, StringComparison.Ordinal))
            {
                _lastTitle = step.Title;
                _title.Text = step.Title;
            }

            string marker;
            string? markerClass;
            switch (step.State)
            {
                case AppTaskStepState.Done:
                    marker = "✓";
                    markerClass = "done";
                    break;
                case AppTaskStepState.Running:
                    marker = step.Progress is { } progress ? $"{progress * 100:F0}%" : "···";
                    markerClass = "running";
                    break;
                case AppTaskStepState.Failed:
                    marker = "✕";
                    markerClass = "failed";
                    break;
                case AppTaskStepState.Cancelled:
                    marker = "—";
                    markerClass = null;
                    break;
                default:
                    marker = "···";
                    markerClass = null;
                    break;
            }

            if (!string.Equals(_lastMarker, marker, StringComparison.Ordinal))
            {
                _lastMarker = marker;
                _marker.Text = marker;
            }
            if (!string.Equals(_lastMarkerClass, markerClass, StringComparison.Ordinal))
            {
                if (_lastMarkerClass is not null) _marker.Classes.Remove(_lastMarkerClass);
                if (markerClass is not null) _marker.Classes.Add(markerClass);
                _lastMarkerClass = markerClass;
            }
            var failed = step.State == AppTaskStepState.Failed;
            if (_titleFailed != failed)
            {
                _titleFailed = failed;
                if (failed) _title.Classes.Add("failed");
                else _title.Classes.Remove("failed");
            }
        }
    }
}
