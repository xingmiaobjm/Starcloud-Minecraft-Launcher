using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Starcloud.App.Services;
using Starcloud.App.ViewModels;
using Starcloud.App.Views.Dialogs;
using Starcloud.Core.Services;

namespace Starcloud.App.Views.Controls;

public partial class LocalVersionRow
{
    // One confirmation at a time, including across recycled rows and both list presentations.
    private static bool _versionOperationPending;

    private async void Rename_Click(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (DataContext is LocalVersionItem item) await RenameVersionAsync(this, item);
    }

    private async void Copy_Click(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (DataContext is LocalVersionItem item) await CopyVersionAsync(this, item);
    }

    private async void Hide_Click(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (DataContext is LocalVersionItem item) await State.SetVersionHiddenAsync(item, !item.Hidden);
    }

    internal static Task<string?> RenameVersionAsync(Control owner, LocalVersionItem item, Func<bool>? isCurrent = null) =>
        OperateVersionAsync(owner, item, copy: false, isCurrent);

    internal static Task<string?> CopyVersionAsync(Control owner, LocalVersionItem item, Func<bool>? isCurrent = null) =>
        OperateVersionAsync(owner, item, copy: true, isCurrent);

    private static async Task<string?> OperateVersionAsync(Control ownerControl, LocalVersionItem item, bool copy, Func<bool>? isCurrent)
    {
        if (_versionOperationPending || !State.CanEdit ||
            TopLevel.GetTopLevel(ownerControl) is not Window { IsVisible: true } owner) return null;
        bool Current() => owner.IsVisible && TopLevel.GetTopLevel(ownerControl) == owner &&
            (ownerControl is not LocalVersionRow row || ReferenceEquals(row.DataContext, item)) &&
            (isCurrent?.Invoke() ?? true);
        if (!Current()) return null;
        _versionOperationPending = true;
        var services = LauncherUi.VersionManagement;
        var mutationAttempted = false;
        var wasSelected = State.SelectedVersion is { } selected && selected.Id == item.Id &&
            PlatformInfo.PathComparer.Equals(selected.RootDirectory, item.RootDirectory);
        try
        {
            var source = await services.CaptureLocalVersionOperationAsync(item);
            if (!Current()) return null;
            var box = new TextBox
            {
                Name = "VersionOperationName", Text = copy ? "" : item.Id,
                Watermark = copy ? $"例如 {item.Id}-copy" : "新的版本名",
            };
            var includeContent = new CheckBox
            {
                Name = "VersionOperationContent", Content = "同时复制 mods / 存档等隔离内容",
                IsChecked = false, IsVisible = copy && source.Isolated,
            };
            var hint = new TextBlock { Name = "VersionOperationHint", TextWrapping = TextWrapping.Wrap, FontSize = 12 };
            var body = new StackPanel { Spacing = 12, Margin = new Thickness(24), Width = 460 };
            body.Children.Add(new TextBlock
            {
                Text = $"源版本：{source.Id}\n{source.Directory}", TextWrapping = TextWrapping.Wrap,
            });
            body.Children.Add(box);
            body.Children.Add(includeContent);
            body.Children.Add(new TextBlock
            {
                Text = copy
                    ? source.Isolated
                        ? "复制版本 JSON、客户端 JAR 与实例设置。勾选后还复制 mods、saves、config、resourcepacks、shaderpacks；其他文件不复制。副本的上次启动时间与图标会清空。"
                        : "复制版本 JSON、客户端 JAR 与实例设置。此实例使用共享游戏目录，副本仍共享根目录的模组、存档和配置。副本的上次启动时间与图标会清空。"
                    : "将移动整个版本目录，同步更改 JSON / JAR 文件名、JSON ID 和实例档案键；上次选择此版本时也会更新启动器记录。",
                TextWrapping = TextWrapping.Wrap, FontSize = 12,
            });
            body.Children.Add(hint);
            var dialog = new ThemedDialog
            {
                Title = copy ? "复制版本" : "重命名版本", Content = body,
                PrimaryButtonText = copy ? "确认复制" : "确认重命名", CloseButtonText = "取消",
                DefaultButton = DialogButton.Close,
            };
            void Validate()
            {
                try
                {
                    var name = box.Text ?? "";
                    LocalVersionOperations.ValidateName(name);
                    if (string.Equals(name, item.Id, StringComparison.OrdinalIgnoreCase))
                        throw new ArgumentException("请输入不同的新版本名（不支持仅修改大小写）。");
                    hint.Text = $"确认后写入：{Path.Combine(source.Root, "versions", name)}";
                    dialog.IsPrimaryButtonEnabled = true;
                }
                catch (ArgumentException error)
                {
                    hint.Text = error.Message;
                    dialog.IsPrimaryButtonEnabled = false;
                }
            }
            box.TextChanged += (_, _) => Validate();
            Validate();
            if (await dialog.ShowAsync(owner) != DialogResult.Primary) return null;
            if (!Current() || State.IsBusy)
                throw new InvalidOperationException("版本行或启动器状态已改变，请重新打开菜单并确认。");
            var newId = box.Text ?? "";
            mutationAttempted = true;
            await services.ApplyLocalVersionOperationAsync(source, newId, copy,
                includeContent.IsVisible && includeContent.IsChecked == true, confirmed: true);
            await State.RefreshAsync();
            if (!copy && wasSelected && PlatformInfo.PathComparer.Equals(State.Directory, source.Root))
                State.SelectedVersion = State.InstalledVersions.FirstOrDefault(v => v.Id == newId);
            return newId;
        }
        catch (Exception error)
        {
            // A Core IO failure may leave partial work. Refresh disk truth before displaying the error.
            if (mutationAttempted)
            {
                try { await State.RefreshAsync(); }
                catch (Exception refreshError) { State.ReportError($"刷新版本列表失败：{refreshError.Message}"); }
            }
            State.ReportError($"{(copy ? "复制" : "重命名")}失败：{error.Message}");
            return null;
        }
        finally { _versionOperationPending = false; }
    }
}
