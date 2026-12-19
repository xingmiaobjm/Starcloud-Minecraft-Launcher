// 提示条是外壳级反馈：由主窗口外壳里的 ToastHost 承载（浮在页面之上、不参与页面布局），
// 调用方只传文案与「正常/错误」。这里钉三条契约：挂在外壳宿主里、两种类型色条不同、
// 空文案不产生提示条。

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using Starcloud.App.Views.Controls;
using Xunit;

namespace Starcloud.App.Tests;

public sealed class ToastTests
{
    [AvaloniaFact]
    public void 提示条挂在外壳宿主里并按类型着色()
    {
        var host = new ToastHost();
        var window = new Window { Width = 420, Height = 300, Content = host };
        window.Show();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        Toast.Show("已登录 Starcloud ID：alice");
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(ToastKind.Normal, Toast.LastKind);
        var card = Assert.IsType<Border>(Assert.Single(host.Children));
        Assert.Equal("已登录 Starcloud ID：alice", CardText(card));
        Assert.Equal(Color.Parse("#FFB900"), CardBarColor(card));

        Toast.Show("启动失败：缺少 Java", ToastKind.Error);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(ToastKind.Error, Toast.LastKind);
        Assert.Equal(2, host.Children.Count);
        var errorCard = Assert.IsType<Border>(host.Children[1]);
        Assert.Equal("启动失败：缺少 Java", CardText(errorCard));
        Assert.Equal(Color.Parse("#D92D20"), CardBarColor(errorCard));

        window.Close();
    }

    [AvaloniaFact]
    public void 空文案不弹提示条()
    {
        var host = new ToastHost();
        var window = new Window { Width = 420, Height = 300, Content = host };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        Toast.Show("   ");
        Dispatcher.UIThread.RunJobs();

        Assert.Empty(host.Children);
        window.Close();
    }

    private static string? CardText(Border card) =>
        Assert.IsType<TextBlock>(Assert.IsType<Grid>(card.Child!).Children[1]).Text;

    private static Color CardBarColor(Border card) =>
        Assert.IsType<SolidColorBrush>(Assert.IsType<Border>(Assert.IsType<Grid>(card.Child!).Children[0]).Background).Color;
}
