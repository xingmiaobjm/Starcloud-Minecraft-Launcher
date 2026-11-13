using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Starcloud.App.Views;
using Xunit;

namespace Starcloud.App.Tests;

public sealed class FriendsPageReferenceSmokeTests
{
    [AvaloniaFact]
    public void Production_page_loads_both_tabs_and_the_signed_out_gate()
    {
        var page = new FriendsPage();
        Dispatcher.UIThread.RunJobs();
        Assert.IsType<FriendsPageWorkspace>(page.DataContext);
        var tabs = page.FindControl<TabControl>("SectionSelector")!;
        Assert.Equal(2, tabs.ItemCount);
        var friendsHeader = Assert.IsType<TextBlock>(page.FindControl<TabItem>("FriendsTab")!.Header);
        var multiplayerHeader = Assert.IsType<TextBlock>(page.FindControl<TabItem>("MultiplayerTab")!.Header);
        Assert.Equal("好友", friendsHeader.Text);
        Assert.Equal(14, friendsHeader.FontSize);
        Assert.Equal("联机", multiplayerHeader.Text);
        Assert.Equal(14, multiplayerHeader.FontSize);
        Assert.True(page.FindControl<Border>("SignedOutCard")!.IsVisible);
        Assert.False(page.FindControl<Grid>("ChatRoot")!.IsVisible);
        Assert.False(page.FindControl<Grid>("AddFriendPanel")!.IsVisible);
        Assert.False(page.FindControl<Grid>("RequestsPanel")!.IsVisible);
        tabs.SelectedIndex = 1;
        Assert.Equal(1, tabs.SelectedIndex);
    }
}
