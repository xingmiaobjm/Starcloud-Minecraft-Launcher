using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Layout;
using Stellaria.Controls.Animations;

namespace Starcloud.App.Views.Dialogs;

public enum DialogResult { None, Primary, Secondary }
public enum DialogButton { None, Primary, Secondary, Close }
public sealed class DialogButtonClickEventArgs : EventArgs
{
    public bool Cancel { get; set; }
}

/// <summary>A real Avalonia dialog window. ShowAsync completes on Closed, including title-bar dismissal.</summary>
public partial class ThemedDialog : Window
{
    public static readonly StyledProperty<string?> PrimaryButtonTextProperty = AvaloniaProperty.Register<ThemedDialog, string?>(nameof(PrimaryButtonText));
    public static readonly StyledProperty<string?> SecondaryButtonTextProperty = AvaloniaProperty.Register<ThemedDialog, string?>(nameof(SecondaryButtonText));
    public static readonly StyledProperty<string?> CloseButtonTextProperty = AvaloniaProperty.Register<ThemedDialog, string?>(nameof(CloseButtonText));
    public static readonly StyledProperty<bool> IsPrimaryButtonEnabledProperty = AvaloniaProperty.Register<ThemedDialog, bool>(nameof(IsPrimaryButtonEnabled), true);
    public static readonly StyledProperty<bool> IsSecondaryButtonEnabledProperty = AvaloniaProperty.Register<ThemedDialog, bool>(nameof(IsSecondaryButtonEnabled), true);
    public static readonly StyledProperty<DialogButton> DefaultButtonProperty = AvaloniaProperty.Register<ThemedDialog, DialogButton>(nameof(DefaultButton));
    public string? PrimaryButtonText { get => GetValue(PrimaryButtonTextProperty); set => SetValue(PrimaryButtonTextProperty, value); }
    public string? SecondaryButtonText { get => GetValue(SecondaryButtonTextProperty); set => SetValue(SecondaryButtonTextProperty, value); }
    public string? CloseButtonText { get => GetValue(CloseButtonTextProperty); set => SetValue(CloseButtonTextProperty, value); }
    public bool IsPrimaryButtonEnabled { get => GetValue(IsPrimaryButtonEnabledProperty); set => SetValue(IsPrimaryButtonEnabledProperty, value); }
    public bool IsSecondaryButtonEnabled { get => GetValue(IsSecondaryButtonEnabledProperty); set => SetValue(IsSecondaryButtonEnabledProperty, value); }
    public DialogButton DefaultButton { get => GetValue(DefaultButtonProperty); set => SetValue(DefaultButtonProperty, value); }
    public event EventHandler<DialogButtonClickEventArgs>? PrimaryButtonClick;
    public event EventHandler<DialogButtonClickEventArgs>? SecondaryButtonClick;
    public event EventHandler<DialogButtonClickEventArgs>? CloseButtonClick;
    private TaskCompletionSource<DialogResult>? _completion;
    private DialogResult _result;
    private Button? _primary, _secondary, _close;
    private StackPanel? _buttons;
    private Control? _dialogRoot;
    private bool _shown;

    public ThemedDialog()
    {
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
    }

