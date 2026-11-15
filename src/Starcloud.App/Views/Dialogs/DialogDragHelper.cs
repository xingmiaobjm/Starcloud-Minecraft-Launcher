using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;

namespace Starcloud.App.Views.Dialogs;

/// <summary>
/// 无边框窗口拖动：按住指定区域移动窗口。
/// 不依赖平台原生拖动——透明且无装饰的窗口上原生拖动会失败。
/// </summary>
internal static class DialogDragHelper
{
    public static void Attach(Window window, Control handle)
    {
        var active = false;
        PixelPoint startPosition = default;
        PixelPoint startScreen = default;

        handle.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(window).Properties.IsLeftButtonPressed) return;
            active = true;
            startPosition = window.Position;
            startScreen = window.PointToScreen(e.GetPosition(window));
            e.Pointer.Capture(handle);
            e.Handled = true;
        };
        handle.PointerMoved += (_, e) =>
        {
            if (!active) return;
            // 指针相对窗口的坐标会随窗口移动而变化，换算回屏幕坐标后取差才是真实位移。
            var now = window.PointToScreen(e.GetPosition(window));
            window.Position = new PixelPoint(
                startPosition.X + (now.X - startScreen.X),
                startPosition.Y + (now.Y - startScreen.Y));
            e.Handled = true;
        };
        handle.PointerReleased += (_, e) =>
        {
            if (!active) return;
            active = false;
            e.Pointer.Capture(null);
            e.Handled = true;
        };
        handle.PointerCaptureLost += (_, _) => active = false;
    }
}
