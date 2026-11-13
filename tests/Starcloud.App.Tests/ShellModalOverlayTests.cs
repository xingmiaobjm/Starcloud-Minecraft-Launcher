using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using Starcloud.App;
using Starcloud.App.Views;
using Xunit;

namespace Starcloud.App.Tests;

public sealed class ShellModalOverlayTests
{
    [AvaloniaFact]
    public void Reopening_restores_child_order_and_inherited_or_explicit_context()
    {
        var window = new MainWindow();
        var inherited = new object();
        var replacement = new object();
        var explicitContext = new object();
        var before = new Border();
        var after = new Border();
        var first = new Grid { Children = { new Button() } };
        var second = new Grid { DataContext = explicitContext, Children = { new Button() } };
        var parent = new StackPanel { DataContext = inherited, Children = { before, first, second, after } };
        window.FindControl<ContentControl>("PageHost")!.Content = parent;
        try
        {
            window.Show();
            window.UpdateLayout();
            var host = window.FindControl<ContentControl>("ModalOverlayHost")!;
            Assert.False(first.IsSet(Control.DataContextProperty));
            Assert.True(Show(window, first, () => { }, (Control)first.Children[0]));
            Assert.Same(first, host.Content);
            Assert.Same(inherited, first.DataContext);
            Assert.Same(inherited, ((Control)first.Children[0]).DataContext);
            Hide(window, first);
            Assert.Null(host.Content);
            Assert.False(host.IsVisible);
            Assert.Equal(new Control[] { before, first, second, after }, parent.Children);
            Assert.False(first.IsSet(Control.DataContextProperty));
            parent.DataContext = replacement;
            Assert.Same(replacement, first.DataContext);

            Assert.True(Show(window, second, () => { }, (Control)second.Children[0]));
            Assert.Same(explicitContext, second.DataContext);
            Assert.Same(explicitContext, ((Control)second.Children[0]).DataContext);
            Hide(window, second);
            Assert.True(second.IsSet(Control.DataContextProperty));
            Assert.Same(explicitContext, second.DataContext);
            Assert.Equal(new Control[] { before, first, second, after }, parent.Children);

            Assert.True(Show(window, first, () => { }, (Control)first.Children[0]));
            Assert.Same(replacement, first.DataContext);
            Hide(window, first);
            Assert.Equal(new Control[] { before, first, second, after }, parent.Children);
            Assert.False(first.IsSet(Control.DataContextProperty));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Modal_contains_focus_escape_dismisses_and_restores_previous_focus()
    {
        var window = new MainWindow();
        var outside = new Button { Content = "outside" };
        var initial = new Button { Content = "initial" };
        var last = new Button { Content = "last" };
        var overlay = new StackPanel { Children = { initial, last } };
        var parent = new StackPanel { Children = { outside, overlay } };
        window.FindControl<ContentControl>("PageHost")!.Content = parent;
        try
        {
            window.Show();
            window.UpdateLayout();
            Assert.True(outside.Focus());
            var dismissCount = 0;
            Assert.True(Show(window, overlay, () => { dismissCount++; Hide(window, overlay); }, initial));
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var host = window.FindControl<ContentControl>("ModalOverlayHost")!;
            Assert.Equal(KeyboardNavigationMode.Cycle, KeyboardNavigation.GetTabNavigation(host));
            Assert.Same(initial, window.FocusManager!.GetFocusedElement());
            Assert.True(last.Focus());
            window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
            Dispatcher.UIThread.RunJobs();
            Assert.Same(initial, window.FocusManager!.GetFocusedElement());
            outside.Focus();
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(window.FocusManager!.GetFocusedElement(), new[] { initial, last });
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, dismissCount);
            Assert.Null(host.Content);
            Assert.Same(outside, window.FocusManager!.GetFocusedElement());
            Assert.Same(parent, overlay.Parent);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Occupied_host_rejects_second_overlay_without_mutating_either_overlay()
    {
        var window = new MainWindow();
        var first = new Grid { Children = { new Button() } };
        var second = new Grid { Children = { new Button() } };
        var parent = new StackPanel { Children = { first, second } };
        window.FindControl<ContentControl>("PageHost")!.Content = parent;
        try
        {
            window.Show();
            Assert.True(Show(window, first, () => { }, (Control)first.Children[0]));
            Assert.False(Show(window, second, () => { }, (Control)second.Children[0]));
            var host = window.FindControl<ContentControl>("ModalOverlayHost")!;
            Assert.Same(first, host.Content);
            Assert.Same(parent, second.Parent);
            Assert.Single(parent.Children);
            Hide(window, second);
            Assert.Same(first, host.Content);
            Hide(window, first);
            Assert.Equal(new Control[] { first, second }, parent.Children);
            Assert.True(Show(window, second, () => { }, (Control)second.Children[0]));
            Hide(window, second);
            Assert.Equal(new Control[] { first, second }, parent.Children);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Friends_overlay_keeps_page_styles_and_context_in_shell_host()
    {
        var window = new MainWindow();
        var page = new FriendsPage();
        window.FindControl<ContentControl>("PageHost")!.Content = page;
        var overlay = page.FindControl<Grid>("AddFriendPanel")!;
        var search = page.FindControl<TextBox>("SearchBox")!;
        var hint = overlay.GetLogicalDescendants().OfType<TextBlock>().Single(t => t.Text == "搜索中…");
        var card = overlay.GetLogicalDescendants().OfType<Border>().First(b =>
            b.BorderThickness == new Thickness(1) && b.CornerRadius == new CornerRadius(16));
        var model = page.DataContext;
        try
        {
            window.UpdateLayout();
            var fontSize = hint.FontSize;
            var textWrapping = hint.TextWrapping;
            var borderThickness = card.BorderThickness;
            var cornerRadius = card.CornerRadius;
            overlay.IsVisible = true;
            Assert.True(Show(window, overlay, () => Hide(window, overlay), search));
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.Same(overlay, window.FindControl<ContentControl>("ModalOverlayHost")!.Content);
            Assert.Same(model, search.DataContext);
            Assert.Equal(12, fontSize);
            Assert.Equal(TextWrapping.Wrap, textWrapping);
            Assert.Equal(fontSize, hint.FontSize);
            Assert.Equal(textWrapping, hint.TextWrapping);
            Assert.Equal(new Thickness(1), borderThickness);
            Assert.Equal(new CornerRadius(16), cornerRadius);
            Assert.Equal(borderThickness, card.BorderThickness);
            Assert.Equal(cornerRadius, card.CornerRadius);
            Assert.NotNull(hint.Foreground);
            Hide(window, overlay);
            Assert.Same(model, overlay.DataContext);
        }
        finally { window.Close(); }
    }

    private static bool Show(MainWindow window, Control overlay, Action dismiss, Control initialFocus)
    {
        var method = typeof(MainWindow).GetMethod("TryShowOverlay", BindingFlags.Instance | BindingFlags.NonPublic,
            null, new[] { typeof(Control), typeof(Action), typeof(Control) }, null);
        Assert.NotNull(method);
        return Assert.IsType<bool>(method.Invoke(window, new object[] { overlay, dismiss, initialFocus }));
    }

    private static void Hide(MainWindow window, Control overlay)
    {
        var method = typeof(MainWindow).GetMethod("HideOverlay", BindingFlags.Instance | BindingFlags.NonPublic,
            null, new[] { typeof(Control) }, null);
        Assert.NotNull(method);
        method.Invoke(window, new object[] { overlay });
    }
}
