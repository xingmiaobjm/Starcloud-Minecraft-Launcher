using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using Starcloud.Core.Services;

namespace Starcloud.App.Views.Controls;

public sealed class CardGridPanel : Panel
{
    public static readonly StyledProperty<int> ColumnsProperty = AvaloniaProperty.Register<CardGridPanel, int>(nameof(Columns), 12);
    public static readonly StyledProperty<int> RowsProperty = AvaloniaProperty.Register<CardGridPanel, int>(nameof(Rows), 6);
    public static readonly StyledProperty<double> ColumnGapProperty = AvaloniaProperty.Register<CardGridPanel, double>(nameof(ColumnGap), 24);
    public static readonly StyledProperty<double> RowGapProperty = AvaloniaProperty.Register<CardGridPanel, double>(nameof(RowGap), 16);
    public static readonly StyledProperty<bool> IsEditingProperty = AvaloniaProperty.Register<CardGridPanel, bool>(nameof(IsEditing));
    public static readonly AttachedProperty<string?> CardIdProperty = AvaloniaProperty.RegisterAttached<CardGridPanel, Control, string?>("CardId");
    public static readonly AttachedProperty<string?> CardTypeProperty = AvaloniaProperty.RegisterAttached<CardGridPanel, Control, string?>("CardType");
    public static readonly AttachedProperty<int> ColumnProperty = AvaloniaProperty.RegisterAttached<CardGridPanel, Control, int>("Column");
    public static readonly AttachedProperty<int> RowProperty = AvaloniaProperty.RegisterAttached<CardGridPanel, Control, int>("Row");
    public static readonly AttachedProperty<int> ColumnSpanProperty = AvaloniaProperty.RegisterAttached<CardGridPanel, Control, int>("ColumnSpan", 1);
    public static readonly AttachedProperty<int> RowSpanProperty = AvaloniaProperty.RegisterAttached<CardGridPanel, Control, int>("RowSpan", 1);
    private Control? _dragged;
    private (int Column, int Row)? _originalCell;
    private Point _dragStart;
    private Point _grabOffset;
    private bool _dragStarted;
    private IPointer? _dragPointer;
    private readonly Dictionary<Control, CardEditOverlay> _editLayers = new();
    private (double Width, double Height) _cell;
    private bool _dropPreviewVisible;
    private string? _dropType;
    private (int Column, int Row, int ColumnSpan, int RowSpan) _dropPlacement;
    private readonly Border _dropPreview = new()
    {
        IsVisible = false,
        IsHitTestVisible = false,
        Background = new SolidColorBrush(Color.FromArgb(0x22, 0xFF, 0xD3, 0x22)),
        BorderBrush = new SolidColorBrush(Color.FromArgb(0xCC, 0xFF, 0xD3, 0x22)),
        BorderThickness = new Thickness(2),
        CornerRadius = new CornerRadius(14),
        ZIndex = 1000,
    };
    public int Columns { get => GetValue(ColumnsProperty); set => SetValue(ColumnsProperty, value); }
    public int Rows { get => GetValue(RowsProperty); set => SetValue(RowsProperty, value); }
    public double ColumnGap { get => GetValue(ColumnGapProperty); set => SetValue(ColumnGapProperty, value); }
    public double RowGap { get => GetValue(RowGapProperty); set => SetValue(RowGapProperty, value); }
    public bool IsEditing { get => GetValue(IsEditingProperty); set => SetValue(IsEditingProperty, value); }
    public Control? SelectedCard { get; private set; }
    public event EventHandler? SelectionChanged;
    public event EventHandler? LayoutChanged;
    static CardGridPanel()
    {
        AffectsMeasure<CardGridPanel>(ColumnsProperty, RowsProperty, ColumnGapProperty, RowGapProperty, CardIdProperty, ColumnProperty, RowProperty, ColumnSpanProperty, RowSpanProperty);
        AffectsRender<CardGridPanel>(IsEditingProperty, CardIdProperty, ColumnProperty, RowProperty, ColumnSpanProperty, RowSpanProperty);
    }
    public CardGridPanel()
    {
        // Avalonia 12 seals Panel.Render. The preview is therefore a real child
        // overlay, which also keeps clipping and high-DPI behavior identical to
        // the rest of the grid.
        Children.Add(_dropPreview);
        AddHandler(PointerPressedEvent, OnPointerPressed, RoutingStrategies.Tunnel, true);
        AddHandler(PointerMovedEvent, OnPointerMoved, RoutingStrategies.Tunnel, true);
        AddHandler(PointerReleasedEvent, OnPointerReleased, RoutingStrategies.Tunnel, true);
        AddHandler(PointerCaptureLostEvent, OnPointerCaptureLost, RoutingStrategies.Bubble, true);
    }
    protected override Size MeasureOverride(Size availableSize)
    {
        _cell = Metrics(availableSize);
        foreach (var child in Children)
        {
            if (ReferenceEquals(child, _dropPreview)) continue;
            if (child is CardEditOverlay layer)
            {
                child.Measure(new Size(WidthFor(layer.Card), HeightFor(layer.Card)));
                continue;
            }
            child.Measure(new Size(WidthFor(child), HeightFor(child)));
        }
        return availableSize;
    }
    protected override Size ArrangeOverride(Size finalSize)
    {
        _cell = Metrics(finalSize);
        foreach (var child in Children)
        {
            if (child is CardEditOverlay) continue;
            if (ReferenceEquals(child, _dropPreview))
            {
                if (_dropPreview.IsVisible)
                {
                    var x = _dropPlacement.Column * (_cell.Width + ColumnGap);
                    var y = _dropPlacement.Row * (_cell.Height + RowGap);
                    var w = _dropPlacement.ColumnSpan * _cell.Width + (_dropPlacement.ColumnSpan - 1) * ColumnGap;
                    var h = _dropPlacement.RowSpan * _cell.Height + (_dropPlacement.RowSpan - 1) * RowGap;
                    child.Arrange(new Rect(x, y, w, h));
                }
                continue;
            }
            if (!child.IsVisible) continue;
            var column = Math.Clamp(GetColumn(child), 0, Math.Max(0, Columns - GetColumnSpan(child)));
            var row = Math.Clamp(GetRow(child), 0, Math.Max(0, Rows - GetRowSpan(child)));
            child.Arrange(new Rect(column * (_cell.Width + ColumnGap), row * (_cell.Height + RowGap), WidthFor(child), HeightFor(child)));
        }
        foreach (var layer in _editLayers.Values)
        {
            layer.IsVisible = IsEditing && layer.Card.IsVisible;
            if (layer.IsVisible) layer.Arrange(layer.Card.Bounds);
        }
        return finalSize;
    }
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsEditingProperty)
        {
            if (!IsEditing)
            {
                CancelCardDrag();
                CancelDrop();
            }
            SynchronizeEditLayers();
            UpdateSelectionStyle();
        }
    }
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        SynchronizeEditLayers();
    }
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        CancelCardDrag();
        CancelDrop();
        base.OnDetachedFromVisualTree(e);
    }
    public void ApplyLayout(HomeLayoutConfig config)
    {
        var normalized = config.Normalized();
        Columns = Math.Clamp(normalized.Columns, HomeLayoutConfig.MinColumns, HomeLayoutConfig.MaxColumns);
        var cards = normalized.Cards.ToDictionary(x => x.Id, StringComparer.Ordinal);
        foreach (var child in Children)
        {
            if (GetCardId(child) is not { } id || !cards.TryGetValue(id, out var layout)) continue;
            SetColumn(child, layout.Column); SetRow(child, layout.Row); SetColumnSpan(child, layout.ColumnSpan); SetRowSpan(child, layout.RowSpan); child.IsVisible = layout.Visible;
        }
        SynchronizeEditLayers();
        InvalidateMeasure(); InvalidateVisual();
    }
    public HomeLayoutConfig CaptureLayout(HomeLayoutConfig? template = null)
    {
        var result = new HomeLayoutConfig { SchemaVersion = 3, Columns = Columns, RowHeight = template?.RowHeight ?? HomeLayoutConfig.DefaultRowHeight, ToolboxOffsetX = template?.ToolboxOffsetX ?? 0, ToolboxOffsetY = template?.ToolboxOffsetY ?? 0 };
        foreach (var child in Children)
            if (GetCardId(child) is { Length: > 0 } id)
                result.Cards.Add(new HomeCardLayout { Id = id, Type = GetCardType(child) ?? id, Column = GetColumn(child), Row = GetRow(child), ColumnSpan = GetColumnSpan(child), RowSpan = GetRowSpan(child), Visible = child.IsVisible });
        return result.Normalized();
    }
    public void SelectCard(string id)
    {
        var card = Children.FirstOrDefault(c => GetCardId(c) == id);
        if (ReferenceEquals(card, SelectedCard)) return;
        SelectedCard = card; UpdateSelectionStyle(); SelectionChanged?.Invoke(this, EventArgs.Empty);
    }
    public void ClearSelection()
    {
        if (SelectedCard is null) return;
        SelectedCard = null; UpdateSelectionStyle(); SelectionChanged?.Invoke(this, EventArgs.Empty);
    }
    public bool TryApplyCardSize(Control card, int width, int height)
    {
        if (GetCardId(card) is not { } id) return false;
        var placement = HomeCardPlacer.Place(CaptureLayout().Cards, Columns, Rows, HomeCardCatalog.Resolve(GetCardType(card)), GetColumn(card), GetRow(card), id, new CardSize(width, height));
        if (!placement.Success) return false;
        ApplyPlacement(card, placement);
        foreach (var shift in placement.Displaced ?? [])
            if (Children.FirstOrDefault(c => GetCardId(c) == shift.Id) is { } moved)
            { SetColumn(moved, shift.Column); SetRow(moved, shift.Row); SetColumnSpan(moved, shift.ColumnSpan); SetRowSpan(moved, shift.RowSpan); }
        InvalidateMeasure(); InvalidateVisual(); LayoutChanged?.Invoke(this, EventArgs.Empty); return true;
    }
    public bool RemoveCard(string id)
    {
        var card = Children.FirstOrDefault(c => GetCardId(c) == id);
        if (card is null) return false;
        card.IsVisible = false;
        if (ReferenceEquals(SelectedCard, card)) ClearSelection();
        InvalidateMeasure(); InvalidateVisual(); LayoutChanged?.Invoke(this, EventArgs.Empty); return true;
    }

    /// <summary>在工具箱跨窗口拖拽时，把屏幕坐标转换为网格坐标并显示落点预览。</summary>
    public void ShowDropPreviewAtScreenPoint(string cardType, PixelPoint screenPoint)
    {
        var top = TopLevel.GetTopLevel(this);
        if (top is null) { CancelDrop(); return; }
        try
        {
            var windowPoint = top.PointToClient(screenPoint);
            var origin = this.TranslatePoint(new Point(0, 0), top);
            if (origin is null) { CancelDrop(); return; }
            var local = windowPoint - origin.Value;
            ShowDropPreview(cardType, local);
        }
        catch
        {
            // 窗口正在切换显示器或关闭时坐标转换可能暂时不可用。
            CancelDrop();
        }
    }

    /// <summary>在网格内显示工具箱卡片的吸附预览。</summary>
    public void ShowDropPreview(string cardType, Point point)
    {
        if (!IsEditing || !new Rect(Bounds.Size).Contains(point)) { CancelDrop(); return; }
        var card = Children.FirstOrDefault(x => GetCardType(x) == cardType);
        if (card is null) { CancelDrop(); return; }
        var spec = HomeCardCatalog.Resolve(cardType);
        var span = new CardSize(spec.DefaultColumnSpan, spec.DefaultRowSpan);
        var column = Math.Clamp((int)Math.Round(point.X / Math.Max(1, _cell.Width + ColumnGap)), 0, Math.Max(0, Columns - span.ColumnSpan));
        var row = Math.Clamp((int)Math.Round(point.Y / Math.Max(1, _cell.Height + RowGap)), 0, Math.Max(0, Rows - span.RowSpan));
        var placement = HomeCardPlacer.Place(CaptureLayout().Cards, Columns, Rows, spec, column, row, GetCardId(card));
        if (!placement.Success) { CancelDrop(); return; }
        _dropType = cardType;
        _dropPlacement = (placement.Column, placement.Row, placement.ColumnSpan, placement.RowSpan);
        _dropPreviewVisible = true;
        _dropPreview.IsVisible = true;
        InvalidateArrange();
    }

    /// <summary>提交工具箱拖拽，复用同一套落位规则并保存布局。</summary>
    public bool CommitDrop(string cardType)
    {
        if (!_dropPreviewVisible || _dropType != cardType) return false;
        var card = Children.FirstOrDefault(x => GetCardType(x) == cardType);
        if (card is null) return false;
        var placement = HomeCardPlacer.Place(CaptureLayout().Cards, Columns, Rows,
            HomeCardCatalog.Resolve(cardType), _dropPlacement.Column, _dropPlacement.Row, GetCardId(card));
        if (!placement.Success) return false;
        ApplyPlacement(card, placement);
        card.IsVisible = true;
        foreach (var shift in placement.Displaced ?? [])
            if (Children.FirstOrDefault(x => GetCardId(x) == shift.Id) is { } moved)
            {
                SetColumn(moved, shift.Column); SetRow(moved, shift.Row);
                SetColumnSpan(moved, shift.ColumnSpan); SetRowSpan(moved, shift.RowSpan);
            }
        SelectCard(GetCardId(card)!);
        CancelDrop();
        LayoutChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public void CancelDrop()
    {
        _dropPreviewVisible = false;
        _dropPreview.IsVisible = false;
        _dropType = null;
        InvalidateMeasure(); InvalidateVisual();
    }

    public bool IsScreenPointInside(PixelPoint screenPoint)
    {
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return false;
        try
        {
            var point = top.PointToClient(screenPoint);
            var origin = this.TranslatePoint(new Point(0, 0), top);
            return origin is { } p && point.X >= p.X && point.Y >= p.Y
                && point.X <= p.X + Bounds.Width && point.Y <= p.Y + Bounds.Height;
        }
        catch
        {
            return false;
        }
    }
    private void OnPointerPressed(object? sender, PointerEventArgs e)
    {
        var card = FindCard(e.Source as Visual);
        if (card is null) return;
        SelectCard(GetCardId(card)!);
        if (_editLayers.TryGetValue(card, out var editLayer) && e.Source is Visual source &&
            (ReferenceEquals(source, editLayer.SizeButton) || source.GetVisualAncestors().Contains(editLayer.SizeButton))) return;
        if (!IsEditing || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _dragged = card;
        _originalCell = (GetColumn(card), GetRow(card));
        _dragStart = e.GetPosition(this);
        _grabOffset = new Point(_dragStart.X - card.Bounds.X, _dragStart.Y - card.Bounds.Y);
        _dragStarted = false;
        _dragPointer = e.Pointer;
        e.Pointer.Capture(this);
        e.Handled = true;
    }
    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_dragged is null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        var point = e.GetPosition(this);
        var movement = point - _dragStart;
        if (!_dragStarted && movement.X * movement.X + movement.Y * movement.Y < 36) return;
        _dragStarted = true;
        var cell = HomeGridMath.SnapCell(point.X - _grabOffset.X, point.Y - _grabOffset.Y, _cell.Width, _cell.Height, ColumnGap, RowGap, GetColumnSpan(_dragged), GetRowSpan(_dragged), Columns);
        SetColumn(_dragged, cell.Column); SetRow(_dragged, Math.Clamp(cell.Row, 0, Math.Max(0, Rows - GetRowSpan(_dragged))));
        InvalidateMeasure(); InvalidateVisual(); e.Handled = true;
    }
    private void OnPointerReleased(object? sender, PointerEventArgs e)
    {
        if (_dragged is null) return;
        // Capture(null) raises CaptureLost synchronously. Detach the drag state first
        // so that normal release cannot be mistaken for cancellation.
        var card = _dragged;
        var originCell = _originalCell;
        var didDrag = _dragStarted;
        _dragged = null;
        _originalCell = null;
        _dragStarted = false;
        _dragPointer = null;
        e.Pointer.Capture(null);
        var finalPoint = e.GetPosition(this);
        var targetCell = HomeGridMath.SnapCell(finalPoint.X - _grabOffset.X, finalPoint.Y - _grabOffset.Y,
            _cell.Width, _cell.Height, ColumnGap, RowGap, GetColumnSpan(card), GetRowSpan(card), Columns);
        var targetColumn = targetCell.Column;
        var targetRow = Math.Clamp(targetCell.Row, 0, Math.Max(0, Rows - GetRowSpan(card)));
        if (originCell is { } origin) { SetColumn(card, origin.Column); SetRow(card, origin.Row); }
        if (!didDrag || !new Rect(Bounds.Size).Contains(e.GetPosition(this)))
        {
            InvalidateMeasure();
            e.Handled = true;
            return;
        }
        var placement = HomeCardPlacer.Place(CaptureLayout().Cards, Columns, Rows, HomeCardCatalog.Resolve(GetCardType(card)), targetColumn, targetRow, GetCardId(card), new CardSize(GetColumnSpan(card), GetRowSpan(card)));
        if (placement.Success)
        {
            ApplyPlacement(card, placement);
            foreach (var shift in placement.Displaced ?? [])
                if (Children.FirstOrDefault(c => GetCardId(c) == shift.Id) is { } moved)
                { SetColumn(moved, shift.Column); SetRow(moved, shift.Row); SetColumnSpan(moved, shift.ColumnSpan); SetRowSpan(moved, shift.RowSpan); }
            LayoutChanged?.Invoke(this, EventArgs.Empty);
        }
        InvalidateMeasure(); InvalidateVisual(); e.Handled = true;
    }
    private void OnPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
        => CancelCardDrag();
    private void CancelCardDrag()
    {
        if (_dragged is { } card && _originalCell is { } origin) { SetColumn(card, origin.Column); SetRow(card, origin.Row); }
        var pointer = _dragPointer;
        _dragged = null; _originalCell = null; _dragStarted = false; _dragPointer = null;
        pointer?.Capture(null);
        InvalidateMeasure();
    }
    private (double Width, double Height) Metrics(Size size) => (Math.Max(1, (size.Width - Math.Max(0, Columns - 1) * ColumnGap) / Math.Max(1, Columns)), Math.Max(1, (size.Height - Math.Max(0, Rows - 1) * RowGap) / Math.Max(1, Rows)));
    private void UpdateSelectionStyle()
    {
        foreach (var child in Children.OfType<Border>())
        {
            if (ReferenceEquals(child, _dropPreview)) continue;
            child.Classes.Set("layoutSelected", IsEditing && ReferenceEquals(child, SelectedCard));
            child.Classes.Set("layoutEditing", IsEditing);
        }
    }
    private double WidthFor(Control c) => Math.Max(0, GetColumnSpan(c) * _cell.Width + (GetColumnSpan(c) - 1) * ColumnGap);
    private double HeightFor(Control c) => Math.Max(0, GetRowSpan(c) * _cell.Height + (GetRowSpan(c) - 1) * RowGap);
    private static void ApplyPlacement(Control c, HomeCardPlacement p) { SetColumn(c, p.Column); SetRow(c, p.Row); SetColumnSpan(c, p.ColumnSpan); SetRowSpan(c, p.RowSpan); }
    private void SynchronizeEditLayers()
    {
        foreach (var pair in _editLayers.ToArray())
            if (!Children.Contains(pair.Key)) { Children.Remove(pair.Value); _editLayers.Remove(pair.Key); }
        if (IsEditing)
            foreach (var card in Children.Where(c => GetCardId(c) is not null).ToArray())
                if (!_editLayers.ContainsKey(card))
                {
                    var layer = new CardEditOverlay(this, card);
                    _editLayers.Add(card, layer);
                    Children.Add(layer);
                }
        foreach (var layer in _editLayers.Values) layer.IsVisible = IsEditing && layer.Card.IsVisible;
        InvalidateMeasure();
    }
    private static Control? FindCard(Visual? visual)
    {
        for (var n = visual; n is not null; n = n.GetVisualParent())
        {
            if (n is CardEditOverlay layer) return layer.Card;
            if (n is Control c && GetCardId(c) is not null) return c;
        }
        return null;
    }
    public static string? GetCardId(Control c) => c.GetValue(CardIdProperty);
    public static void SetCardId(Control c, string? v) => c.SetValue(CardIdProperty, v);
    public static string? GetCardType(Control c) => c.GetValue(CardTypeProperty);
    public static void SetCardType(Control c, string? v) => c.SetValue(CardTypeProperty, v);
    public static int GetColumn(Control c) => c.GetValue(ColumnProperty);
    public static void SetColumn(Control c, int v) => c.SetValue(ColumnProperty, v);
    public static int GetRow(Control c) => c.GetValue(RowProperty);
    public static void SetRow(Control c, int v) => c.SetValue(RowProperty, v);
    public static int GetColumnSpan(Control c) => c.GetValue(ColumnSpanProperty);
    public static void SetColumnSpan(Control c, int v) => c.SetValue(ColumnSpanProperty, v);
    public static int GetRowSpan(Control c) => c.GetValue(RowSpanProperty);
    public static void SetRowSpan(Control c, int v) => c.SetValue(RowSpanProperty, v);
}
