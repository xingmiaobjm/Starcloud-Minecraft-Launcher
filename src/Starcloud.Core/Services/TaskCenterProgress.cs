namespace Starcloud.Core.Services;

/// <summary>
/// 把批量安装/下载进度同时写入任务中心与调用方进度回调。
/// 仅当任务仍在运行时更新，避免安装完成后的迟到回调覆盖结果文本。
/// </summary>
public sealed class TaskCenterProgress(AppTask task, IProgress<BatchProgress>? inner = null)
    : IProgress<BatchProgress>, ITaskStepReporter
{
    public void Report(BatchProgress value)
    {
        if (task.State == AppTaskState.Running)
        {
            var detail = value.Stage;
            if (value.TotalFiles > 0) detail += $" · {value.DoneFiles}/{value.TotalFiles}";
            if (value.TotalBytes > 0) detail += $" · {value.Percentage}%";
            var remaining = value.TotalFiles > 0 ? Math.Max(0, value.TotalFiles - value.DoneFiles) : (int?)null;
            TaskCenterService.Instance.Update(task,
                value.TotalBytes > 0 ? value.Percentage / 100.0 : null, detail, remaining);
            if (value.TotalBytes > 0)
                TaskCenterService.Instance.SetStepProgress(task, value.Stage, value.Percentage / 100.0);
        }
        inner?.Report(value);
    }

    public void PlanSteps(params string[] titles) => TaskCenterService.Instance.PlanSteps(task, titles);

    public void StartStep(string title) => TaskCenterService.Instance.StartStep(task, title);

    public void UpdateStepProgress(double? progress) => TaskCenterService.Instance.UpdateStepProgress(task, progress);

    public void CompleteStep(string title) => TaskCenterService.Instance.CompleteStep(task, title);
}
