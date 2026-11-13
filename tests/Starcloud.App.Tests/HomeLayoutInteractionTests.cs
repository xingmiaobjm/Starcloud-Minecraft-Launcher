using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Starcloud.App.Views.Controls;
using Starcloud.Core.Services;
using Xunit;

namespace Starcloud.App.Tests;

public sealed class HomeLayoutInteractionTests
{
    [AvaloniaFact]
    public void Card_drag_preserves_grab_offset_and_size_and_commits_once_on_release()
    {
        var grid = new CardGridPanel { IsEditing = true, ColumnGap = 0, RowGap = 0 };
        var card = Card(HomeCardCatalog.Versions, 4, 3);
        grid.Children.Add(card);
        var window = new Window { Width = 1200, Height = 600, Content = grid };
        var changes = 0;
        grid.LayoutChanged += (_, _) => changes++;
        window.Show();
        try
        {
            window.UpdateLayout();
            window.MouseDown(new Point(350, 250), MouseButton.Left, RawInputModifiers.None);
            window.MouseMove(new Point(351, 250), RawInputModifiers.LeftMouseButton);
            Assert.Equal(0, CardGridPanel.GetColumn(card));
            window.MouseMove(new Point(550, 350), RawInputModifiers.LeftMouseButton);
            window.MouseUp(new Point(550, 350), MouseButton.Left, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(2, CardGridPanel.GetColumn(card));
            Assert.Equal(1, CardGridPanel.GetRow(card));
            Assert.Equal(4, CardGridPanel.GetColumnSpan(card));
            Assert.Equal(3, CardGridPanel.GetRowSpan(card));
            Assert.Equal(1, changes);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Preview_rearranges_with_pointer_and_outside_release_cannot_commit_stale_target()
    {
        var grid = new CardGridPanel { IsEditing = true, ColumnGap = 0, RowGap = 0 };
        var card = Card(HomeCardCatalog.Favorites, 3, 2);
        card.IsVisible = false;
        grid.Children.Add(card);
        var window = new Window { Width = 1200, Height = 600, Content = grid };
        window.Show();
        try
        {
            window.UpdateLayout();
            grid.ShowDropPreview(HomeCardCatalog.Favorites, new Point(100, 100));
            window.UpdateLayout();
            var preview = Assert.Single(grid.Children.OfType<Border>(), c => c.IsVisible && CardGridPanel.GetCardId(c) is null);
            var first = preview.Bounds;
            grid.ShowDropPreview(HomeCardCatalog.Favorites, new Point(500, 300));
            window.UpdateLayout();
            Assert.True(preview.Bounds.X > first.X);
            Assert.True(preview.Bounds.Y > first.Y);
            grid.ShowDropPreview(HomeCardCatalog.Favorites, new Point(-10, 100));
            Assert.False(preview.IsVisible);
            Assert.False(grid.CommitDrop(HomeCardCatalog.Favorites));
            Assert.False(card.IsVisible);
            grid.ShowDropPreview(HomeCardCatalog.Favorites, new Point(500, 300));
            Assert.True(grid.CommitDrop(HomeCardCatalog.Favorites));
            Assert.True(card.IsVisible);
            Assert.Equal(5, CardGridPanel.GetColumn(card));
            Assert.Equal(3, CardGridPanel.GetRow(card));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Drag_released_outside_grid_restores_original_cell_without_saving()
    {
        var grid = new CardGridPanel { IsEditing = true, ColumnGap = 0, RowGap = 0 };
        var card = Card(HomeCardCatalog.Versions, 4, 3);
        grid.Children.Add(card);
        var window = new Window { Width = 1200, Height = 600, Content = grid };
        var changes = 0;
        grid.LayoutChanged += (_, _) => changes++;
        window.Show();
        try
        {
            window.UpdateLayout();
            window.MouseDown(new Point(200, 100), MouseButton.Left, RawInputModifiers.None);
            window.MouseMove(new Point(600, 300), RawInputModifiers.LeftMouseButton);
            window.MouseUp(new Point(-10, 300), MouseButton.Left, RawInputModifiers.None);
            Assert.Equal(0, CardGridPanel.GetColumn(card));
            Assert.Equal(0, CardGridPanel.GetRow(card));
            Assert.Equal(0, changes);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Editing_intercepts_content_clicks_and_restores_them_when_closed()
    {
        var grid = new CardGridPanel { ColumnGap = 0, RowGap = 0 };
        var card = Card(HomeCardCatalog.Versions, 4, 3);
        var action = new Button
        {
            Content = "启动游戏",
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Stretch,
        };
        var clicks = 0;
        action.Click += (_, _) => clicks++;
        card.Child = action;
        grid.Children.Add(card);
        var window = new Window { Width = 1200, Height = 600, Content = grid };
        window.Show();
        try
        {
            grid.IsEditing = true;
            window.UpdateLayout();
            window.MouseMove(new Point(100, 100));
            window.MouseDown(new Point(100, 100), MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(new Point(100, 100), MouseButton.Left, RawInputModifiers.None);
            Assert.Equal(0, clicks);
            Assert.Same(card, grid.SelectedCard);
            grid.IsEditing = false;
            window.UpdateLayout();
            window.MouseMove(new Point(101, 100));
            window.MouseDown(new Point(100, 100), MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(new Point(100, 100), MouseButton.Left, RawInputModifiers.None);
            Assert.Equal(1, clicks);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Closing_editor_mid_drag_restores_position_and_releases_pointer_without_saving()
    {
        var grid = new CardGridPanel { IsEditing = true, ColumnGap = 0, RowGap = 0 };
        var card = Card(HomeCardCatalog.Versions, 4, 3);
        grid.Children.Add(card);
        var window = new Window { Width = 1200, Height = 600, Content = grid };
        var changes = 0;
        grid.LayoutChanged += (_, _) => changes++;
        window.Show();
        try
        {
            window.UpdateLayout();
            window.MouseDown(new Point(100, 100), MouseButton.Left, RawInputModifiers.None);
            window.MouseMove(new Point(500, 300), RawInputModifiers.LeftMouseButton);
            grid.IsEditing = false;
            window.MouseUp(new Point(500, 300), MouseButton.Left, RawInputModifiers.None);
            Assert.Equal(0, CardGridPanel.GetColumn(card));
            Assert.Equal(0, CardGridPanel.GetRow(card));
            Assert.Equal(0, changes);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Final_release_coordinate_wins_over_the_last_move_event()
    {
        var grid = new CardGridPanel { IsEditing = true, ColumnGap = 0, RowGap = 0 };
        var card = Card(HomeCardCatalog.Versions, 4, 3);
        grid.Children.Add(card);
        var window = new Window { Width = 1200, Height = 600, Content = grid };
        window.Show();
        try
        {
            window.UpdateLayout();
            window.MouseDown(new Point(100, 100), MouseButton.Left, RawInputModifiers.None);
            window.MouseMove(new Point(300, 200), RawInputModifiers.LeftMouseButton);
            window.MouseUp(new Point(500, 300), MouseButton.Left, RawInputModifiers.None);
            Assert.Equal(4, CardGridPanel.GetColumn(card));
            Assert.Equal(2, CardGridPanel.GetRow(card));
        }
        finally { window.Close(); }
    }

    private static Border Card(string type, int columns, int rows)
    {
        var card = new Border { Background = Avalonia.Media.Brushes.Gray };
        CardGridPanel.SetCardId(card, type);
        CardGridPanel.SetCardType(card, type);
        CardGridPanel.SetColumnSpan(card, columns);
        CardGridPanel.SetRowSpan(card, rows);
        return card;
    }
}
