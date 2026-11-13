using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Starcloud.App.Services;
using Starcloud.App.ViewModels;

namespace Starcloud.App.Views.Controls;

public partial class NovaChatView : UserControl
{
    private readonly TextBox _input;
    private readonly CheckBox _fullLog;
    private readonly ScrollViewer _scroll;
    private bool _attached, _scrollQueued;
    public NovaChatView() : this(NovaRuntime.Instance) { }
    public NovaChatView(NovaRuntime runtime)
    {
        Runtime = runtime;
        AvaloniaXamlLoader.Load(this);
        DataContext = runtime;
        _input = this.FindControl<TextBox>("InputBox")!;
        _fullLog = this.FindControl<CheckBox>("FullLogSwitch")!;
        _scroll = this.FindControl<ScrollViewer>("ChatScroll")!;
        AttachedToVisualTree += OnAttached;
        DetachedFromVisualTree += OnDetached;
    }
    public NovaRuntime Runtime { get; }
    private async void OnAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (_attached) return;
        _attached = true;
        Runtime.InputRequested += InputRequested;
        Runtime.MessageUpdated += MessageUpdated;
        ((INotifyCollectionChanged)Runtime.Messages).CollectionChanged += MessagesChanged;
        try { await Runtime.InitializeAsync(); }
        catch { /* Runtime exposes the initialization failure in ErrorText. */ }
        QueueScroll();
    }
    private void OnDetached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        _attached = false;
        Runtime.InputRequested -= InputRequested;
        Runtime.MessageUpdated -= MessageUpdated;
        ((INotifyCollectionChanged)Runtime.Messages).CollectionChanged -= MessagesChanged;
    }
    private void InputRequested(string text)
    { _input.Text = text; _input.Focus(); _input.CaretIndex = text.Length; }
    private void MessagesChanged(object? sender, NotifyCollectionChangedEventArgs e) => QueueScroll();
    private void MessageUpdated(NovaChatMessageViewModel message) => QueueScroll();
    private void QueueScroll()
    {
        if (!_attached || _scrollQueued) return;
        _scrollQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _scrollQueued = false;
            if (!_attached) return;
            _scroll.UpdateLayout();
            _scroll.ScrollToEnd();
        }, DispatcherPriority.Background);
    }
    private async Task SendAsync()
    {
        var text = _input.Text ?? "";
        if (Runtime.IsBusy || string.IsNullOrWhiteSpace(text)) return;
        _input.Text = "";
        if (!await Runtime.SendAsync(text, _fullLog.IsChecked == true)) _input.Text = text;
        _input.Focus();
    }
    private async void Send_Click(object? sender, RoutedEventArgs e) => await SendAsync();
    private async void InputBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || e.KeyModifiers.HasFlag(KeyModifiers.Shift)
            || e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Alt)) return;
        e.Handled = true;
        await SendAsync();
    }
    private void Stop_Click(object? sender, RoutedEventArgs e) => Runtime.CancelCurrent();
    private void Clear_Click(object? sender, RoutedEventArgs e) => Runtime.ClearConversation();
    private async void PlanConfirm_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: NovaChatMessageViewModel message }) await Runtime.ConfirmPlanAsync(message);
    }
    private void PlanCancel_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: NovaChatMessageViewModel message }) Runtime.CancelPlan(message);
    }
}

