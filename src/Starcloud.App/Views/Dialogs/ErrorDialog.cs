using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Media;
using Starcloud.App.Ui.Controls;

namespace Starcloud.App.Views.Dialogs;

/// <summary>
/// 统一错误弹窗：展示错误详情，可选「重试」。用于需要用户决策或重试的失败；
/// 普通通知（成功 / 警告 / 不需要重试的错误）走 <see cref="Toast"/> 左上角提示。
/// </summary>
public sealed class ErrorDialog : ThemedDialog
{
    /// <summary>用户是否点了「重试」。</summary>
    public bool RetryRequested { get; private set; }

    /// <summary>在指定窗口上弹出错误详情；返回是否请求重试。</summary>
    public static async Task<bool> ShowAsync(Window? owner, string title, string message, bool allowRetry = true)
    {
        var dialog = new ErrorDialog(title, message, allowRetry);
        await dialog.ShowAsync(owner);
        return dialog.RetryRequested;
    }

    /// <summary>没有页面控件引用时（ViewModel），用主窗口作为 owner。</summary>
    public static async Task<bool> ShowMainAsync(string title, string message, bool allowRetry = true)
    {
        if (Application.Current?.ApplicationLifetime is
            IClassicDesktopStyleApplicationLifetime { MainWindow: { } main })
        {
            return await ShowAsync(main, title, message, allowRetry);
        }
        return false;
    }

    /// <summary>以某个控件所在窗口作为 owner（UserControl 不能直接当 owner）。</summary>
    public static async Task<bool> ShowForAsync(Control anchor, string title, string message, bool allowRetry = true)
        => await ShowAsync(TopLevel.GetTopLevel(anchor) as Window, title, message, allowRetry);

    private ErrorDialog(string title, string message, bool allowRetry)
    {
        Title = title;
        PrimaryButtonText = allowRetry ? "重试" : null;
        CloseButtonText = "关闭";
        DefaultButton = allowRetry ? DialogButton.Primary : DialogButton.Close;
        MinWidth = 460;
        MaxWidth = 640;

        var detail = new TextBox
        {
            Text = message,
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MaxHeight = 280,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            FontSize = 12,
        };
        var panel = new StackPanel
        {
            Spacing = 8,
            Margin = new Thickness(24, 14, 24, 10),
            Children =
            {
                new TextBlock
                {
                    Text = "错误详情",
                    FontSize = 12,
                    Foreground = Application.Current?.FindResource("AppSecondaryTextBrush") as IBrush,
                },
                new ScrollViewer { Content = detail, MaxHeight = 280 },
            },
        };
        Content = panel;
        PrimaryButtonClick += (_, _) => RetryRequested = true;
    }
}