    /// <summary>A null owner uses a visible desktop main window when available. Otherwise awaits an unowned window.</summary>
    public async Task<DialogResult> ShowAsync(Window? owner = null)
    {
        if (_shown) throw new InvalidOperationException("Create a new dialog for each presentation.");
        _shown = true;
        _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        owner ??= (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow is { IsVisible: true } main ? main : null;
        if (ReferenceEquals(owner, this)) throw new ArgumentException("A dialog cannot own itself.", nameof(owner));
        if (owner is { IsVisible: false }) throw new ArgumentException("The dialog owner must be visible.", nameof(owner));
        if (owner is not null) RequestedThemeVariant = owner.ActualThemeVariant;
        AddButtonBar();
        if (owner is not null) await ShowDialog<DialogResult>(owner);
        else Show();
        return await _completion.Task;
    }

    public void CloseWithResult(DialogResult result)
    {
        _result = result;
        Close(result);
    }

    private void AddButtonBar()
    {
        var body = Content;
        Content = null;
        _primary = MakeButton("ThemedDialogPrimaryButton", DialogButton.Primary);
        _secondary = MakeButton("ThemedDialogSecondaryButton", DialogButton.Secondary);
        _close = MakeButton("ThemedDialogCloseButton", DialogButton.Close);
        _primary.Classes.Add("accent");
        _buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(20, 12) };
        _buttons.Children.Add(_primary);
        _buttons.Children.Add(_secondary);
        _buttons.Children.Add(_close);
        var grid = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
        grid.Children.Add(new ContentControl { Content = body, HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch });
        Grid.SetRow(_buttons, 1);
        grid.Children.Add(_buttons);
        Content = grid;
        // 弹层入场：轻微上移 + 0.96 → 1（WinUI ContentDialog 观感）。
        grid.Opacity = 0;
        _dialogRoot = grid;
        Opened -= OnDialogOpened;
        Opened += OnDialogOpened;
        UpdateButtons();
    }

    private void OnDialogOpened(object? sender, EventArgs e)
    {
        if (_dialogRoot is not null)
        {
            _ = StellariaAnim.EnterAsync(_dialogRoot, MotionPresets.PopCenter);
        }
    }

    private Button MakeButton(string name, DialogButton kind)
    {
        var button = new Button { Name = name, MinWidth = 96, HorizontalContentAlignment = HorizontalAlignment.Center };
        button.Click += (_, _) =>
        {
            var args = new DialogButtonClickEventArgs();
            switch (kind)
            {
                case DialogButton.Primary: PrimaryButtonClick?.Invoke(this, args); break;
                case DialogButton.Secondary: SecondaryButtonClick?.Invoke(this, args); break;
                case DialogButton.Close: CloseButtonClick?.Invoke(this, args); break;
            }
            if (!args.Cancel) CloseWithResult(kind switch { DialogButton.Primary => DialogResult.Primary, DialogButton.Secondary => DialogResult.Secondary, _ => DialogResult.None });
        };
        return button;
    }

    private void UpdateButtons()
    {
        if (_primary is null || _secondary is null || _close is null || _buttons is null) return;
        _primary.Content = PrimaryButtonText;
        _primary.IsVisible = !string.IsNullOrWhiteSpace(PrimaryButtonText);
        _primary.IsEnabled = IsPrimaryButtonEnabled;
        _primary.IsDefault = DefaultButton == DialogButton.Primary;
        _secondary.Content = SecondaryButtonText;
        _secondary.IsVisible = !string.IsNullOrWhiteSpace(SecondaryButtonText);
        _secondary.IsEnabled = IsSecondaryButtonEnabled;
        _secondary.IsDefault = DefaultButton == DialogButton.Secondary;
        _close.Content = CloseButtonText;
        _close.IsVisible = !string.IsNullOrWhiteSpace(CloseButtonText);
        _close.IsDefault = DefaultButton == DialogButton.Close;
        _buttons.IsVisible = _primary.IsVisible || _secondary.IsVisible || _close.IsVisible;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == PrimaryButtonTextProperty || change.Property == SecondaryButtonTextProperty || change.Property == CloseButtonTextProperty || change.Property == IsPrimaryButtonEnabledProperty || change.Property == IsSecondaryButtonEnabledProperty || change.Property == DefaultButtonProperty) UpdateButtons();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && !e.Handled)
        {
            var args = new DialogButtonClickEventArgs();
            CloseButtonClick?.Invoke(this, args);
            if (!args.Cancel) CloseWithResult(DialogResult.None);
            e.Handled = true;
        }
        base.OnKeyDown(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        _completion?.TrySetResult(_result);
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel) _result = DialogResult.None;
    }
}
