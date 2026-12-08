using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Starcloud.Core.Services;
using global::Stellaria.Controls.Controls;

namespace Starcloud.App.Views.Dialogs;

/// <summary>Displays a device challenge. The account workflow owns polling and cancellation.</summary>
public partial class MsLoginWindow : Window
{
    private MicrosoftAuthService.DeviceCodeInfo? _challenge;
    private bool _completed;
    public event EventHandler? CancelRequested;
    public MsLoginWindow()
    {
        AvaloniaXamlLoader.Load(this);
        // 无边框：标题区可拖动，取消按钮负责关闭。
        WindowDecorations = WindowDecorations.None;
        Background = Brushes.Transparent;
        TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };
        DialogDragHelper.Attach(this, this.FindControl<StackPanel>("HeaderPanel")!);
    }
    public MsLoginWindow(MicrosoftAuthService.DeviceCodeInfo challenge) : this() => SetChallenge(challenge);

    public void SetChallenge(MicrosoftAuthService.DeviceCodeInfo challenge)
    {
        if (!Uri.TryCreate(challenge.VerificationUri, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            throw new ArgumentException("微软返回的验证网址无效。", nameof(challenge));
        _challenge = challenge;
        this.FindControl<SelectableTextBlock>("CodeText")!.Text = challenge.UserCode;
        this.FindControl<SelectableTextBlock>("VerificationUriText")!.Text = challenge.VerificationUri;
        this.FindControl<Button>("BrowserButton")!.IsEnabled = true;
        this.FindControl<Button>("CopyButton")!.IsEnabled = true;
        SetStatus("请在浏览器中完成授权，正在等待微软确认…");
    }
    public void SetStatus(string message) => this.FindControl<TextBlock>("StatusText")!.Text = message;
    public void Complete() { _completed = true; Close(); }
    private async void Browser_Click(object? sender, RoutedEventArgs e)
    {
        if (_challenge is not { } code) return;
        try
        {
            if (Clipboard is { } clipboard) await clipboard.SetTextAsync(code.UserCode);
            if (!await Launcher.LaunchUriAsync(new Uri(code.VerificationUri))) SetStatus("无法打开浏览器，请复制上方网址并手动访问。");
        }
        catch (Exception ex) { SetStatus($"打开验证网站失败：{ex.Message}"); }
    }
    private async void Copy_Click(object? sender, RoutedEventArgs e)
    {
        if (_challenge is not { } code) return;
        try
        {
            if (Clipboard is not { } clipboard) { SetStatus("剪贴板不可用，请手动选择并复制设备码。"); return; }
            await clipboard.SetTextAsync(code.UserCode);
            SetStatus("设备码已复制，请在微软验证网站中输入。");
        }
        catch (Exception ex) { SetStatus($"复制失败：{ex.Message}"); }
    }
    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close();
    protected override void OnClosed(EventArgs e)
    {
        this.FindControl<ProgressRing>("WaitRing")!.IsIndeterminate = false;
        if (!_completed) CancelRequested?.Invoke(this, EventArgs.Empty);
        base.OnClosed(e);
    }
}
