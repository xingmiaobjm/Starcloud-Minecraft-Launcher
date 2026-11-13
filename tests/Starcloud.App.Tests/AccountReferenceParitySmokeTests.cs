using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Starcloud.App.Services;
using Starcloud.App.ViewModels;
using Starcloud.App.Views;
using Starcloud.Core.Services;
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
        Assert.True(page.FindControl<Border>("ExternalPanel")!.IsVisible);
        Assert.False(page.FindControl<Border>("MsPanel")!.IsVisible);
        page.FindControl<Button>("ExtLoginBtn")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True(page.FindControl<Border>("ErrorPanel")!.IsVisible);
        Assert.Contains("请填写", page.FindControl<TextBlock>("ErrorText")!.Text);
        Assert.True(page.FindControl<Button>("ExtLoginBtn")!.IsEnabled);
        page.FindControl<ListBox>("KindList")!.SelectedIndex = 2;
        page.FindControl<Button>("OfflineAddBtn")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Contains("3–16", page.FindControl<TextBlock>("ErrorText")!.Text);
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
            await WaitForAsync(() => page.FindControl<Image>("PlayerPreview")!.Source is not null);
            Assert.False(page.FindControl<Border>("ErrorPanel")!.IsVisible);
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
            Assert.NotNull(page.FindControl<ListBox>("SkinList")!.SelectedItem);
            Assert.Null(defaults.SelectedItem);
        }
        finally
        {
            window.Close();
            await StarcloudAccountWorkspaceViewModel.RemoveAsync(account.Uuid);
        }
    }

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
