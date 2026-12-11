namespace Starcloud.Core.Services;

/// <summary>
/// 把批量安装/下载进度同时写入调度中心与调用方进度回调。
/// 仅当任务仍在运行时更新，避免安装完成后的迟到回调覆盖结果文本。
/// </summary>
public sealed class TaskCenterProgress(AppTask task, IProgress<BatchProgress>? inner = null)
    : IProgress<BatchProgress>
{
    public void Report(BatchProgress value)
    {
        if (task.State == AppTaskState.Running)
        {
            var detail = value.Stage;
            if (value.TotalFiles > 0) detail += $" · {value.DoneFiles}/{value.TotalFiles}";
            if (value.TotalBytes > 0) detail += $" · {value.Percentage}%";
            TaskCenterService.Instance.Update(task,
                value.TotalBytes > 0 ? value.Percentage / 100.0 : null, detail);
        }
        inner?.Report(value);
    }
}
