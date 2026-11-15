using Starcloud.App.ViewModels;
using Starcloud.Core.Services;

namespace Starcloud.App.Services;

public sealed partial class AppServices
{
    internal Task<LocalVersionOperationSource> CaptureLocalVersionOperationAsync(LocalVersionItem item) =>
        OnDiskAsync(() => LocalVersionOperations.Capture(item, Settings));

    internal async Task ApplyLocalVersionOperationAsync(LocalVersionOperationSource source, string newId,
        bool copy, bool copyContent, bool confirmed)
    {
        // The same gate also protects launch/preflight, deletion, profile writes and root changes.
        await OnDiskAsync(() =>
        {
            if (LauncherUi.State.IsBusy) throw new InvalidOperationException("启动器有其他活动操作，请稍后重试。");
            LocalVersionOperations.Apply(source, Settings, newId, copy, copyContent, confirmed);
        });
        if (copy) return;
        try
        {
            await UpdateSettingsAsync(settings =>
            {
                if (PlatformInfo.PathComparer.Equals(Path.GetFullPath(settings.DotMinecraft), source.Root) &&
                    string.Equals(settings.LastVersion, source.Id, StringComparison.Ordinal))
                    settings.LastVersion = newId;
            });
        }
        catch (Exception error)
        {
            throw new IOException($"版本目录与档案已重命名为 {newId}，但启动器的上次选择保存失败；请刷新并重新选择版本。{error.Message}", error);
        }
    }
}
