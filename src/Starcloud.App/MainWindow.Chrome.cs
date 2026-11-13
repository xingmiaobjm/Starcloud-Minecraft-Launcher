using Avalonia;

namespace Starcloud.App;

public partial class MainWindow
{
    private void ApplyInitialWindowBounds()
    {
        var screen = Screens.ScreenFromWindow(this);
        if (screen is null) return;

        var scale = RenderScaling;
        var work = screen.WorkingArea;
        // WinUI sizes the entire native window to 1280×800 DIP, then fits it to 92%
        // of the work area. Avalonia Width/Height describe the client area instead.
        var fit = Math.Min(1, Math.Min(work.Width * .92 / (1280 * scale), work.Height * .92 / (800 * scale)));
        var outerWidth = (int)(1280 * scale * fit);
        var outerHeight = (int)(800 * scale * fit);
        var frame = FrameSize ?? ClientSize;
        var frameWidth = Math.Max(0, frame.Width - ClientSize.Width);
        var frameHeight = Math.Max(0, frame.Height - ClientSize.Height);
        var clientWidth = Math.Max(1, outerWidth / scale - frameWidth);
        var clientHeight = Math.Max(1, outerHeight / scale - frameHeight);
        MinWidth = Math.Min(MinWidth, clientWidth);
        MinHeight = Math.Min(MinHeight, clientHeight);
        Width = clientWidth;
        Height = clientHeight;
        Position = new PixelPoint(work.X + Math.Max(0, (work.Width - outerWidth) / 2),
            work.Y + Math.Max(0, (work.Height - outerHeight) / 2));
    }
}
