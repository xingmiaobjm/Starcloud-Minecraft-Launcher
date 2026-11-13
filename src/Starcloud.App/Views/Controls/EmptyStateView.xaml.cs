using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Media;

namespace Starcloud.App.Views.Controls;

/// <summary>Reusable empty state; an image takes precedence over the icon glyph.</summary>
public partial class EmptyStateView : UserControl
{
    public static readonly StyledProperty<string?> GlyphProperty = AvaloniaProperty.Register<EmptyStateView, string?>(nameof(Glyph));
    public static readonly StyledProperty<IImage?> IconImageProperty = AvaloniaProperty.Register<EmptyStateView, IImage?>(nameof(IconImage));
    public static readonly StyledProperty<string?> TitleProperty = AvaloniaProperty.Register<EmptyStateView, string?>(nameof(Title));
    public static readonly StyledProperty<string?> SubtitleProperty = AvaloniaProperty.Register<EmptyStateView, string?>(nameof(Subtitle));
    public static readonly StyledProperty<string?> ActionTextProperty = AvaloniaProperty.Register<EmptyStateView, string?>(nameof(ActionText));
    public static readonly RoutedEvent<RoutedEventArgs> ActionClickEvent =
        RoutedEvent.Register<EmptyStateView, RoutedEventArgs>(nameof(ActionClick), RoutingStrategies.Bubble);

    private bool _loaded;
    public EmptyStateView()
    {
        AvaloniaXamlLoader.Load(this);
        _loaded = true;
        UpdateContent();
    }

    public string? Glyph { get => GetValue(GlyphProperty); set => SetValue(GlyphProperty, value); }
    public IImage? IconImage { get => GetValue(IconImageProperty); set => SetValue(IconImageProperty, value); }
    public string? Title { get => GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public string? Subtitle { get => GetValue(SubtitleProperty); set => SetValue(SubtitleProperty, value); }
    public string? ActionText { get => GetValue(ActionTextProperty); set => SetValue(ActionTextProperty, value); }
    public event EventHandler<RoutedEventArgs>? ActionClick
    {
        add => AddHandler(ActionClickEvent, value);
        remove => RemoveHandler(ActionClickEvent, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (_loaded && (change.Property == GlyphProperty || change.Property == IconImageProperty ||
            change.Property == TitleProperty || change.Property == SubtitleProperty || change.Property == ActionTextProperty))
            UpdateContent();
    }

    private void UpdateContent()
    {
        var icon = this.FindControl<TextBlock>("Icon")!;
        icon.Text = Glyph;
        icon.IsVisible = IconImage is null && !string.IsNullOrWhiteSpace(Glyph);
        var picture = this.FindControl<Image>("IconPicture")!;
        picture.Source = IconImage;
        picture.IsVisible = IconImage is not null;
        var title = this.FindControl<TextBlock>("TitleText")!;
        title.Text = Title;
        title.IsVisible = !string.IsNullOrWhiteSpace(Title);
        var subtitle = this.FindControl<TextBlock>("SubtitleText")!;
        subtitle.Text = Subtitle;
        subtitle.IsVisible = !string.IsNullOrWhiteSpace(Subtitle);
        var action = this.FindControl<Button>("ActionButton")!;
        action.Content = ActionText;
        action.IsVisible = !string.IsNullOrWhiteSpace(ActionText);
    }

    private void ActionButton_Click(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (!string.IsNullOrWhiteSpace(ActionText)) RaiseEvent(new RoutedEventArgs(ActionClickEvent));
    }
}
