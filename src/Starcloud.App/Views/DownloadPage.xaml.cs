using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Starcloud.App.ViewModels;
using Starcloud.App.Views.Shared;

namespace Starcloud.App.Views;

public partial class DownloadPage : UserControl
{
    public DownloadBrowserViewModel Browser { get; } = new();

    public DownloadPage()
    {
        AvaloniaXamlLoader.Load(this);
        DataContext = Browser;
        this.FindControl<StackPanel>("CategoryPanel")?.Children.OfType<Button>().FirstOrDefault()?.Classes.Add("active");
        AttachedToVisualTree += async (_, _) => await Browser.LoadAsync(false);
        DetachedFromVisualTree += (_, _) => Browser.CancelSearch();
    }

    private async void Category_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string category } button)
        {
            if (this.FindControl<StackPanel>("CategoryPanel") is { } panel)
                foreach (var item in panel.Children.OfType<Button>()) item.Classes.Remove("active");
            button.Classes.Add("active");
            await Browser.ChangeCategoryAsync(category);
        }
    }
    private async void Refresh_Click(object? sender, RoutedEventArgs e) => await Browser.LoadAsync(true);
    private async void Search_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { e.Handled = true; await Browser.LoadAsync(false); }
    }
    private async void Entry_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: DownloadEntry entry }) await Browser.ActivateAsync(entry, TopLevel.GetTopLevel(this));
    }
    private async void LatestRelease_Click(object? sender, RoutedEventArgs e) => await Browser.ActivateLatestAsync(false, TopLevel.GetTopLevel(this));
    private async void LatestSnapshot_Click(object? sender, RoutedEventArgs e) => await Browser.ActivateLatestAsync(true, TopLevel.GetTopLevel(this));
    private void CancelInstall_Click(object? sender, RoutedEventArgs e) => Browser.CancelInstall();
    private async void Import_Click(object? sender, RoutedEventArgs e) => await MrPackFlow.PickAndImportAsync(this);
    private async void More_Click(object? sender, RoutedEventArgs e) => await Browser.LoadMoreAsync();
    private async void Reset_Click(object? sender, RoutedEventArgs e)
    {
        Browser.Query = ""; Browser.GameVersion = ""; Browser.LoaderIndex = 0;
        Browser.SortIndex = 0; Browser.CommunityCategoryIndex = 0;
        await Browser.LoadAsync(false);
    }
}
