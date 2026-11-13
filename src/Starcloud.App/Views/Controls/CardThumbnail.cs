using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Starcloud.Core.Services;

namespace Starcloud.App.Views.Controls;

/// <summary>A compact preview of each card's structure, matching the original toolbox.</summary>
public sealed class CardThumbnail : UserControl
{
    public static readonly StyledProperty<string?> CardTypeProperty =
        AvaloniaProperty.Register<CardThumbnail, string?>(nameof(CardType), HomeCardCatalog.Versions);

    public string? CardType
    {
        get => GetValue(CardTypeProperty);
        set => SetValue(CardTypeProperty, value);
    }

    public CardThumbnail()
    {
        Width = 58;
        Height = 40;
        IsHitTestVisible = false;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        Resources.ThemeDictionaries[ThemeVariant.Light] = new ResourceDictionary
        {
            ["ToolboxAvatarBrush"] = new SolidColorBrush(Color.Parse("#C4D4F2")),
        };
        Resources.ThemeDictionaries[ThemeVariant.Dark] = new ResourceDictionary
        {
            ["ToolboxAvatarBrush"] = new SolidColorBrush(Color.Parse("#91A5CC")),
        };
        Rebuild();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == CardTypeProperty)
            Rebuild();
    }

    private void Rebuild()
    {
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,*,*,*"),
            RowDefinitions = new RowDefinitions("*,*,*,*"),
        };

        foreach (var piece in Describe(HomeCardCatalog.Resolve(CardType).Type))
        {
            Control element;
            if (piece.Kind == PieceKind.Avatar)
            {
                var avatar = new Ellipse
                {
                    Width = piece.ColSpan == 1 ? 7 : 18,
                    Height = 10,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                avatar.Bind(Shape.FillProperty, avatar.GetResourceObservable("ToolboxAvatarBrush"));
                element = avatar;
            }
            else
            {
                var bar = new Border
                {
                    CornerRadius = new CornerRadius(piece.Kind == PieceKind.Pill ? 4 : 2),
                    Opacity = piece.Kind == PieceKind.Pill ? 1 : 0.06,
                };
                bar.Bind(Border.BackgroundProperty, bar.GetResourceObservable(
                    piece.Kind == PieceKind.Pill ? "AppAccentBrush" : "AppTextBrush"));
                element = bar;
            }

            Grid.SetColumn(element, piece.Col);
            Grid.SetRow(element, piece.Row);
            Grid.SetColumnSpan(element, piece.ColSpan);
            Grid.SetRowSpan(element, piece.RowSpan);
            element.Margin = new Thickness(2, 1.5);
            grid.Children.Add(element);
        }

        var face = new Border
        {
            Padding = new Thickness(6),
            CornerRadius = new CornerRadius(7),
            Child = grid,
        };
        // Live resources follow both theme and accent changes in either toolbox host.
        face.Bind(Border.BackgroundProperty, face.GetResourceObservable("AppSurfaceBrush"));
        Content = face;
    }

    private enum PieceKind { Bar, Pill, Avatar }

    private readonly record struct Piece(PieceKind Kind, int Col, int Row, int ColSpan, int RowSpan);

    private static IReadOnlyList<Piece> Describe(string type) => type switch
    {
        HomeCardCatalog.Account =>
        [
            new(PieceKind.Bar, 0, 0, 4, 1),
            new(PieceKind.Avatar, 1, 1, 2, 2),
            new(PieceKind.Pill, 0, 3, 4, 1),
        ],
        HomeCardCatalog.AccountPicker =>
        [
            new(PieceKind.Bar, 0, 0, 4, 1),
            new(PieceKind.Avatar, 0, 1, 1, 2),
            new(PieceKind.Bar, 1, 1, 3, 1),
            new(PieceKind.Bar, 1, 2, 2, 1),
        ],
        HomeCardCatalog.Launch =>
        [
            new(PieceKind.Pill, 1, 1, 2, 2),
        ],
        // Versions, favorites, recent and most-played contain a title and three list rows.
        _ =>
        [
            new(PieceKind.Bar, 0, 0, 4, 1),
            new(PieceKind.Bar, 0, 1, 1, 1),
            new(PieceKind.Bar, 1, 1, 3, 1),
            new(PieceKind.Bar, 0, 2, 1, 1),
            new(PieceKind.Bar, 1, 2, 3, 1),
            new(PieceKind.Bar, 0, 3, 1, 1),
            new(PieceKind.Bar, 1, 3, 3, 1),
        ],
    };
}
