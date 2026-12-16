using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Starcloud.App;
using Xunit;

namespace Starcloud.App.Tests;

/// <summary>
/// 回归：Linux Wayland/XWayland 拿不到原生模糊时应回退为不透明主题底，
/// 不能继续用透明窗口（否则只剩一层半透明色板，桌面清晰透出 = 透明的有色玻璃）。
/// </summary>
public sealed class BackdropFallbackTests
{
    [AvaloniaFact]
    public void Missing_native_blur_falls_back_to_opaque_theme_backdrop()
    {
        var window = new MainWindow();
        try
        {
            window.ApplyBackdropSurface(nativeBlur: false);
            var windowBg = Assert.IsAssignableFrom<ISolidColorBrush>(window.Background);
            Assert.Equal(255, windowBg.Color.A);

            var baseLayer = window.FindControl<Border>("BackdropBase")!;
            var baseBg = Assert.IsAssignableFrom<ISolidColorBrush>(baseLayer.Background);
            Assert.Equal(255, baseBg.Color.A);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Native_blur_keeps_window_transparent()
    {
        var window = new MainWindow();
        try
        {
            window.ApplyBackdropSurface(nativeBlur: true);
            var windowBg = Assert.IsAssignableFrom<ISolidColorBrush>(window.Background);
            Assert.Equal(0, windowBg.Color.A);

            var baseLayer = window.FindControl<Border>("BackdropBase")!;
            var baseBg = Assert.IsAssignableFrom<ISolidColorBrush>(baseLayer.Background);
            Assert.Equal(0, baseBg.Color.A);
        }
        finally { window.Close(); }
    }
}
