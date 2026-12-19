using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Starcloud.App.Services;
using global::Stellaria.Controls.Animations;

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
        ShowInTaskbar = false;
        // 无边框：窗口只剩自绘圆角卡片，标题区可拖动，右上角为关闭按钮。
        WindowDecorations = WindowDecorations.None;
        Background = Brushes.Transparent;
        TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };
    }

    /// <summary>A null owner uses a visible desktop main window when available. Otherwise awaits an unowned window.</summary>
    public async Task<DialogResult> ShowAsync(Window? owner = null)
    {
        if (_shown) throw new InvalidOperationException("Create a new dialog for each presentation.");
        _shown = true;
        // 子类 XAML 可能给窗口设置不透明背景；无边框窗口必须保持透明，
        // 否则圆角外的 24px 投影区会变成一块实色。
        Background = Brushes.Transparent;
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

        var bodyHost = new ContentControl
        {
            Content = body,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
        };
        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        grid.Children.Add(BuildTitleBar());
        Grid.SetRow(bodyHost, 1);
        grid.Children.Add(bodyHost);
        Grid.SetRow(_buttons, 2);
        grid.Children.Add(_buttons);

        // 透明窗口 + 自绘圆角边框：外圈留出投影空间，窗口本身没有系统边框。
        var frame = new Border { Margin = new Thickness(24), Child = grid };
        frame.Classes.Add("dialogFrame");
        Content = frame;
        // 弹层入场：轻微上移 + 0.96 → 1（WinUI ContentDialog 观感）。
        frame.Opacity = 0;
        _dialogRoot = frame;
        Opened -= OnDialogOpened;
        Opened += OnDialogOpened;
        UpdateButtons();
    }

    private Grid BuildTitleBar()
    {
        var title = new TextBlock
        {
            Text = Title ?? "",
            FontSize = 14,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var close = new Button
        {
            Width = 32,
            Height = 32,
            Padding = new Thickness(0),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Content = new PathIcon
            {
                Width = 10,
                Height = 10,
                Data = Geometry.Parse("M0,0 H1.2 L10,8.8 V10 H8.8 L0,1.2 Z M8.8,0 H10 V1.2 L1.2,10 H0 V8.8 Z"),
            },
        };
        close.Classes.Add("subtle");
        ToolTip.SetTip(close, "关闭");
        close.Click += (_, _) =>
        {
            var args = new DialogButtonClickEventArgs();
            CloseButtonClick?.Invoke(this, args);
            if (!args.Cancel) CloseWithResult(DialogResult.None);
        };

        var bar = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Margin = new Thickness(20, 8, 8, 0),
            // 透明背景让整条标题栏可拖动（空面板默认不参与命中测试）。
            Background = Brushes.Transparent,
        };
        bar.Children.Add(title);
        Grid.SetColumn(close, 1);
        bar.Children.Add(close);
        DialogDragHelper.Attach(this, bar);
        return bar;
    }

    private void OnDialogOpened(object? sender, EventArgs e)
    {
        if (_dialogRoot is not null)
        {
            _ = StellariaAnim.EnterAsync(
                _dialogRoot,
                MotionPresets.PopCenter.With(duration: UiMotion.Scale(MotionPresets.PopCenter.Duration)));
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

/// <summary>确认弹窗的共用构造：各页面只管文案，按钮布局保持一致。</summary>
internal static class ConfirmDialog
{
    public static ThemedDialog Create(string title, string message, string primary, bool destructive = false, double maxWidth = 460)
        => new()
        {
            Title = title,
            PrimaryButtonText = primary,
            CloseButtonText = "取消",
            DefaultButton = destructive ? DialogButton.Close : DialogButton.Primary,
            Content = new TextBlock
            {
                Text = message,
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = maxWidth,
                Margin = new Thickness(24),
            },
        };

    public static async Task<bool> ShowAsync(Window? owner, string title, string message, string primary, bool destructive = false, double maxWidth = 460)
        => await Create(title, message, primary, destructive, maxWidth).ShowAsync(owner) == DialogResult.Primary;
}
