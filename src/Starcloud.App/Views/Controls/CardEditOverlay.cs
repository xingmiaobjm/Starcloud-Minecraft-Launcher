using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Starcloud.Core.Services;

namespace Starcloud.App.Views.Controls;

/// <summary>Editing sits above card content, so moving a card cannot launch a game.</summary>
internal sealed class CardEditOverlay : Grid
{
    public Control Card { get; }
    public Button SizeButton { get; }

    public CardEditOverlay(CardGridPanel owner, Control card)
    {
        Card = card;
        Background = Brushes.Transparent;
        ZIndex = 500;
        Children.Add(new Border
        {
            BorderBrush = new SolidColorBrush(Color.Parse("#80FFD322")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(16),
            IsHitTestVisible = false,
        });
        SizeButton = new Button
        {
            Width = 22, Height = 22, MinWidth = 0, MinHeight = 0,
            Padding = new Thickness(0), Margin = new Thickness(0, 0, 8, 8),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(0),
            Background = new SolidColorBrush(Color.Parse("#D0FFD322")),
            Content = new Avalonia.Controls.Shapes.Path
            {
                Width = 10, Height = 10, Stretch = Stretch.Uniform,
                Data = Geometry.Parse("M1,9 L9,1 M1,5 L1,9 L5,9 M5,1 L9,1 L9,5"),
                Stroke = Brushes.Black, StrokeThickness = 1,
            },
        };
        AutomationProperties.SetName(SizeButton, "调整卡片尺寸");
        ToolTip.SetTip(SizeButton, "调整卡片尺寸");
        SizeButton.Click += (_, _) => OpenMenu(SizeButton);
        ContextRequested += (_, e) => { OpenMenu(this); e.Handled = true; };
        Children.Add(SizeButton);

        void OpenMenu(Control target)
        {
            if (!owner.IsEditing) return;
            owner.SelectCard(CardGridPanel.GetCardId(card)!);
            var menu = new ContextMenu();
            foreach (var size in HomeCardCatalog.Resolve(CardGridPanel.GetCardType(card)).Presets)
            {
                var item = new MenuItem
                {
                    Header = size.Label,
                    Icon = size.ColumnSpan == CardGridPanel.GetColumnSpan(card) && size.RowSpan == CardGridPanel.GetRowSpan(card)
                        ? new TextBlock { Text = "✓" } : null,
                };
                item.Click += (_, _) => owner.TryApplyCardSize(card, size.ColumnSpan, size.RowSpan);
                menu.Items.Add(item);
            }
            menu.Items.Add(new Separator());
            var remove = new MenuItem { Header = "移除这张卡片" };
            remove.Click += (_, _) => owner.RemoveCard(CardGridPanel.GetCardId(card)!);
            menu.Items.Add(remove);
            menu.Open(target);
        }
    }
}
