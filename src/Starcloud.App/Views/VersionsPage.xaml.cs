using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Starcloud.App.Services;
using Starcloud.App.Shell;
using Starcloud.App.ViewModels;
using Starcloud.App.Views.Controls;
using Starcloud.App.Views.Dialogs;
using Starcloud.App.Views.Shared;
using Starcloud.Core.Services;
using global::Stellaria.Controls.Controls;

namespace Starcloud.App.Views;

public partial class VersionsPage : UserControl
{
    private LauncherViewModel State => LauncherUi.State;
    public VersionsPage()
    {
        AvaloniaXamlLoader.Load(this);
        AddHandler(KeyDownEvent, Version_KeyDown, RoutingStrategies.Tunnel);
        ModPackDropHandler.Attach(this);
        DataContext = State;
        State.PropertyChanged += OnStatePropertyChanged;
        Loaded += async (_, _) =>
        {
            var list = this.FindControl<StellariaList>("VersionList");
            await State.InitializeAsync();
            RebuildDirectoryItems();
            // 版本列表逐行从左羽化入场（与下载页版本列表同一手感）。
            ListReveal.FeatherIn(this, list);
        };
    }

    private void OnStatePropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(LauncherViewModel.KnownDirectories) or nameof(LauncherViewModel.Directory))
            RebuildDirectoryItems();
    }

    private void RebuildDirectoryItems()
    {
        if (this.FindControl<ListBox>("DirectoryList") is not { } list) return;
        var items = State.KnownDirectories
            .Select(path => new DirectoryEntry(AppServices.Instance.GetDirectoryName(path), path,
                PlatformInfo.PathComparer.Equals(path, State.Directory)))
            .ToList();
        list.ItemsSource = items;
        list.SelectedItem = items.FirstOrDefault(i => i.IsCurrent);
    }

    private async void Directory_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is ListBox { SelectedItem: DirectoryEntry entry } && State.CanEdit
            && !PlatformInfo.PathComparer.Equals(entry.Path, State.Directory))
            await State.ChangeDirectoryAsync(entry.Path);
    }

    private async void AddDirectory_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            await AddDirectoryDialog.ShowDialogAsync(this);
            await State.RefreshAsync();
        }
        catch (Exception ex) { State.ReportError($"添加目录失败：{ex.Message}"); }
    }

    private async void RenameDirectory_Click(object? sender, RoutedEventArgs e)
    {
        if ((sender as MenuItem)?.DataContext is not DirectoryEntry entry) return;
        var name = await DirectoryNameDialog.ShowDialogAsync(this, "重命名文件夹", entry.Path,
            AppServices.Instance.GetDirectoryName(entry.Path));
        if (name is null) return;
        try
        {
            await AppServices.Instance.SetDirectoryNameAsync(entry.Path, name);
            await State.RefreshAsync();
        }
        catch (Exception ex) { State.ReportError(ex.Message); }
    }

    private async void RemoveDirectory_Click(object? sender, RoutedEventArgs e)
    {
        if ((sender as MenuItem)?.DataContext is not DirectoryEntry entry) return;
        try
        {
            await AppServices.Instance.RemoveKnownDirectoryAsync(entry.Path);
            await State.RefreshAsync();
        }
        catch (Exception ex) { State.ReportError(ex.Message); }
    }

    private async void ImportPack_Click(object? sender, RoutedEventArgs e)
        => await MrPackFlow.PickAndImportAsync(this);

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
        if (path.Any(control => control is Button or MenuItem) || !path.Any(control => control is global::Stellaria.Controls.Controls.StellariaList)) return;
        if (State.VersionsSelection is not { } item) return;
        State.RequestNavigation("version-detail", item.Id);
        e.Handled = true;
    }
}

/// <summary>左侧文件夹列表的一行：显示名、完整路径、是否为当前目录。</summary>
public sealed record DirectoryEntry(string Name, string Path, bool IsCurrent);
