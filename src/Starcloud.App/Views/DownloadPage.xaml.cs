using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Starcloud.App.Services;
using Starcloud.App.Shell;
using Starcloud.App.ViewModels;
using Starcloud.App.Views.Shared;
using Stellaria.Controls.Animations;
using Stellaria.Controls.Controls;

namespace Starcloud.App.Views;

public partial class DownloadPage : UserControl
{
    public DownloadBrowserViewModel Browser { get; } = new();

    private bool _loadedOnce;

    public DownloadPage()
    {
        AvaloniaXamlLoader.Load(this);
        DataContext = Browser;
        this.FindControl<StackPanel>("CategoryPanel")?.Children.OfType<Button>().FirstOrDefault()?.Classes.Add("active");
        AttachedToVisualTree += OnAttached;
        DetachedFromVisualTree += (_, _) => Browser.CancelSearch();
    }

    /// <summary>
    /// 列表内容延迟到页面入场动画结束再揭示：
    /// 1) 先让页面过渡首帧绘制（不把取数/建行塞进绘制期）；
    /// 2) 数据在后台线程加载；
    /// 3) 等本次页面入场完成，再把已实例化的行逐条从左往右羽化。
    /// </summary>
    private async void OnAttached(object? sender, Avalonia.VisualTreeAttachmentEventArgs e)
    {
        var gate = PageTransitionAnimator.EntranceTaskFor(this);
        var surface = this.FindControl<Border>("ListSurface");
        if (surface is not null) surface.Opacity = 0;

        // 让过渡首帧先绘制，再开始取数（网络/解析都在 Task.Run 里）。
        await Task.Yield();

        try
        {
            if (!_loadedOnce)
            {
                _loadedOnce = true;
                await Browser.LoadAsync(false);
            }

            await gate;
        }
        catch (Exception ex)
        {
            AppServices.Instance.State.ReportError(ex.Message);
        }
        finally
        {
            if (surface is not null) surface.Opacity = 1;
            RevealRows();
        }
    }

    private void RevealRows()
    {
        foreach (var name in new[] { "VanillaList", "CommunityList" })
        {
            if (this.FindControl<StellariaList>(name) is not { IsVisible: true } list) continue;
            var rows = list.GetRealizedContainers().OfType<Control>().ToList();
            if (rows.Count == 0) continue;

            _ = StellariaAnim.EnterStaggeredAsync(
                rows,
                MotionPresets.ListFeatherLeft.With(duration: TimeSpan.FromMilliseconds(300), distance: 16),
                TimeSpan.FromMilliseconds(20));
        }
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
