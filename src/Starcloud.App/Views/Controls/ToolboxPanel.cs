using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Interactivity;
using Starcloud.Core.Services;

namespace Starcloud.App.Views.Controls;

/// <summary>
/// The layout editor toolbox.  It owns the card catalogue presentation and
/// exposes data-only events so a host can decide how to place cards in its
/// own surface or window.
/// </summary>
public sealed class ToolboxPanel : UserControl
{
    private const double DragThreshold = 6;
    private readonly Grid _items = new()
    {
        ColumnDefinitions = new ColumnDefinitions("64,64"),
        ColumnSpacing = 10,
        RowSpacing = 10,
        HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Top,
    };
    private readonly StackPanel _parameters = new() { Spacing = 6, Margin = new Thickness(10, 8, 10, 10) };
    private readonly Dictionary<string, Button> _itemViews = new(StringComparer.Ordinal);
    private string? _selectedType;
    private CardSize? _currentSize;
    private string? _dragType;
    private Button? _dragView;
    private IPointer? _dragPointer;
    private Point _pressPoint;
    private Point _lastDragPoint;
    private bool _isDragging;

    public event Action<string>? DragStarted;
    public event Action<string, Point>? DragMoved;
    public event Action<string, Point, bool>? DragEnded;
    public event Action<string>? SelectionRequested;
    public event Action<string, int, int>? SizeRequested;
    public event Action<string>? RemoveRequested;

    public ToolboxPanel()
    {
        this.Bind(ForegroundProperty, this.GetResourceObservable("AppTextBrush"));
        var content = new Grid { RowDefinitions = new RowDefinitions("*,Auto,Auto") };
        content.Children.Add(new ScrollViewer
        {
            Padding = new Thickness(10, 4),
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Content = _items,
        });
        var divider = new Border { Height = 1, Margin = new Thickness(10, 0) };
        divider.Bind(Border.BackgroundProperty, divider.GetResourceObservable("AppBorderBrush"));
        Grid.SetRow(divider, 1);
        Grid.SetRow(_parameters, 2);
        content.Children.Add(divider);
        content.Children.Add(_parameters);
        Content = content;

        PopulateCards();
        SelectCard(null);
        DetachedFromVisualTree += (_, _) =>
        {
            if (_dragType is { } type)
                FinishDrag(type, _lastDragPoint, completed: false, _dragPointer);
        };
    }

