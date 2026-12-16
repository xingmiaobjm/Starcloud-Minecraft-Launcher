using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Starcloud.Core.Services;

namespace Starcloud.App.Views;

/// <summary>
/// 任务中心（独立页面）：左侧竖排三块实时统计（总进度 / 下载速度 / 运行中），
/// 右侧任务卡片列表，底部最近失败横幅；没有任务时空状态覆盖整页（含左侧统计）。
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
    private readonly TextBlock _runningValue;
    private readonly TextBlock _taskCount;
    private readonly Border _failureBanner;
    private readonly TextBlock _failureText;
    private readonly Border _emptyOverlay;
    private readonly StackPanel _taskRows;
    private int _dirty = 1;
    private bool _attached;

    public TaskCenterPage()
    {
        AvaloniaXamlLoader.Load(this);
        _progressValue = Need<TextBlock>("ProgressValue");
        _speedValue = Need<TextBlock>("SpeedValue");
        _runningValue = Need<TextBlock>("RunningValue");
        _taskCount = Need<TextBlock>("TaskCountText");
        _failureBanner = Need<Border>("FailureBanner");
        _failureText = Need<TextBlock>("FailureText");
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
            _timer.Stop();
            TaskCenterService.Instance.Changed -= OnChanged;
        };
    }

    private T Need<T>(string name)
        where T : Control =>
        this.FindControl<T>(name) ?? throw new InvalidOperationException($"任务中心缺少控件 {name}");

    private void OnChanged() => Interlocked.Exchange(ref _dirty, 1);

    private void Refresh()
    {
        if (Interlocked.Exchange(ref _dirty, 0) == 0) return;
        var center = TaskCenterService.Instance;
        var tasks = center.Snapshot();

        // 左侧统计
        var aggregate = center.AggregateProgress;
        _progressValue.Text = aggregate is { } progress ? $"{progress * 100:F1} %" : "—";
        var speed = center.DownloadSpeedBytesPerSecond;
        _speedValue.Text = speed > 0 ? TaskCenterService.FormatSpeed(speed) : "0 B/s";
        _runningValue.Text = center.RunningCount.ToString();
        _taskCount.Text = $"{tasks.Count} 条记录";

        // 底部失败横幅：最近一条失败任务（新任务在前）
        var failed = tasks.FirstOrDefault(t => t.State == AppTaskState.Failed);
        _failureBanner.IsVisible = failed is not null;
        if (failed is not null) _failureText.Text = $"{failed.Title} 失败：{failed.Detail}";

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

    /// <summary>一条任务卡片：标题 + 状态/百分比 + 详情 + 进度条 + 取消。</summary>
    private sealed class TaskRow : Border
    {
        private readonly TextBlock _title = new()
        {
            FontSize = 14,
            FontWeight = FontWeight.Medium,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        private readonly TextBlock _detail = new() { FontSize = 12, Opacity = .7, TextWrapping = TextWrapping.Wrap };
        private readonly TextBlock _state = new()
        {
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Top,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(8, 1, 0, 0),
        };
        private readonly ProgressBar _progress = new() { Minimum = 0, Maximum = 1, Height = 4 };
        private readonly Button _cancel = new()
        {
            Content = "✕",
            Classes = { "subtle" },
            Padding = new Thickness(8, 2),
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Top,
        };

        public TaskRow(AppTask task)
        {
            Padding = new Thickness(14);
            CornerRadius = new CornerRadius(12);
            BorderThickness = new Thickness(1);
            this.Bind(BackgroundProperty, this.GetResourceObservable("AppSurfaceBrush"));
            this.Bind(BorderBrushProperty, this.GetResourceObservable("AppBorderBrush"));
            ToolTip.SetTip(_cancel, "取消任务");

            var heading = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 8 };
            heading.Children.Add(_title);
            Grid.SetColumn(_state, 1);
            heading.Children.Add(_state);
            Grid.SetColumn(_cancel, 2);
            heading.Children.Add(_cancel);

            var content = new StackPanel { Spacing = 8 };
            content.Children.Add(heading);
            content.Children.Add(_detail);
            content.Children.Add(_progress);
            Child = content;

            _cancel.Click += (_, _) =>
            {
                if (task.CanCancel && task.State == AppTaskState.Running) TaskCenterService.Instance.Cancel(task);
            };
        }

        public void Update(AppTask task)
        {
            _title.Text = task.Title;
            _detail.Text = string.IsNullOrWhiteSpace(task.Detail)
                ? task.State switch
                {
                    AppTaskState.Running => "正在执行",
                    AppTaskState.Completed => "已完成",
                    AppTaskState.Failed => "失败",
                    _ => "已取消",
                }
                : task.Detail;
            _cancel.IsVisible = task.CanCancel && task.State == AppTaskState.Running;
            _progress.IsVisible = task.State == AppTaskState.Running;
            _progress.IsIndeterminate = task.Progress is null;
            _progress.Value = Math.Clamp(task.Progress ?? 0, 0, 1);

            _state.Text = task.State switch
            {
                AppTaskState.Running => task.Progress is { } progress ? $"{progress * 100:F0}%" : "",
                AppTaskState.Completed => "已完成",
                AppTaskState.Failed => "失败",
                _ => "已取消",
            };
            _state.IsVisible = _state.Text.Length > 0;
            _state.Foreground = task.State switch
            {
                AppTaskState.Failed => FailureBrush,
                AppTaskState.Completed or AppTaskState.Cancelled => null,
                _ => null,
            };
            _state.Opacity = task.State == AppTaskState.Running ? 1 : .7;
        }
    }
}
