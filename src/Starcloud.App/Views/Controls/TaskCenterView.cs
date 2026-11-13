using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Starcloud.Core.Services;

namespace Starcloud.App.Views.Controls;

/// <summary>Refreshes real Core tasks only while the task flyout is visible.</summary>
public sealed class TaskCenterView : UserControl
{
    private readonly StackPanel _rows = new() { Spacing = 10 };
    private readonly TextBlock _empty = new() { Text = "当前没有任务", Opacity = .65, Margin = new Thickness(0, 24), HorizontalAlignment = HorizontalAlignment.Center };
    private readonly Dictionary<string, TaskRow> _controls = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private int _dirty = 1;
    private bool _attached;
    public TaskCenterView()
    {
        var body = new StackPanel { Spacing = 12 };
        body.Children.Add(new TextBlock { Text = "调度中心", FontSize = 18, FontWeight = FontWeight.SemiBold });
        body.Children.Add(new TextBlock { Text = "当前任务与本次启动器会话的任务记录", FontSize = 12, Opacity = .65 });
        body.Children.Add(_empty);
        body.Children.Add(_rows);
        Content = new ScrollViewer { Content = body, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, MaxHeight = 580 };
        Width = 380;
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
    private void OnChanged() => Interlocked.Exchange(ref _dirty, 1);
    private void Refresh()
    {
        if (Interlocked.Exchange(ref _dirty, 0) == 0) return;
        var tasks = TaskCenterService.Instance.Snapshot();
        _empty.IsVisible = tasks.Count == 0;
        var ids = tasks.Select(t => t.Id).ToHashSet();
        foreach (var id in _controls.Keys.Where(id => !ids.Contains(id)).ToArray())
        {
            _rows.Children.Remove(_controls[id]);
            _controls.Remove(id);
        }
        for (var index = 0; index < tasks.Count; index++)
        {
            var task = tasks[index];
            if (!_controls.TryGetValue(task.Id, out var row))
            {
                _controls[task.Id] = row = new TaskRow(task);
                _rows.Children.Insert(index, row);
            }
            row.Update(task);
        }
    }
    private sealed class TaskRow : Border
    {
        private readonly TextBlock _title = new() { FontSize = 14, FontWeight = FontWeight.Medium };
        private readonly TextBlock _detail = new() { FontSize = 12, Opacity = .7, TextWrapping = TextWrapping.Wrap };
        private readonly ProgressBar _progress = new() { Minimum = 0, Maximum = 1, Height = 3 };
        private readonly Button _cancel = new() { Content = "取消", Classes = { "subtle" }, Padding = new Thickness(8, 3), FontSize = 12 };
        public TaskRow(AppTask task)
        {
            Padding = new Thickness(12);
            CornerRadius = new CornerRadius(10);
            BorderThickness = new Thickness(1);
            this.Bind(BackgroundProperty, this.GetResourceObservable("AppSurfaceBrush"));
            this.Bind(BorderBrushProperty, this.GetResourceObservable("AppBorderBrush"));
            var heading = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
            heading.Children.Add(_title);
            Grid.SetColumn(_cancel, 1);
            heading.Children.Add(_cancel);
            var content = new StackPanel { Spacing = 8 };
            content.Children.Add(heading); content.Children.Add(_detail); content.Children.Add(_progress);
            Child = content;
            _cancel.Click += (_, _) => { if (task.CanCancel && task.State == AppTaskState.Running) TaskCenterService.Instance.Cancel(task); };
        }
        public void Update(AppTask task)
        {
            _title.Text = task.Title;
            _detail.Text = string.IsNullOrWhiteSpace(task.Detail) ? task.State switch { AppTaskState.Running => "正在执行", AppTaskState.Completed => "已完成", AppTaskState.Failed => "失败", _ => "已取消" } : task.Detail;
            _cancel.IsVisible = task.CanCancel && task.State == AppTaskState.Running;
            _progress.IsVisible = task.State == AppTaskState.Running;
            _progress.IsIndeterminate = task.Progress is null;
            _progress.Value = Math.Clamp(task.Progress ?? 0, 0, 1);
        }
    }
}
