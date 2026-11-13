using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Starcloud.App;
using Xunit;

namespace Starcloud.App.Tests;

public sealed class ShellNavigationParityTests
{
    [AvaloniaFact]
    public void Navigation_expands_over_content_and_collapses_after_page_selection()
    {
        var window = new MainWindow();
        try
        {
            window.Show();
            window.UpdateLayout();
            var host = window.FindControl<ContentControl>("PageHost")!;
            var contentWidth = host.Bounds.Width;
            var pane = window.FindControl<Grid>("NavigationPane")!;
            var toggle = window.FindControl<Button>("NavigationToggle")!;
            Assert.False(window.IsNavigationPaneOpen);
            Assert.Equal(48, pane.Width);
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            // 宽度走 0.25s 过渡且无头时钟不走：清掉过渡直接断言终值（本地值即目标值）。
            pane.Transitions?.Clear();
            Assert.True(window.IsNavigationPaneOpen);
            Assert.Equal(232, pane.Width);
            Assert.True(window.FindControl<Border>("NavigationDismissLayer")!.IsVisible);
            Assert.Equal(contentWidth, host.Bounds.Width);
            Assert.Contains(pane.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "首页" && t.IsVisible);
            window.NavigateToPage("Versions");
            pane.Transitions?.Clear();
            Assert.False(window.IsNavigationPaneOpen);
            Assert.Equal(48, pane.Width);
            Assert.False(window.FindControl<Border>("NavigationDismissLayer")!.IsVisible);
            Assert.Equal("Versions", window.CurrentPage);
        }
        finally { window.Close(); }
    }
}
