using Avalonia.Controls;
using Avalonia;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using Avalonia.Media;
using Starcloud.App.ViewModels;
using Starcloud.App.Views.Dialogs;
using System.Diagnostics;

namespace Starcloud.App.Views;

public partial class SavesPage : UserControl
{
    private readonly SavesLibraryViewModel _model = new();
    private bool _dialogOpen;

    public SavesPage()
    {
        AvaloniaXamlLoader.Load(this);
        DataContext = _model;
        Loaded += async (_, _) => { _model.Attach(); await _model.RefreshAsync(); };
        Unloaded += (_, _) => _model.Detach();
    }

    private SavesLibraryRow? Row(object? sender) => (sender as Control)?.DataContext as SavesLibraryRow ?? _model.SelectedSave;
    private void SaveRow_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (Row(sender) is { } row) _model.SelectedSave = row;
    }
    private async void LaunchRow_Click(object? sender, RoutedEventArgs e)
    {
        if (_dialogOpen || !_model.CanEdit) return;
        if (Row(sender) is { } row) _model.SelectedSave = row;
        await _model.LaunchCommand.ExecuteAsync(null);
    }

    private async Task WithDialogAsync(Func<Task> action)
    {
        if (_dialogOpen || !_model.CanEdit) return;
        _dialogOpen = true;
        try { await action(); }
        catch (Exception ex) { _model.ReportError(ex.Message); }
        finally { _dialogOpen = false; }
    }

    private async Task<bool> ConfirmAsync(string title, string message, string primary, bool destructive = false)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner)
            throw new InvalidOperationException("当前页面没有可用于确认操作的窗口。");
        var dialog = new ThemedDialog
        {
            Title = title, PrimaryButtonText = primary, CloseButtonText = "取消",
            DefaultButton = destructive ? DialogButton.Close : DialogButton.Primary,
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, MaxWidth = 460, Margin = new Thickness(24) }
        };
        return await dialog.ShowAsync(owner) == DialogResult.Primary;
    }

    private async void Delete_Click(object? sender, RoutedEventArgs e)
    {
        var row = Row(sender);
        if (row is null) return;
        await WithDialogAsync(async () =>
        {
            if (!await ConfirmAsync("删除世界", $"确定要删除「{row.Name}」吗？\n世界文件夹将被移除，建议先备份。此操作不可恢复。\n\n{row.WorldPath}", "删除", true)) return;
            await _model.RunOperationAsync("删除失败", (operations, settings) =>
            { operations.DeleteConfirmed(settings, row.Info); return $"已删除世界「{row.Name}」。"; }, refresh: true);
        });
    }
    private async void Backup_Click(object? sender, RoutedEventArgs e)
    {
        var row = Row(sender);
        if (row is null) return;
        await WithDialogAsync(async () =>
        {
            if (!await ConfirmAsync("备份世界", $"将「{row.Name}」压缩备份到 backups 文件夹，可能需要一些时间，继续吗？", "开始备份")) return;
            await _model.RunOperationAsync("备份失败", (operations, settings) => $"已备份到 {operations.Backup(settings, row.Info)}");
        });
    }
    private async void ExportShare_Click(object? sender, RoutedEventArgs e)
    {
        var row = Row(sender);
        if (row is null) return;
        await WithDialogAsync(async () =>
        {
            var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
            if (storage is null || !storage.CanSave) throw new InvalidOperationException("当前平台无法打开文件保存对话框。");
            var name = new string(row.Name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray()).Trim();
            var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "导出世界分享包", SuggestedFileName = (name.Length == 0 ? "world" : name) + "-分享包.zip",
                DefaultExtension = "zip", ShowOverwritePrompt = true,
                FileTypeChoices = [new FilePickerFileType("世界分享包") { Patterns = ["*.zip"] }]
            });
            if (file is null) return;
            using (file)
            {
                var path = file.TryGetLocalPath() ?? throw new InvalidOperationException("请选择本地文件保存位置。");
                var overwrite = File.Exists(path);
                if (overwrite && !await ConfirmAsync("覆盖分享包", $"目标文件已经存在，确定要替换吗？\n{path}", "覆盖", true)) return;
                await _model.RunOperationAsync("导出失败", (operations, settings) => $"已导出分享包：{operations.Export(settings, row.Info, path, overwrite)}");
            }
        });
    }
    private async void ImportShare_Click(object? sender, RoutedEventArgs e)
    {
        await WithDialogAsync(async () =>
        {
            var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
            if (storage is null || !storage.CanOpen) throw new InvalidOperationException("当前平台无法打开文件选择器。");
            var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "导入世界分享包到共享存档目录", AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("世界分享包") { Patterns = ["*.zip"] }]
            });
            if (files.Count == 0) return;
            using var file = files[0];
            var path = file.TryGetLocalPath() ?? throw new InvalidOperationException("请选择本地 ZIP 分享包。");
            await _model.RunOperationAsync("导入失败", (operations, settings) => $"已导入到共享存档目录：{operations.Import(settings, path)}", refresh: true);
        });
    }
    private async void OpenFolder_Click(object? sender, RoutedEventArgs e)
    {
        if (_dialogOpen || Row(sender) is not { } row) return;
        await _model.RunOperationAsync("打开文件夹失败", (_, settings) =>
        { var path = SavesLibraryOperations.WorldDirectory(settings, row.Info); OpenDirectory(path); return $"已打开世界文件夹：{path}"; });
    }
    private async void OpenSavesDir_Click(object? sender, RoutedEventArgs e)
    {
        if (_dialogOpen) return;
        await _model.RunOperationAsync("打开存档目录失败", (_, settings) =>
        { var path = SavesLibraryOperations.SharedDirectory(settings); OpenDirectory(path); return $"已打开共享存档目录：{path}"; });
    }
    private static void OpenDirectory(string path)
    {
        var start = new ProcessStartInfo
        {
            FileName = OperatingSystem.IsWindows() ? path : OperatingSystem.IsMacOS() ? "open" : "xdg-open",
            UseShellExecute = OperatingSystem.IsWindows(), CreateNoWindow = true
        };
        if (!OperatingSystem.IsWindows()) start.ArgumentList.Add(path);
        using var process = Process.Start(start);
        if (!OperatingSystem.IsWindows())
        {
            if (process is null) throw new InvalidOperationException("无法打开文件管理器。");
            process.WaitForExit();
            if (process.ExitCode != 0) throw new InvalidOperationException($"文件管理器返回错误 {process.ExitCode}。");
        }
    }
}
