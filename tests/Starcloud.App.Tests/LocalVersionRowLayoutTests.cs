using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Starcloud.App.ViewModels;
using Starcloud.App.Views.Controls;
using global::Stellaria.Controls.Controls;
using Xunit;

namespace Starcloud.App.Tests;

public sealed class LocalVersionRowLayoutTests
{
    [AvaloniaTheory]
    [InlineData(false, 240)]
    [InlineData(false, 280)]
    [InlineData(false, 320)]
    [InlineData(false, 740)]
    [InlineData(true, 480)]
    [InlineData(true, 1000)]
    public void Resizing_keeps_name_badges_and_actions_inside_the_row(bool detailed, double width)
    {
        var item = new LocalVersionItem("很长的整合包名称 Moon Create Factory", "unused", "neoforge", "release",
            "1.21.1", null, true, 1024, null, true, true, null, null);
        var row = new LocalVersionRow { Detailed = detailed, DataContext = item };
        var window = new Window { Width = 1100, Height = 100, Content = row };
        window.Show();
        try
        {
            // Exercise a live resize, including returning to the original width.
            foreach (var currentWidth in new[] { 1000, width, 1000 })
            {
                row.Width = currentWidth;
                window.UpdateLayout();
                var grid = row.FindControl<Grid>("RowGrid")!;
                var content = row.FindControl<Border>("RowContent")!;
                var glow = row.FindControl<HoverSurface>("VersionRowGlow")!;
                Assert.Equal(new Thickness(detailed ? 12 : 10, 8), content.Padding);
                Assert.Same(row, glow.PointerSource);
                Assert.Equal(row.Bounds.Width, glow.Bounds.Width, 1);
                Assert.Equal(4, glow.Bounds.Y, 1);
                Assert.Equal(row.Bounds.Height - 8, glow.Bounds.Height, 1);
                var name = Assert.Single(grid.Children, child => Grid.GetColumn(child) == 2);
                var badges = row.FindControl<StackPanel>("Badges")!;
                Assert.True(name.Bounds.Width > 0);
                Assert.True(name.Bounds.Right <= badges.Bounds.Left);
                Assert.True(badges.Bounds.Right <= grid.Bounds.Width + 1);
                Assert.All(grid.Children.Where(child => child.IsVisible), child =>
                    Assert.True(child.Bounds.Right <= grid.Bounds.Width + 1, $"Column {Grid.GetColumn(child)} overflows at {currentWidth}."));
                if (currentWidth == 1000)
                    Assert.Equal(detailed ? 300 : 260, name.Bounds.Width, 1);
            }
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Reused_row_reads_flags_from_the_current_item_and_keeps_detailed_actions()
    {
        var item = new LocalVersionItem("1.21.1", "unused", "vanilla", "release",
            "1.21.1", null, false, 1024, null, false, false, null, null);
        var row = new LocalVersionRow { DataContext = item };
        var window = new Window { Width = 740, Height = 100, Content = row };
        window.Show();
        try
        {
            var pin = row.FindControl<TextBlock>("PinMark")!;
            var favorite = row.FindControl<TextBlock>("FavoriteMark")!;
            foreach (var flags in new[] { (false, false), (true, false), (false, true), (true, true), (false, false) })
            {
                row.DataContext = item with { Pinned = flags.Item1, Favorite = flags.Item2 };
                window.UpdateLayout();
                Assert.Equal(flags.Item1, pin.IsEffectivelyVisible);
                Assert.Equal(flags.Item2, favorite.IsEffectivelyVisible);
            }

            row.DataContext = item with { Pinned = true, Favorite = true };
            window.UpdateLayout();
            Assert.True(pin.Bounds.Right <= favorite.Bounds.Left);
            row.Detailed = true;
            window.UpdateLayout();
            Assert.False(pin.IsEffectivelyVisible);
            Assert.False(favorite.IsEffectivelyVisible);
            Assert.Equal(new Thickness(12, 8), row.FindControl<Border>("RowContent")!.Padding);
            Assert.True(row.FindControl<Grid>("VersionMetadata")!.IsEffectivelyVisible);
            Assert.True(row.FindControl<Button>("MoreAction")!.IsEffectivelyVisible);
            Assert.True(row.FindControl<Button>("DeleteAction")!.IsEffectivelyVisible);

            row.Detailed = false;
            window.UpdateLayout();
            Assert.True(pin.IsEffectivelyVisible);
            Assert.True(favorite.IsEffectivelyVisible);
            Assert.Equal(new Thickness(10, 8), row.FindControl<Border>("RowContent")!.Padding);
            Assert.False(row.FindControl<Grid>("VersionMetadata")!.IsEffectivelyVisible);
            Assert.False(row.FindControl<Button>("MoreAction")!.IsEffectivelyVisible);
            Assert.False(row.FindControl<Button>("DeleteAction")!.IsEffectivelyVisible);

            row.DataContext = null;
            window.UpdateLayout();
            Assert.False(pin.IsEffectivelyVisible);
            Assert.False(favorite.IsEffectivelyVisible);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false, 240)]
    [InlineData(false, 280)]
    [InlineData(true, 480)]
    public void Long_category_cannot_erase_the_name_or_push_flags_and_actions_outside_a_narrow_row(bool detailed, double width)
    {
        var item = new LocalVersionItem("很长的整合包名称 Moon Create Factory", "unused", "neoforge", "release",
            "1.21.1", new string('长', 100), true, 1024, null, true, true, null, null);
        var row = new LocalVersionRow { Detailed = detailed, DataContext = item };
        var window = new Window { Width = 1100, Height = 100, Content = row };
        window.Show();
        try
        {
            foreach (var currentWidth in new[] { 1000, width, 1000 })
            {
                row.Width = currentWidth;
                window.UpdateLayout();
                var grid = row.FindControl<Grid>("RowGrid")!;
                var name = Assert.IsType<TextBlock>(Assert.Single(grid.Children, child => Grid.GetColumn(child) == 2));
                Assert.Equal(item.Id, name.Text);
                Assert.True(name.Bounds.Width >= 80);
                Assert.True(name.Bounds.Right <= row.FindControl<StackPanel>("Badges")!.Bounds.Left);
                Assert.All(grid.Children.Where(child => child.IsVisible), child =>
                    Assert.True(child.Bounds.Right <= grid.Bounds.Width + 1, $"Column {Grid.GetColumn(child)} overflows at {currentWidth}."));

                if (detailed)
                {
                    var click = new RoutedEventArgs(Button.ClickEvent);
                    row.FindControl<Button>("MoreAction")!.RaiseEvent(click);
                    Assert.True(click.Handled);
                    Assert.True(row.ContextMenu!.IsOpen);
                    row.ContextMenu.Close();
                }
                else
                {
                    Assert.True(row.FindControl<TextBlock>("PinMark")!.IsEffectivelyVisible);
                    Assert.True(row.FindControl<TextBlock>("FavoriteMark")!.IsEffectivelyVisible);
                }
            }
        }
        finally { window.Close(); }
    }
}
