using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using SkiaSharp;
using global::Stellaria.Controls.Controls;
using Xunit;
using Avalonia.VisualTree;

namespace Starcloud.App.Tests;

public sealed class AcrylicRenderingTests
{
    [AvaloniaFact]
    public void Material_samples_the_correct_background_region_after_moving()
    {
        using var scene = new Scene();
        Assert.Same(scene.Backdrop, AcrylicBorder.GetBackdrop(scene.Surface));
        var material = Assert.Single(scene.Surface.GetVisualChildren());
        Assert.Equal(new Size(60, 60), material.Bounds.Size);
        Assert.Equal(new Point(120, 10), scene.Surface.TranslatePoint(default, scene.Backdrop));
        using (var image = Capture(scene.Surface)) AssertBlue(image.GetPixel(20, 20));
        Canvas.SetLeft(scene.Surface, 10);
        scene.Window.UpdateLayout();
        using (var image = Capture(scene.Surface)) AssertRed(image.GetPixel(20, 20));
    }

    [AvaloniaFact]
    public void Multiple_surfaces_share_the_cache_until_explicit_invalidation()
    {
        using var scene = new Scene();
        using (Capture(scene.Surface)) { }
        var count = scene.Source.Renders;
        using (Capture(scene.Surface)) { }
        using (Capture(scene.OtherSurface)) { }
        Assert.Equal(count, scene.Source.Renders);
        scene.Source.Right = Brushes.Red;
        scene.Backdrop.InvalidateBackdrop();
        using (var image = Capture(scene.Surface)) AssertRed(image.GetPixel(20, 20));
        Assert.Equal(count + 1, scene.Source.Renders);
    }

    [AvaloniaFact]
    public void Tint_and_noise_do_not_cover_the_child_or_leave_gaps_between_tiles()
    {
        using var scene = new Scene();
        scene.Surface.Width = 180;
        Canvas.SetLeft(scene.Surface, 0);
        scene.Surface.Background = Brushes.White;
        scene.Surface.NoiseOpacity = 1;
        scene.Surface.Child = new Border { Background = Brushes.Lime, Width = 12, Height = 12 };
        scene.Window.UpdateLayout();
        using var image = Capture(scene.Surface);
        var green = image.GetPixel(90, 30);
        Assert.True(green.Green > 240 && green.Red < 10 && green.Blue < 10);
        // Every pixel receives the same repeating tile, including the next tile's edge.
        for (var x = 0; x < 64; x++)
        {
            var left = image.GetPixel(x, 5);
            var right = image.GetPixel(x + 64, 5);
            Assert.Equal(left, right);
        }
    }

    [AvaloniaFact]
    public void Missing_backdrop_uses_the_regular_background_and_survives_reattachment()
    {
        using var scene = new Scene();
        AcrylicBorder.SetBackdrop(scene.Surface, null);
        scene.Surface.Background = Brushes.Red;
        using (var image = Capture(scene.Surface)) AssertRed(image.GetPixel(20, 20));
        scene.Canvas.Children.Remove(scene.Surface);
        scene.Canvas.Children.Add(scene.Surface);
        AcrylicBorder.SetBackdrop(scene.Surface, scene.Backdrop);
        scene.Surface.Background = Brushes.Transparent;
        scene.Window.UpdateLayout();
        using (var image = Capture(scene.Surface)) AssertBlue(image.GetPixel(20, 20));
    }

    [AvaloniaFact]
    public void Missing_backdrop_preserves_translucent_alpha()
    {
        using var scene = new Scene();
        AcrylicBorder.SetBackdrop(scene.Surface, null);
        scene.Surface.Background = new SolidColorBrush(Color.FromArgb(128, 255, 0, 0));
        using var image = Capture(scene.Surface);
        Assert.InRange(image.GetPixel(20, 20).Alpha, 127, 129);
    }

