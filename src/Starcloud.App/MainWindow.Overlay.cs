using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Avalonia.Threading;

namespace Starcloud.App;

public partial class MainWindow
{
    private Panel? _overlayParent;
    private int _overlayIndex;
    private object? _overlayLocalDataContext;
    private bool _overlayHasLocalDataContext;
    private IInputElement? _overlayPreviousFocus;
    private Control? _overlayInitialFocus;
    private Action? _dismissOverlay;

    internal bool TryShowOverlay(Control overlay, Action dismiss, Control initialFocus)
    {
        var host = this.FindControl<ContentControl>("ModalOverlayHost")!;
        // Reject before detaching anything: an occupied host must leave the caller's tree intact.
        if (host.Content is not null || overlay.Parent is not Panel parent) return false;
        _overlayParent = parent;
        _overlayIndex = parent.Children.IndexOf(overlay);
        _overlayHasLocalDataContext = overlay.IsSet(DataContextProperty);
        _overlayLocalDataContext = _overlayHasLocalDataContext ? overlay.DataContext : null;
        _overlayPreviousFocus = FocusManager?.GetFocusedElement();
        _overlayInitialFocus = initialFocus;
        _dismissOverlay = dismiss;
        var dataContext = overlay.DataContext;
        parent.Children.Remove(overlay);
        overlay.DataContext = dataContext;
        host.Content = overlay;
        overlay.IsVisible = true;
        host.IsVisible = true;
        AddHandler(KeyDownEvent, Overlay_KeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(GotFocusEvent, Overlay_GotFocus);
        // The host has just been attached and may not have a platform focus scope yet.
        // Retry on the UI queue so both native and headless backends receive the focus.
        initialFocus.Focus(NavigationMethod.Unspecified);
        Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(host.Content, overlay) && overlay.IsEffectivelyVisible)
                initialFocus.Focus(NavigationMethod.Unspecified);
        }, DispatcherPriority.Input);
        return true;
    }

    internal void HideOverlay(Control overlay)
    {
        var host = this.FindControl<ContentControl>("ModalOverlayHost")!;
        if (!ReferenceEquals(host.Content, overlay)) return;
        RemoveHandler(KeyDownEvent, Overlay_KeyDown);
        RemoveHandler(GotFocusEvent, Overlay_GotFocus);
        var previousFocus = _overlayPreviousFocus;
        var parent = _overlayParent;
        var index = _overlayIndex;
        var localDataContext = _overlayLocalDataContext;
        _dismissOverlay = null;
        _overlayInitialFocus = null;
        _overlayPreviousFocus = null;
        _overlayParent = null;
        _overlayLocalDataContext = null;
        overlay.IsVisible = false;
        host.IsVisible = false;
        host.Content = null;
        parent?.Children.Insert(Math.Min(index, parent.Children.Count), overlay);
        if (!_overlayHasLocalDataContext) overlay.ClearValue(DataContextProperty);
        else overlay.DataContext = localDataContext;
        _overlayHasLocalDataContext = false;
        if (previousFocus is Control control && control.IsEffectivelyVisible && control.IsEffectivelyEnabled
            && ReferenceEquals(TopLevel.GetTopLevel(control), this))
            control.Focus(NavigationMethod.Unspecified);
    }

    private void Overlay_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        _dismissOverlay?.Invoke();
    }

    private void Overlay_GotFocus(object? sender, FocusChangedEventArgs e)
    {
        var host = this.FindControl<ContentControl>("ModalOverlayHost")!;
        if (e.Source is Visual focused && !host.IsVisualAncestorOf(focused))
            _overlayInitialFocus?.Focus(NavigationMethod.Unspecified);
    }
}
