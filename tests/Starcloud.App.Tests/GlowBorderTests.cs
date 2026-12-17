using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using SkiaSharp;
using Starcloud.App.ViewModels;
using Starcloud.App.Views.Controls;
using Xunit;

namespace Starcloud.App.Tests;

/// <summary>构建行守卫：跟手光斑边框只在指针附近可见；行首加载器标志能加载出位图。</summary>
public sealed class GlowBorderTests
{
    [AvaloniaFact]
    public void Glow_border_only_lights_near_pointer()
    {
        var host = new Border { Width = 140, Height = 60, Background = Brushes.White, CornerRadius = new CornerRadius(10) };
        var glow = new GlowBorder
        {
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), GlowRadius = 40,
            PointerSource = host, IsHitTestVisible = false,
        };
        var window = new Window { Width = 160, Height = 80, Content = new Grid { Children = { host, glow } } };
        try
        {
            window.Show();
            window.UpdateLayout();
            window.MouseMove(new Point(20, 30));
            window.UpdateLayout();
            using var bitmap = new RenderTargetBitmap(new PixelSize(160, 80));
            bitmap.Render(window);
            using var stream = new MemoryStream();
            bitmap.Save(stream);
            using var image = SKBitmap.Decode(stream.ToArray());
            var near = image.GetPixel(20, 0).Red;    // 指针附近的上边框
            var far = image.GetPixel(130, 0).Red;    // 远端上边框：光斑到不了，必须透明
            Assert.True(near < far, $"near={near} far={far}");
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Build_row_exposes_loader_icon()
    {
        Assert.NotNull(new LoaderBuildRow("forge", "1.0", "稳定版").Icon);
    }
}
