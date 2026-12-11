// 提示条是跨页面的框架级反馈：以独立的非模态窗口浮在主窗口之上，不参与页面布局。
// 这里钉两条最关键的契约：真的开出了窗口且不抢焦点；空文案不产生任何窗口。

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Starcloud.App.Ui.Controls;
using Xunit;

namespace Starcloud.App.Tests;

public sealed class ToastTests
{
    [AvaloniaFact]
    public void 提示条以非模态窗口弹出()
    {
        var page = new TextBlock { Text = "content" };
        var window = new Window { Width = 420, Height = 300, Content = page };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        Toast.Show(page, "已登录 Starcloud ID：alice", ToastKind.Success);
        Dispatcher.UIThread.RunJobs();

        var toast = Assert.Single(ToastWindow.Live);
        Assert.False(toast.ShowActivated);   // 非模态：不抢主窗口焦点
        Assert.False(toast.ShowInTaskbar);
        var frame = Assert.IsType<Border>(toast.Content);
        var card = Assert.IsType<Border>(frame.Child);
        var text = Assert.IsType<TextBlock>(((Grid)card.Child!).Children[1]);
        Assert.Contains("alice", text.Text);

        toast.Close();
        window.Close();
    }

    [AvaloniaFact]
    public void 空文案不弹提示条()
    {
        var page = new TextBlock { Text = "content" };
        var window = new Window { Width = 420, Height = 300, Content = page };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        Toast.Show(page, "   ");
        Dispatcher.UIThread.RunJobs();

        Assert.Empty(ToastWindow.Live);
        window.Close();
    }
}
