// 任务中心任务总线单元测试：登记去重 / 状态收尾 / 清除已完成 / 运行中计数
// 服务是进程内单例（UI 与 Core 共用同一份任务列表），因此每个用例先清空再断言。

using Starcloud.Core.Services;
using Xunit;

namespace Starcloud.Core.Tests;

/// <summary>与 <see cref="NotificationCenterTests"/> 同集合：任务收尾会写通知中心，二者必须串行。</summary>
[Collection("进程内单例")]
public class TaskCenterServiceTests
{
    private static TaskCenterService Fresh()
    {
        var tc = TaskCenterService.Instance;
        tc.ClearAll();
        NotificationCenter.Instance.Clear();
        return tc;
    }

    [Fact]
    public void Begin_SameTitleWhileRunning_ReusesExistingTask()
    {
        var tc = Fresh();

        var first = tc.Begin("资源下载");
        var second = tc.Begin("资源下载");

        Assert.Same(first, second);
        Assert.Single(tc.Snapshot());
    }

    [Fact]
    public void Begin_AfterPreviousFinished_CreatesNewTask()
    {
        var tc = Fresh();

        var first = tc.Begin("资源下载");
        tc.Complete(first);
        var second = tc.Begin("资源下载");

        Assert.NotSame(first, second);
        Assert.Equal(2, tc.Snapshot().Count);
        Assert.Equal(1, tc.RunningCount);
    }

    [Fact]
    public void Complete_SetsStateAndDefaultDetail()
    {
        var tc = Fresh();
        var task = tc.Begin("安装 1.21.4");

        tc.Complete(task);

        Assert.Equal(AppTaskState.Completed, task.State);
        Assert.Equal("完成", task.Detail);
        Assert.Equal(0, tc.RunningCount);
    }

    [Fact]
    public void Fail_KeepsReasonInDetail()
    {
        var tc = Fresh();
        var task = tc.Begin("安装 1.21.4");

        tc.Fail(task, "下载失败：连接超时");

        Assert.Equal(AppTaskState.Failed, task.State);
        Assert.Equal("下载失败：连接超时", task.Detail);
        Assert.Equal(0, tc.RunningCount);
    }

    [Fact]
    public void Cancel_FinishedTask_IsNoOp()
    {
        var tc = Fresh();
        var task = tc.Begin("安装 1.21.4");
        tc.Complete(task);

        tc.Cancel(task);

        Assert.Equal(AppTaskState.Completed, task.State);
    }

    [Fact]
    public void Complete_AppendsInfoNotice()
    {
        var tc = Fresh();
        var task = tc.Begin("搜索 Java");

        tc.Complete(task, "扫描完成");

        var notice = Assert.Single(NotificationCenter.Instance.Snapshot());
        Assert.Equal(NoticeLevel.Info, notice.Level);
        Assert.Equal("搜索 Java 完成（扫描完成）", notice.Message);
    }

    [Fact]
    public void Fail_AppendsErrorNotice()
    {
        var tc = Fresh();
        var task = tc.Begin("安装 1.21.4");

        tc.Fail(task, "连接超时");

        var notice = Assert.Single(NotificationCenter.Instance.Snapshot());
        Assert.Equal(NoticeLevel.Error, notice.Level);
        Assert.Equal("安装 1.21.4 失败（连接超时）", notice.Message);
    }

    [Fact]
    public void Finish_RaisesFinishedEventWithState()
    {
        var tc = Fresh();
        var finished = new List<(string Title, AppTaskState State)>();
        void Handler(AppTask task, AppTaskState state) => finished.Add((task.Title, state));
        tc.Finished += Handler;
        try
        {
            var completed = tc.Begin("安装版本 1.20.1");
            tc.Complete(completed, "版本 1.20.1 已就绪");
            var failed = tc.Begin("安装版本 1.21.1");
            tc.Fail(failed, "连接超时");
            var cancelled = tc.Begin("安装版本 1.22.1");
            tc.Cancel(cancelled);

            Assert.Contains(("安装版本 1.20.1", AppTaskState.Completed), finished);
            Assert.Contains(("安装版本 1.21.1", AppTaskState.Failed), finished);
            Assert.Contains(("安装版本 1.22.1", AppTaskState.Cancelled), finished);
        }
        finally
        {
            tc.Finished -= Handler;
        }
    }

    [Fact]
    public void Complete_Twice_AppendsSingleNotice()
    {
        var tc = Fresh();
        var task = tc.Begin("资源下载");

        tc.Complete(task);
        tc.Complete(task);

        Assert.Single(NotificationCenter.Instance.Snapshot());
    }

    [Fact]
    public void AggregateProgress_AveragesOnlyRunningDeterminateTasks()
    {
        var tc = Fresh();
        var install = tc.Begin("安装 1.21.4");
        tc.Update(install, 0.4);
        var racing = tc.Begin("多源竞速下载");
        tc.Update(racing, 0.8);
        var unknown = tc.Begin("搜索 Java");   // 不确定进度（Progress = null）不参与聚合

        Assert.Equal(0.6, tc.AggregateProgress!.Value, 6);

        tc.Complete(install);
        Assert.Equal(0.8, tc.AggregateProgress!.Value, 6);

        tc.Complete(racing);
        tc.Complete(unknown);

        // 没有运行中的确定进度任务 → null（界面显示「—」，而不是编一个 0%）
        Assert.Null(tc.AggregateProgress);
    }

