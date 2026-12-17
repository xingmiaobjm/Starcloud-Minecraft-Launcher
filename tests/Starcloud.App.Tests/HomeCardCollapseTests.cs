// 主页卡片折叠的层级守卫。
//
// 真踩过的坑：账户卡折叠到 88 高时，模式条宿主（52）与账户区没有一起收起，
// 内容总高超过卡片，启动按钮被顶到卡片外面。这里钉住折叠/展开两侧的可见性与对齐。

using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Starcloud.App.Services;
using Starcloud.App.ViewModels;
using Starcloud.App.Views;
using Xunit;

namespace Starcloud.App.Tests;

public sealed class HomeCardCollapseTests
{
    [AvaloniaFact]
    public async Task 账户卡折叠后只留启动按钮_展开后恢复对齐()
    {
        await AppServices.InitializeAsync();
        var page = new HomePage();
        var window = new Window { Width = 1280, Height = 720, Content = page };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        var card = page.FindControl<Border>("AccountCard")!;
        var modeHost = page.FindControl<Border>("AccountModeBarHost")!;
        var accountArea = page.FindControl<Grid>("AccountArea")!;
        var toggle = page.GetVisualDescendants().OfType<Button>()
            .First(button => AutomationProperties.GetName(button) == "收起或展开账户卡片");

        // 折叠：模式条整块（含 52 的宿主高度）与账户区都要收起，否则内容高于 88。
        toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        Assert.False(modeHost.IsVisible);
        Assert.False(accountArea.IsVisible);
        Assert.Equal(HorizontalAlignment.Right, card.HorizontalAlignment);
        Assert.Equal(VerticalAlignment.Bottom, card.VerticalAlignment);

        // 展开：先锚定在折叠卡所在的右下角，从那里向外长；动画结束后再交还给网格。
        toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        Assert.True(modeHost.IsVisible);
        Assert.True(accountArea.IsVisible);
        Assert.Equal(HorizontalAlignment.Right, card.HorizontalAlignment);
        Assert.Equal(VerticalAlignment.Bottom, card.VerticalAlignment);

        for (var i = 0; i < 40 && card.HorizontalAlignment != HorizontalAlignment.Stretch; i++)
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
            window.CaptureRenderedFrame();
            Thread.Sleep(10);
        }

        Assert.Equal(HorizontalAlignment.Stretch, card.HorizontalAlignment);
        Assert.Equal(VerticalAlignment.Stretch, card.VerticalAlignment);

        window.Close();
    }

    [AvaloniaFact]
    public async Task 折叠状态下开始启动_卡片自动展开并切到启动中视图()
    {
        await AppServices.InitializeAsync();
        var state = LauncherUi.State;
        var page = new HomePage();
        var window = new Window { Width = 1280, Height = 720, Content = page };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        var modeHost = page.FindControl<Border>("AccountModeBarHost")!;
        var content = page.FindControl<Grid>("AccountContent")!;
        var launching = page.FindControl<Grid>("LaunchingPanel")!;
        var toggle = page.GetVisualDescendants().OfType<Button>()
            .First(button => AutomationProperties.GetName(button) == "收起或展开账户卡片");

        toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.False(modeHost.IsVisible);

        var launchingProperty = typeof(LauncherViewModel).GetProperty(nameof(LauncherViewModel.IsLaunching))!;
        try
        {
            launchingProperty.SetValue(state, true);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            // 折叠条放不下启动中卡片：自动展开，内容区隐藏、启动中视图显示。
            Assert.True(modeHost.IsVisible);
            Assert.False(content.IsVisible);
            Assert.True(launching.IsVisible);
        }
        finally
        {
            launchingProperty.SetValue(state, false);
            Dispatcher.UIThread.RunJobs();
        }

        window.UpdateLayout();
        Assert.True(content.IsVisible);
        Assert.False(launching.IsVisible);

        window.Close();
    }
}