    [AvaloniaFact]
    public void Tint_opacity_updates_the_composited_surface_without_weakening_fallback()
    {
        using var scene = new Scene();
        scene.Surface.Background = Brushes.White;
        scene.Surface.TintOpacity = 0.25;
        using (var frame = Frame(scene.Window))
        {
            var color = frame.GetPixel(140, 30);
            Assert.InRange(color.Red, 62, 65);
            Assert.InRange(color.Green, 62, 65);
            Assert.Equal(255, color.Blue);
        }
        scene.Surface.TintOpacity = 0;
        using (var frame = Frame(scene.Window)) AssertBlue(frame.GetPixel(140, 30));
        AcrylicBorder.SetBackdrop(scene.Surface, null);
        using (var frame = Frame(scene.Window)) Assert.Equal(SKColors.White, frame.GetPixel(140, 30));
    }

    [AvaloniaFact]
    public void Blur_blends_the_background_boundary_and_resize_invalidates_it()
    {
        using var scene = new Scene();
        scene.Backdrop.BlurRadius = 30;
        Canvas.SetLeft(scene.Surface, 70);
        scene.Window.UpdateLayout();
        using (var image = Capture(scene.Surface))
        {
            var middle = image.GetPixel(30, 20);
            Assert.True(middle.Red > 30 && middle.Blue > 30, middle.ToString());
        }
        scene.Window.Width = 300;
        scene.Window.UpdateLayout();
        using (var image = Capture(scene.Surface)) AssertRed(image.GetPixel(10, 20));
    }

    [AvaloniaFact]
    public void Compositor_updates_sampling_after_card_or_ancestor_moves()
    {
        using var scene = new Scene();
        using (var first = Frame(scene.Window)) AssertBlue(first.GetPixel(140, 30));
        Canvas.SetLeft(scene.Surface, 10);
        scene.Window.UpdateLayout();
        using (var moved = Frame(scene.Window)) AssertRed(moved.GetPixel(30, 30));
        scene.Canvas.Margin = new Thickness(110, 0, 0, 0);
        scene.Window.UpdateLayout();
        using (var moved = Frame(scene.Window)) AssertBlue(moved.GetPixel(140, 30));
    }

    private static SKBitmap Frame(Window window)
    {
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        using var bitmap = window.CaptureRenderedFrame()!;
        using var stream = new MemoryStream();
        bitmap.Save(stream);
        return SKBitmap.Decode(stream.ToArray());
    }

    private static SKBitmap Capture(Control control)
    {
        using var target = new RenderTargetBitmap(new PixelSize((int)control.Bounds.Width, (int)control.Bounds.Height));
        target.Render(control);
        using var stream = new MemoryStream();
        target.Save(stream);
        return SKBitmap.Decode(stream.ToArray());
    }

    private static void AssertBlue(SKColor color) => Assert.True(color.Blue > 220 && color.Red < 30, color.ToString());
    private static void AssertRed(SKColor color) => Assert.True(color.Red > 220 && color.Blue < 30, color.ToString());

    private sealed class TwoColors : Control
    {
        public int Renders { get; private set; }
        public IBrush Right { get; set; } = Brushes.Blue;
        public override void Render(DrawingContext context)
        {
            Renders++;
            context.DrawRectangle(Brushes.Red, null, new Rect(0, 0, Bounds.Width / 2, Bounds.Height));
            context.DrawRectangle(Right, null, new Rect(Bounds.Width / 2, 0, Bounds.Width / 2, Bounds.Height));
        }
    }

    private sealed class Scene : IDisposable
    {
        public TwoColors Source { get; } = new();
        public AcrylicBackdrop Backdrop { get; }
        public AcrylicBorder Surface { get; } = new() { Width = 60, Height = 60, NoiseOpacity = 0, Background = Brushes.Transparent };
        public AcrylicBorder OtherSurface { get; } = new() { Width = 60, Height = 60, NoiseOpacity = 0, Background = Brushes.Transparent };
        public Canvas Canvas { get; } = new();
        public Window Window { get; }

        public Scene()
        {
            Backdrop = new AcrylicBackdrop { Child = Source, BlurRadius = 0 };
            var root = new Grid { Children = { Backdrop, Canvas } };
            AcrylicBorder.SetBackdrop(root, Backdrop);
            Canvas.SetLeft(Surface, 120);
            Canvas.SetTop(Surface, 10);
            Canvas.Children.Add(Surface);
            Canvas.Children.Add(OtherSurface);
            Window = new Window { Width = 200, Height = 100, Content = root };
            Window.Show();
            Window.UpdateLayout();
        }

        public void Dispose() => Window.Close();
    }
}
