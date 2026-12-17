using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Starcloud.App;
using Starcloud.App.Shell;
using Starcloud.App.Views;
using Starcloud.Core.Services;
using global::Stellaria.Controls.Controls;
using Xunit;

namespace Starcloud.App.Tests;

/// <summary>任务中心回归守卫：路由必须是独立页面，页面必须展示 TaskCenterService 里的真实任务。</summary>
public sealed class TaskCenterPageTests
{
    [Fact]
    public void Shell_registers_task_center_as_shortcut_page()
    {
        var route = Assert.Single(BuiltinShellPlugin.PageDefinitions, d => d.Tag == "Tasks");

        Assert.Equal("任务中心", route.Title);
        Assert.False(route.InNav);   // 侧栏不出条目：只从标题栏进
        Assert.False(route.Footer);
        Assert.IsType<TaskCenterPage>(route.CreatePage());
    }

    [AvaloniaFact]
    public void Task_center_opens_from_shortcut_without_sidebar_selection()
    {
        var window = new MainWindow();
        try
        {
            window.Show();
            window.UpdateLayout();
            var navigation = window.FindControl<StellariaList>("NavigationList")!;
            Assert.DoesNotContain(navigation.ItemsSource!.OfType<ShellRoute>(), r => r.Id == "Tasks");

            window.NavigateToPage("Tasks");
            window.UpdateLayout();

            Assert.Equal("Tasks", window.CurrentPage);
            // 侧栏里没有这一项 → 选中项为空，也不会出现选中条
            Assert.Null(navigation.SelectedItem);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Empty_state_overlay_covers_stats_and_task_layers()
    {
        var page = new TaskCenterPage();
        var overlay = page.FindControl<Border>("EmptyOverlay")!;
        var root = Assert.IsType<Grid>(overlay.Parent);

        // 空状态层必须和「左侧统计 + 右侧任务」的内容层同级，才能盖住整页（含三块统计）；
        // 若被塞进任务卡内部，就只剩任务区被盖住。
        Assert.Equal(2, root.Children.Count);
        var content = Assert.IsType<Grid>(root.Children[0]);
        Assert.Contains(content.Children.OfType<StackPanel>(), stats => stats.Children.Count == 3);
        Assert.Same(overlay, root.Children[1]);
    }

    [AvaloniaFact]
    public void Page_renders_real_service_tasks_with_progress_and_state()
    {
        var center = TaskCenterService.Instance;
        var installing = center.Begin("任务中心回归-安装");
        center.Update(installing, 0.42, "1/2 文件", remainingFiles: 1);
        var launching = center.Begin("任务中心回归-启动");
        try
        {
            var page = new TaskCenterPage();
            var window = new Window { Width = 1100, Height = 700, Content = page };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            var rows = page.FindControl<StackPanel>("TaskRows")!;
            var installRow = FindRow(rows, "任务中心回归-安装");
            Assert.Contains("42%", Texts(installRow));
            Assert.Contains("1/2 文件", Texts(installRow));
            Assert.Equal("1", page.FindControl<TextBlock>("RemainingValue")!.Text);
            Assert.Equal("42.00 %", page.FindControl<TextBlock>("ProgressValue")!.Text);

            // 不确定进度的任务照样出现在列表里（进度条走不确定态），左侧统计来自服务
            var launchRow = FindRow(rows, "任务中心回归-启动");
            Assert.DoesNotContain("%", Texts(launchRow));
            Assert.False(page.FindControl<Border>("EmptyOverlay")!.IsVisible);

            // 失败后：重新挂载页面（真实页面生命周期）必须按最新快照重绘 → 卡片状态 + 底部横幅
            center.Fail(launching, "JVM 路径无效");
            window.Content = null;
            window.Content = page;
            Dispatcher.UIThread.RunJobs();

            Assert.Contains("失败", Texts(FindRow(rows, "任务中心回归-启动")));
        }
        finally
        {
            // 只收尾自己登记的任务：不 ClearAll，避免清掉并行测试正在上报的下载任务
            center.Complete(installing);
            center.Fail(launching, "清理");
        }
    }

    [AvaloniaFact]
    public void ExitTaskCenter_returns_to_previous_page()
    {
        var window = new MainWindow();
        try
        {
            window.Show();
            window.UpdateLayout();
            window.NavigateToPage("Download");
            window.UpdateLayout();
            window.NavigateToPage("Tasks");
            window.UpdateLayout();
            Assert.Equal("Tasks", window.CurrentPage);

            window.ExitTaskCenter();
            window.UpdateLayout();

            Assert.Equal("Download", window.CurrentPage);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Page_renders_task_steps_with_done_running_and_pending_markers()
    {
        var center = TaskCenterService.Instance;
        var task = center.Begin("任务中心回归-步骤");
        center.PlanSteps(task, ["下载原版 json 文件", "下载原版支持库文件", "下载原版资源文件"]);
        center.StartStep(task, "下载原版 json 文件");
        center.CompleteStep(task, "下载原版 json 文件");
        center.StartStep(task, "下载原版支持库文件");
        center.UpdateStepProgress(task, 0.53);
        try
        {
            var page = new TaskCenterPage();
            var window = new Window { Width = 1100, Height = 700, Content = page };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            var row = FindRow(page.FindControl<StackPanel>("TaskRows")!, "任务中心回归-步骤");
            var texts = Texts(row);
            Assert.Contains("✓", texts);
            Assert.Contains("53%", texts);
            Assert.Contains("···", texts);
            Assert.Contains("下载原版支持库文件", texts);
            Assert.Contains("下载原版资源文件", texts);

            center.Complete(task);
        }
        finally
        {
            center.Complete(task);
        }
    }

    private static Border FindRow(StackPanel rows, string title) =>
        rows.Children.OfType<Border>().First(row => Texts(row).Contains(title));

    private static List<string?> Texts(Control control) =>
        [.. control.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text)];
}
