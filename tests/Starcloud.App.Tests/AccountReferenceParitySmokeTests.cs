using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Starcloud.App.Services;
using Starcloud.App.Ui.Controls;
using Starcloud.App.ViewModels;
using Starcloud.App.Views;
using Starcloud.App.Views.Controls;
using Starcloud.Core.Services;
using Stellaria.Controls.Controls;
using Xunit;

namespace Starcloud.App.Tests;

public sealed class AccountReferenceParitySmokeTests
{
    [AvaloniaFact]
    public async Task Overview_uses_shared_session_and_counts_persisted_game_accounts()
    {
        await AppServices.InitializeAsync();
        var page = new AccountsPage();
        var model = Assert.IsType<StarcloudAccountWorkspaceViewModel>(page.DataContext);
        try
        {
            await page.RefreshAsync();
            Dispatcher.UIThread.RunJobs();
            var services = AppServices.Instance;
            Assert.False(model.HasError);
            Assert.Equal(services.Accounts.Accounts.Count, model.Rows.Count);
            Assert.Equal($"{model.Rows.Count} 个账户", model.AccountCountText);
            Assert.Equal(services.StarcloudId.IsLoggedIn, model.IsStarcloudLoggedIn);
            Assert.Equal(services.StarcloudId.Current?.DisplayName ?? "", model.StarcloudName);
            Assert.Equal(services.StarcloudId.Current?.UserId ?? "", model.StarcloudUserId);
            Assert.Equal(!services.StarcloudId.IsLoggedIn, page.FindControl<Grid>("ScLoginPanel")!.IsVisible);
            Assert.Equal(services.StarcloudId.IsLoggedIn, page.FindControl<StackPanel>("ScUserPanel")!.IsVisible);
        }
        finally { model.Dispose(); }
    }

    [AvaloniaFact]
    public void Add_page_validates_missing_credentials_without_starting_authentication()
    {
        var page = new AccountAddPage("external");
        var window = new Window { Width = 1200, Height = 900, Content = page };
        try
        {
            window.Show();
            window.UpdateLayout();
            Assert.True(page.FindControl<Border>("ExternalPanel")!.IsVisible);
            Assert.False(page.FindControl<Border>("MsPanel")!.IsVisible);
            // 页面内不再有错误横幅：校验失败统一走左上角 Toast。
            Assert.Null(page.FindControl<Border>("ErrorPanel"));
            page.FindControl<Button>("ExtLoginBtn")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(ToastKind.Error, Toast.LastKind);
            Assert.Contains("请填写", Toast.LastMessage);
            Assert.True(page.FindControl<Button>("ExtLoginBtn")!.IsEnabled);
            page.FindControl<ListBox>("KindList")!.SelectedIndex = 2;
            page.FindControl<Button>("OfflineAddBtn")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Contains("3–16", Toast.LastMessage);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Detail_keeps_default_skin_preview_separate_from_local_application()
    {
        await AppServices.InitializeAsync();
        Assert.StartsWith(TestAppBuilder.TestRoot, LauncherPaths.DataDir);
        var name = "acct" + Guid.NewGuid().ToString("N")[..8];
        var account = await StarcloudAccountWorkspaceViewModel.AddOfflineAsync(name);
        var page = new AccountDetailPage(account.Uuid);
        var window = new Window { Width = 1200, Height = 900, Content = page };
        try
        {
            window.Show();
            await WaitForAsync(() => page.FindControl<Skin3DView>("PlayerPreview")?.Skin is not null);
            // 页面内不再有错误横幅（错误统一走 Toast），这里守住「横幅不得回归」。
            Assert.Null(page.FindControl<Border>("ErrorPanel"));
            // 「我的皮肤」卡片必须接受文件拖入（PNG 导入）。
            Assert.True(DragDrop.GetAllowDrop(page.FindControl<Border>("MySkinDropZone")!));
            var defaults = page.FindControl<ListBox>("DefaultSkinList")!;
            Assert.Equal(9, defaults.ItemCount);
            Assert.Null(account.SkinId);
            defaults.SelectedIndex = 1;
            await WaitForAsync(() => page.FindControl<TextBlock>("SkinNameText")!.Text == "Alex");
            Assert.Null(account.SkinId);
            page.FindControl<Button>("ApplyBtn")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitForAsync(() => account.SkinId is not null && page.FindControl<StackPanel>("SkinActions")!.IsEnabled);
            Assert.Equal("Alex", new SkinLibraryService().Find(account.SkinId!)!.Name);
            Assert.Equal("slim", account.SkinModel);
            // 默认皮肤只作为账户皮肤的载体存在，不得混进「我的皮肤」列表。
            var skinList = page.FindControl<ListBox>("SkinList")!;
            Assert.DoesNotContain(skinList.ItemsSource!.Cast<object>(), o => o.ToString()?.Contains("Alex") == true);
            Assert.Null(skinList.SelectedItem);
            Assert.Equal(1, defaults.SelectedIndex);   // 仍是 Alex
            // 已选中（默认皮肤 Alex）的卡片不显示跟手光斑，未选中的仍有光斑。
            window.UpdateLayout();
            var selectedItem = (ListBoxItem)defaults.ContainerFromIndex(defaults.SelectedIndex)!;
            Assert.False(selectedItem.GetVisualDescendants().OfType<HoverSurface>().Single().IsVisible);
            var idleItem = (ListBoxItem)defaults.ContainerFromIndex(0)!;
            Assert.True(idleItem.GetVisualDescendants().OfType<HoverSurface>().Single().IsVisible);
            // 选中切换动效：选中卡片显示标志条与光晕，未选中的收缩到 8px 且透明（等过渡跑完再看终态）。
            await Task.Delay(400);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.Equal(34d, Bar(selectedItem).Width);
            Assert.Equal(1d, Bar(selectedItem).Opacity);
            Assert.Equal(8d, Bar(idleItem).Width);
            Assert.Equal(0d, Bar(idleItem).Opacity);
            Assert.Equal(2, Glows(selectedItem).Count);
            Assert.All(Glows(selectedItem), g => Assert.Equal(1d, g.Opacity));
            Assert.All(Glows(idleItem), g => Assert.Equal(0d, g.Opacity));
        }
        finally
        {
            window.Close();
            await StarcloudAccountWorkspaceViewModel.RemoveAsync(account.Uuid);
        }
    }

    private static Border Bar(Avalonia.Visual item) =>
        item.GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("selBar"));

    private static List<Border> Glows(Avalonia.Visual item) =>
        [.. item.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("selGlow"))];

    private static async Task WaitForAsync(Func<bool> condition)
    {
        var timeout = DateTime.UtcNow.AddSeconds(15);
        while (!condition() && DateTime.UtcNow < timeout)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(20);
        }
        Assert.True(condition(), "Account page did not complete its local operation.");
    }
}