    [Fact]
    public void Steps_PlanStartProgressComplete_TracksRealLifecycle()
    {
        var tc = Fresh();
        var task = tc.Begin("安装版本 1.20.1");

        tc.PlanSteps(task, ["下载原版 json 文件", "下载原版支持库文件", "下载原版资源文件"]);
        Assert.Equal(3, task.Steps.Count);
        Assert.All(task.Steps, step => Assert.Equal(AppTaskStepState.Pending, step.State));

        tc.StartStep(task, "下载原版 json 文件");
        Assert.Equal(AppTaskStepState.Running, task.Steps[0].State);
        tc.CompleteStep(task, "下载原版 json 文件");
        Assert.Equal(AppTaskStepState.Done, task.Steps[0].State);

        tc.StartStep(task, "下载原版支持库文件");
        tc.SetStepProgress(task, "下载原版支持库文件", 0.53);
        Assert.Equal(AppTaskStepState.Done, task.Steps[0].State);
        Assert.Equal(AppTaskStepState.Running, task.Steps[1].State);
        Assert.Equal(0.53, task.Steps[1].Progress!.Value, 6);
        Assert.Equal(AppTaskStepState.Pending, task.Steps[2].State);

        tc.Complete(task, "版本 1.20.1 已就绪");
        Assert.Equal(AppTaskStepState.Done, task.Steps[1].State);
    }

    [Fact]
    public void Fail_MarksRunningStepFailed_AndCancelMarksCancelled()
    {
        var tc = Fresh();
        var task = tc.Begin("安装版本 1.20.1");
        tc.PlanSteps(task, ["下载原版 json 文件", "下载原版支持库文件"]);
        tc.StartStep(task, "下载原版支持库文件");

        tc.Fail(task, "连接超时");

        Assert.Equal(AppTaskStepState.Failed, task.Steps[1].State);
        Assert.Equal(AppTaskStepState.Pending, task.Steps[0].State);

        var cancelled = tc.Begin("安装版本 1.21.1");
        tc.PlanSteps(cancelled, ["下载原版 json 文件"]);
        tc.StartStep(cancelled, "下载原版 json 文件");
        tc.Cancel(cancelled);
        Assert.Equal(AppTaskStepState.Cancelled, cancelled.Steps[0].State);
    }

    [Fact]
    public void RemainingFiles_SumsRunningTaskFileCounts()
    {
        var tc = Fresh();
        var installing = tc.Begin("安装版本 1.20.1");
        tc.Update(installing, 0.25, "1/4 文件", remainingFiles: 3);
        var launching = tc.Begin("启动游戏");
        tc.Update(launching, 0.5, "启动中");

        Assert.Equal(3, tc.RemainingFiles);

        tc.Complete(installing);
        Assert.Null(tc.RemainingFiles);   // 剩下的运行中任务没有文件计数 → 未知
        tc.Complete(launching);
        Assert.Equal(0, tc.RemainingFiles);   // 没有运行中任务 → 0
    }

    [Fact]
    public void TaskCenterProgress_MapsBatchProgressToTaskAndStep()
    {
        var tc = Fresh();
        var task = tc.Begin("安装版本 1.20.1");
        tc.PlanSteps(task, ["下载原版支持库文件"]);
        tc.StartStep(task, "下载原版支持库文件");
        BatchProgress? forwarded = null;

        var progress = new TaskCenterProgress(task, new DelegateProgress(p => forwarded = p));
        progress.Report(new BatchProgress("下载原版支持库文件", 1, 4, 50, 100, 10, 5));

        Assert.NotNull(forwarded);
        Assert.Equal(0.5, task.Progress!.Value, 6);
        Assert.Equal(3, task.RemainingFiles);
        Assert.Equal(0.5, task.Steps[0].Progress!.Value, 6);
        Assert.Equal(AppTaskStepState.Running, task.Steps[0].State);
    }

    private sealed class DelegateProgress(Action<BatchProgress> report) : IProgress<BatchProgress>
    {
        public void Report(BatchProgress value) => report(value);
    }

    [Fact]
    public void Snapshot_NewestFirst()
    {
        var tc = Fresh();
        var first = tc.Begin("第一个");
        tc.Complete(first);
        var second = tc.Begin("第二个");
        tc.Complete(second);

        var snapshot = tc.Snapshot();

        // 断言"相对顺序"而不是绝对位置：单例是进程内共享的，其他 collection 的并行测试
        // （下载集成测试会上报字节并登记任务）可能往同一份列表里塞任务——
        // 绝对位置断言会因此偶发失败（2026-10-14 实测到的 flaky）
        var ids = snapshot.Select(t => t.Id).ToList();
        Assert.True(ids.IndexOf(second.Id) < ids.IndexOf(first.Id),
            $"新任务应排在旧任务之前：second@{ids.IndexOf(second.Id)} first@{ids.IndexOf(first.Id)}");
    }
}