    private void PopulateCards()
    {
        var index = 0;
        foreach (var spec in HomeCardCatalog.All)
        {
            var content = new StackPanel { Spacing = 3, HorizontalAlignment = HorizontalAlignment.Center };
            content.Children.Add(new CardThumbnail { CardType = spec.Type });
            content.Children.Add(new TextBlock
            {
                Text = spec.DisplayName,
                FontSize = 12,
                HorizontalAlignment = HorizontalAlignment.Center,
                MaxWidth = 60,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });

            var item = new Button
            {
                Padding = new Thickness(0, 2),
                MinWidth = 0,
                MinHeight = 0,
                Background = Brushes.Transparent,
                BorderBrush = Brushes.Transparent,
                CornerRadius = new CornerRadius(7),
                BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                Content = content,
                Tag = spec.Type,
            };
            item.Bind(ForegroundProperty, item.GetResourceObservable("AppTextBrush"));
            item.TemplateApplied += (_, args) =>
            {
                if (args.NameScope.Find<ContentPresenter>("PART_ContentPresenter") is not { } presenter)
                    return;

                // Keep the standard keyboard/focus template, but suppress its boxed hover/pressed fills.
                presenter.Bind(ContentPresenter.BackgroundProperty, item.GetObservable(BackgroundProperty));
                presenter.Bind(ContentPresenter.BorderBrushProperty, item.GetObservable(BorderBrushProperty));
                presenter.Bind(ContentPresenter.ForegroundProperty, item.GetObservable(ForegroundProperty));
            };
            AutomationProperties.SetName(item, spec.DisplayName);
            AutomationProperties.SetHelpText(item, spec.Summary);
            ToolTip.SetTip(item, spec.Summary);
            // Handle pointer gestures ourselves; Button.Click remains available to keyboard/accessibility users.
            item.AddHandler(PointerPressedEvent, OnItemPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
            item.AddHandler(PointerMovedEvent, OnItemPointerMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
            item.AddHandler(PointerReleasedEvent, OnItemPointerReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
            item.PointerCaptureLost += OnItemPointerCaptureLost;
            item.Click += (_, _) => RequestSelection(spec.Type);
            var row = index / 2;
            if (_items.RowDefinitions.Count <= row)
                _items.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            Grid.SetRow(item, row);
            Grid.SetColumn(item, index % 2);
            _items.Children.Add(item);
            _itemViews.Add(spec.Type, item);
            index++;
        }
    }

    /// <summary>Selects the card whose size/removal controls are shown.</summary>
    public void SelectCard(string? type, CardSize? currentSize = null)
    {
        _selectedType = type is null ? null : HomeCardCatalog.Resolve(type).Type;
        _currentSize = currentSize;
        foreach (var pair in _itemViews)
        {
            var selected = pair.Key == _selectedType;
            if (selected)
                pair.Value.Bind(BorderBrushProperty, pair.Value.GetResourceObservable("AppAccentBrush"));
            else
                pair.Value.BorderBrush = Brushes.Transparent;
        }
        RebuildParameters();
    }

    private void RequestSelection(string type)
    {
        SelectCard(type, _selectedType == type ? _currentSize : null);
        SelectionRequested?.Invoke(type);
    }

    private void RebuildParameters()
    {
        _parameters.Children.Clear();
        if (_selectedType is not { } type)
        {
            var hint = new TextBlock
            {
                Text = "点选卡片后在这里改尺寸",
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap,
            };
            hint.Bind(TextBlock.ForegroundProperty, hint.GetResourceObservable("AppSecondaryTextBrush"));
            _parameters.Children.Add(hint);
            return;
        }

        var spec = HomeCardCatalog.Resolve(type);
        _parameters.Children.Add(new TextBlock
        {
            Text = $"{spec.DisplayName} · 尺寸",
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
        });

        var sizes = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var size in spec.Presets)
        {
            var requestedSize = size;
            var button = new Button
            {
                Content = requestedSize.Label,
                Tag = requestedSize,
                Margin = new Thickness(0, 0, 6, 6),
                Padding = new Thickness(4, 2),
                MinWidth = 54,
                FontSize = 11,
                HorizontalContentAlignment = HorizontalAlignment.Center,
            };
            var selected = _currentSize == requestedSize;
            button.Bind(BackgroundProperty, button.GetResourceObservable(selected ? "AppAccentSubtleBrush" : "AppSurfaceBrush"));
            button.Bind(BorderBrushProperty, button.GetResourceObservable(selected ? "AppAccentBrush" : "AppBorderBrush"));
            button.Bind(ForegroundProperty, button.GetResourceObservable("AppTextBrush"));
            button.Click += (_, _) => SizeRequested?.Invoke(type, requestedSize.ColumnSpan, requestedSize.RowSpan);
            sizes.Children.Add(button);
        }
        _parameters.Children.Add(sizes);

        var remove = new Button
        {
            Content = "移除",
            FontSize = 11,
            Padding = new Thickness(8, 2),
        };
        remove.Bind(BackgroundProperty, remove.GetResourceObservable("AppSurfaceBrush"));
        remove.Bind(BorderBrushProperty, remove.GetResourceObservable("AppBorderBrush"));
        remove.Bind(ForegroundProperty, remove.GetResourceObservable("AppTextBrush"));
        remove.Click += (_, _) => RemoveRequested?.Invoke(type);
        _parameters.Children.Add(remove);
    }

    private void OnItemPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_dragPointer is not null || sender is not Button item || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;
        if (item.Tag is not string type)
            return;

        item.Focus();
        _dragType = type;
        _dragView = item;
        _dragPointer = e.Pointer;
        _pressPoint = _lastDragPoint = e.GetPosition(this);
        _isDragging = false;
        e.Pointer.Capture(item);
        e.Handled = true;
    }

    private void OnItemPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_dragType is not { } type || !ReferenceEquals(sender, _dragView) || !ReferenceEquals(e.Pointer, _dragPointer))
            return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;
        _lastDragPoint = e.GetPosition(this);
        if (!_isDragging)
        {
            var movement = _lastDragPoint - _pressPoint;
            if (movement.X * movement.X + movement.Y * movement.Y < DragThreshold * DragThreshold)
                return;
            _isDragging = true;
            DragStarted?.Invoke(type);
        }
        if (_dragType != type) return;
        DragMoved?.Invoke(type, _lastDragPoint);
        e.Handled = true;
    }

    private void OnItemPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_dragType is not { } type || !ReferenceEquals(sender, _dragView) || !ReferenceEquals(e.Pointer, _dragPointer))
            return;
        _lastDragPoint = e.GetPosition(this);
        var clicked = !_isDragging && _dragView is { } item &&
            new Rect(item.Bounds.Size).Contains(e.GetPosition(item));
        FinishDrag(type, _lastDragPoint, completed: true, e.Pointer);
        if (clicked) RequestSelection(type);
        e.Handled = true;
    }

    private void OnItemPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (_dragType is not { } type || !ReferenceEquals(e.Pointer, _dragPointer))
            return;
        FinishDrag(type, _lastDragPoint, completed: false, pointer: null);
    }

    private void FinishDrag(string type, Point point, bool completed, IPointer? pointer)
    {
        var wasDragging = _isDragging;
        _dragType = null;
        _dragView = null;
        _dragPointer = null;
        _isDragging = false;
        if (pointer is not null)
            pointer.Capture(null);
        if (wasDragging)
            DragEnded?.Invoke(type, point, completed);
    }
}
