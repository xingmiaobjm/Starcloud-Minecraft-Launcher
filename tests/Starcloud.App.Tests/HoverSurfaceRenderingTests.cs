using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using SkiaSharp;
using global::Stellaria.Controls.Controls;
using Xunit;

namespace Starcloud.App.Tests;

public sealed class HoverSurfaceRenderingTests
{
    [AvaloniaFact]
    public void Pointer_light_is_clipped_under_content_and_tracks_the_source()
    {
        using var scene = new Scene();
        scene.Window.MouseMove(new Point(29, 24));
        using (var image = Capture(scene.Surface))
        {
            Assert.True(image.GetPixel(9, 4).Red < 245);
            Assert.Equal(0, image.GetPixel(39, 39).Alpha);
            Assert.Equal(SKColors.Lime, image.GetPixel(20, 20));
        }
        scene.Window.MouseMove(new Point(54, 52));
        using var moved = Capture(scene.Surface);
        Assert.True(moved.GetPixel(34, 32).Red < 245);
        Assert.Equal(SKColors.White, moved.GetPixel(9, 4));
    }

    [AvaloniaFact]
    public void Intensity_changes_the_live_light_without_dimming_content()
    {
        using var scene = new Scene();
        scene.Window.MouseMove(new Point(25, 40));
        using var full = Capture(scene.Surface);
        scene.Surface.GlowIntensity = .65;
        using var soft = Capture(scene.Surface);
        Assert.True(soft.GetPixel(5, 20).Red > full.GetPixel(5, 20).Red);
        Assert.True(soft.GetPixel(5, 20).Red < 255);
        Assert.Equal(SKColors.Lime, soft.GetPixel(20, 20));
        scene.Surface.GlowIntensity = 0;
        using var off = Capture(scene.Surface);
        Assert.Equal(SKColors.White, off.GetPixel(5, 20));
    }

    [AvaloniaFact]
    public void Exit_disable_and_detach_clear_light_and_reattach_restores_tracking()
    {
        using var scene = new Scene();
        scene.Window.MouseMove(new Point(25, 40));
        scene.Window.MouseMove(new Point(130, 70));
        using (var image = Capture(scene.Surface)) Assert.Equal(SKColors.White, image.GetPixel(5, 20));
        scene.Window.MouseMove(new Point(25, 40));
        scene.Source.IsEnabled = false;
        using (var image = Capture(scene.Surface)) Assert.Equal(SKColors.White, image.GetPixel(5, 20));
        scene.Source.IsEnabled = true;
        HoverSurface.SetIsGlowEnabled(scene.Source, false);
        using (var image = Capture(scene.Surface)) Assert.Equal(SKColors.White, image.GetPixel(5, 20));
        HoverSurface.SetIsGlowEnabled(scene.Source, true);
        scene.Source.Child = null;
        scene.Window.MouseMove(new Point(50, 30));
        scene.Source.Child = scene.Surface;
        scene.Window.UpdateLayout();
        using (var image = Capture(scene.Surface)) Assert.Equal(SKColors.White, image.GetPixel(5, 20));
        scene.Window.MouseMove(new Point(25, 40));
        using (var image = Capture(scene.Surface)) Assert.True(image.GetPixel(5, 20).Red < 245);
    }

    [AvaloniaFact]
    public void Replacing_pointer_source_unsubscribes_the_old_source_and_dark_theme_uses_white()
    {
        using var scene = new Scene();
        var replacement = new Border { Background = Brushes.Transparent, Width = 20, Height = 20 };
        Canvas.SetLeft(replacement, 110);
        scene.Canvas.Children.Add(replacement);
        scene.Surface.PointerSource = replacement;
        scene.Window.UpdateLayout();
        scene.Window.MouseMove(new Point(25, 40));
        using (var image = Capture(scene.Surface)) Assert.Equal(SKColors.White, image.GetPixel(5, 20));
        scene.Window.RequestedThemeVariant = ThemeVariant.Dark;
        scene.Surface.Background = Brushes.Black;
        scene.Window.MouseMove(new Point(115, 10));
        using var dark = Capture(scene.Surface);
        Assert.True(dark.GetPixel(35, 5).Red > 5);
        Assert.Equal(SKColors.Lime, dark.GetPixel(20, 20));
    }

    private static SKBitmap Capture(Control control)
    {
        using var bitmap = new RenderTargetBitmap(new PixelSize(40, 40));
        bitmap.Render(control);
        using var stream = new MemoryStream();
        bitmap.Save(stream);
        return SKBitmap.Decode(stream.ToArray());
    }

    private sealed class Scene : IDisposable
    {
        public HoverSurface Surface { get; } = new()
        {
            Width = 40, Height = 40, CornerRadius = new CornerRadius(8), Background = Brushes.White,
            Child = new Border { Width = 8, Height = 8, Background = Brushes.Lime },
        };
        public Border Source { get; } = new() { Width = 80, Height = 80, Background = Brushes.Transparent };
        public Canvas Canvas { get; } = new();
        public Window Window { get; }

        public Scene()
        {
            HoverSurface.SetUseTransitions(Source, false);
            Source.Child = Surface;
            Surface.PointerSource = Source;
            Canvas.Children.Add(Source);
            Window = new Window { Width = 150, Height = 90, Content = Canvas, RequestedThemeVariant = ThemeVariant.Light };
            Window.Show();
            Window.UpdateLayout();
        }

        public void Dispose() => Window.Close();
    }
}
