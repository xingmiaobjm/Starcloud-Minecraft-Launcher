namespace Starcloud.App.Views.Shared;

using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Starcloud.App.Services;

/// <summary>
/// 把整合包拖进窗口即导入：主页、版本页、存档页共用。
/// 接受 .mrpack / .zip 文件，以及带 pack.toml 的 packwiz 目录。
/// 导入流程复用 <see cref="MrPackFlow.ImportAsync"/>，包含预览确认与进度弹窗。
/// </summary>
public static class ModPackDropHandler
{
    /// <summary>给页面挂上拖放导入。页面内部子控件若自己处理拖放（如皮肤导入），事件先被子控件吃掉，互不冲突。</summary>
    public static void Attach(Control host)
    {
        DragDrop.SetAllowDrop(host, true);
        host.AddHandler(DragDrop.DragOverEvent, OnDragOver);
        host.AddHandler(DragDrop.DropEvent, OnDrop);
    }

    private static void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = TryGetPack(e) is null ? DragDropEffects.None : DragDropEffects.Copy;
        e.Handled = true;
    }

    private static async void OnDrop(object? sender, DragEventArgs e)
    {
        var pack = TryGetPack(e);
        if (pack is null) return;
        if (sender is not Control control || TopLevel.GetTopLevel(control) is not Window window) return;
        try
        {
            await MrPackFlow.ImportAsync(pack, window, AppServices.Instance);
            await LauncherUi.State.RefreshAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { LauncherUi.State.ReportError($"导入整合包失败：{ex.Message}"); }
    }

    private static string? TryGetPack(DragEventArgs e)
    {
        var item = e.DataTransfer?.TryGetFiles()?.FirstOrDefault();
        if (item is null) return null;
        var path = item.TryGetLocalPath();
        if (string.IsNullOrEmpty(path)) return null;
        if (Directory.Exists(path))
            return File.Exists(Path.Combine(path, "pack.toml")) ? path : null;
        var extension = Path.GetExtension(path);
        return extension.Equals(".mrpack", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".zip", StringComparison.OrdinalIgnoreCase)
            ? path
            : null;
    }
}
