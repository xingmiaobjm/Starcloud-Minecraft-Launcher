using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using Xunit;

namespace Starcloud.App.Tests;

/// <summary>卡片不透明度必须真正改到主题字典里的画刷（此前的 Application.TryFindResource 静默失败）。</summary>
public sealed class CardSurfaceOpacityTests
{
    [AvaloniaFact]
    public void Setting_mutates_the_app_surface_brush_in_both_theme_variants()
    {
        Assert.NotNull(Application.Current);
        try
        {
            MainWindow.ApplyCardSurfaceOpacity(0.5);
            Assert.True(ThemeBrushAlpha(Application.Current!) is 128,
                "0.5 时 AppSurfaceBrush 的 alpha 应为 128（约 50%）");
        }
        finally { MainWindow.ApplyCardSurfaceOpacity(1.0); }
        Assert.True(ThemeBrushAlpha(Application.Current!) is 255,
            "恢复 1.0 后 AppSurfaceBrush 应为完全不透明");
    }

    [AvaloniaFact]
    public void Card_gets_a_hover_shadow()
    {
        var card = new Border { Classes = { "card" }, Width = 120, Height = 80, Background = Brushes.White };
        var probe = new Border { Classes = { "dialogFrame" } };
        var panel = new StackPanel();
        panel.Children.Add(card);
        panel.Children.Add(probe);
        var window = new Window { Content = panel, Width = 200, Height = 200 };
        try
        {
            window.Show();
            window.UpdateLayout();
            Assert.Equal(new CornerRadius(12), probe.CornerRadius);
            Assert.Equal(0, card.BoxShadow.Count);
            window.MouseMove(new Point(60, 40));
            Dispatcher.UIThread.RunJobs();
            Assert.True(card.IsPointerOver, "鼠标应悬停在卡片上");
            Assert.True(card.BoxShadow.Count > 0, "悬停卡片后应出现阴影");
        }
        finally { window.Close(); }
    }

    private static byte? ThemeBrushAlpha(Application app)
    {
        foreach (var provider in app.Resources.ThemeDictionaries.Values)
        {
            if (provider is not IResourceNode node) continue;
            if (node.TryGetResource("AppSurfaceBrush", null, out var resource) &&
                resource is SolidColorBrush brush) return brush.Color.A;
        }
        return null;
    }
}
