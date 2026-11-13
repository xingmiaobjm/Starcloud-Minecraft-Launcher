using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Starcloud.App.Services;
using Starcloud.App.Views;
using Starcloud.App.Views.Controls;
using Xunit;

namespace Starcloud.App.Tests;

public sealed class VersionsPageInteractionTests
{
    [AvaloniaFact]
    public async Task Row_click_and_keyboard_open_details_without_action_buttons_or_selection_changes_navigating()
    {
        await AppServices.InitializeAsync();
        var state = AppServices.Instance.State;
        var page = new VersionsPage();
        var window = new Window { Width = 1280, Height = 800, Content = page };
        var requests = new List<(string Route, string? Context)>();
        void Navigate(string route, string? context) => requests.Add((route, context));
        state.NavigationRequested += Navigate;
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var row = Assert.Single(page.GetVisualDescendants().OfType<LocalVersionRow>());
            var item = Assert.IsType<Starcloud.App.ViewModels.LocalVersionItem>(row.DataContext);
            state.VersionsSelection = null;
            state.VersionsSelection = item;
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(requests);

            Click(window, row, new Point(70, row.Bounds.Height / 2), MouseButton.Left);
            Assert.Equal(new[] { ("version-detail", (string?)item.Id) }, requests);
            requests.Clear();

            var more = row.FindControl<Button>("MoreAction")!;
            Click(window, more, new Point(more.Bounds.Width / 2, more.Bounds.Height / 2), MouseButton.Left);
            Assert.True(row.ContextMenu!.IsOpen);
            Assert.Empty(requests);
            row.ContextMenu.Close();

            Click(window, row, new Point(70, row.Bounds.Height / 2), MouseButton.Right);
            Assert.Empty(requests);
            row.ContextMenu.Close();

            var container = row.GetVisualAncestors().OfType<ListBoxItem>().First();
            Dispatcher.UIThread.RunJobs();
            Assert.True(container.Focus());
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Assert.Equal(new[] { ("version-detail", (string?)item.Id) }, requests);
            requests.Clear();

            more.Focus();
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Assert.Empty(requests);
            row.ContextMenu.Close();
        }
        finally
        {
            state.NavigationRequested -= Navigate;
            window.Close();
        }
    }

    private static void Click(Window window, Control target, Point offset, MouseButton button)
    {
        var point = target.TranslatePoint(offset, window)!.Value;
        window.MouseDown(point, button, RawInputModifiers.None);
        window.MouseUp(point, button, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
    }
}
