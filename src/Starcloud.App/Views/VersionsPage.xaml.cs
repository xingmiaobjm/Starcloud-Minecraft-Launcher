using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Starcloud.App.Services;
using Starcloud.App.Shell;
using Starcloud.App.ViewModels;
using Starcloud.App.Views.Controls;
using Starcloud.App.Views.Shared;
using Stellaria.Controls.Controls;

namespace Starcloud.App.Views;

public partial class VersionsPage : UserControl
{
    private LauncherViewModel State => LauncherUi.State;
    public VersionsPage()
    {
        AvaloniaXamlLoader.Load(this);
        AddHandler(KeyDownEvent, Version_KeyDown, RoutingStrategies.Tunnel);
        DataContext = State;
        Loaded += async (_, _) =>
        {
            var list = this.FindControl<StellariaList>("VersionList");
            if (list is not null)
                list.SelectionBarAnimationDuration = UiMotion.Scale(TimeSpan.FromMilliseconds(180));
            await State.InitializeAsync();
            // 版本列表逐行从左羽化入场（与下载页版本列表同一手感）。
            ListReveal.FeatherIn(this, list);
        };
    }
    private async void Directory_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is ComboBox { SelectedItem: string directory } && State.CanEdit)
            await State.ChangeDirectoryAsync(directory);
    }
    private async void ChooseDirectory_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
            if (storage is null || !storage.CanPickFolder) { State.ReportError("当前平台无法打开目录选择器。"); return; }
            var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "选择 .minecraft 游戏目录", AllowMultiple = false });
            if (folders.Count == 0) return;
            var path = folders[0].TryGetLocalPath();
            if (path is null) { State.ReportError("所选目录不是本地文件系统目录。"); return; }
            await State.ChangeDirectoryAsync(path);
        }
        catch (Exception ex) { State.ReportError($"选择目录失败：{ex.Message}"); }
    }
    private async void OpenDirectory_Click(object? sender, RoutedEventArgs e) => await LocalVersionRow.OpenDirectoryAsync(State.Directory);
    private async void Import_Click(object? sender, RoutedEventArgs e) => await MrPackFlow.PickAndImportAsync(this);
    private void Download_Click(object? sender, RoutedEventArgs e) => State.RequestNavigation("download");
    private void Version_Tapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is not Avalonia.Visual visual) return;
        var path = visual.GetSelfAndVisualAncestors().ToArray();
        if (path.Any(control => control is Button or MenuItem)) return;
        if (path.OfType<LocalVersionRow>().FirstOrDefault()?.DataContext is not LocalVersionItem item) return;
        State.RequestNavigation("version-detail", item.Id);
        e.Handled = true;
    }

    private void Version_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None || e.Source is not Avalonia.Visual visual) return;
        var path = visual.GetSelfAndVisualAncestors().ToArray();
        if (path.Any(control => control is Button or MenuItem) || !path.Any(control => control is Stellaria.Controls.Controls.StellariaList)) return;
        if (State.VersionsSelection is not { } item) return;
        State.RequestNavigation("version-detail", item.Id);
        e.Handled = true;
    }
}
