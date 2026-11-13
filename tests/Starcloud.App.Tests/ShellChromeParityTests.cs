using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Starcloud.App;
using Xunit;

namespace Starcloud.App.Tests;

public sealed class ShellChromeParityTests
{
    [AvaloniaFact]
    public void Titlebar_double_click_keeps_fixed_layout_and_caption_minimize_still_works()
    {
        var window = new MainWindow();
        try
        {
            window.Show();
            window.UpdateLayout();
            var bounds = window.ClientSize;
            Assert.False(window.CanResize);
            Assert.False(window.CanMaximize);
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(),
                button => (ToolTip.GetTip(button) as string)?.Contains("最大化") == true);
            window.MouseDown(new Point(600, 24), MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(new Point(600, 24), MouseButton.Left, RawInputModifiers.None);
            window.MouseDown(new Point(600, 24), MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(new Point(600, 24), MouseButton.Left, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(WindowState.Normal, window.WindowState);
            Assert.Equal(bounds, window.ClientSize);

            var minimize = window.FindControl<Button>("MinimizeButton")!;
            var point = minimize.TranslatePoint(new Point(minimize.Bounds.Width / 2, 24), window)!.Value;
            window.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
            Assert.Equal(WindowState.Minimized, window.WindowState);
        }
        finally { window.Close(); }
    }
}
