using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Starcloud.App.Services;

namespace Starcloud.App.Views.Dialogs;

/// <summary>
/// Starcloud ID 注册：ID / 邮箱 / 验证码 / 密码。
/// 验证码按服务端建议的冷却秒数倒计时；注册成功后由调用方用同一凭据直接登录。
/// </summary>
public sealed class RegisterDialog : ThemedDialog
{
    private readonly TextBox _id = new() { Watermark = "Starcloud ID", MaxLength = 64 };
    private readonly TextBox _email = new() { Watermark = "you@example.com", MaxLength = 254 };
    private readonly TextBox _code = new() { Watermark = "6 位数字", MaxLength = 6 };
    private readonly TextBox _password = new() { Watermark = "至少 6 位", PasswordChar = '●', MaxLength = 128 };
    private readonly Button _sendCode = new() { Content = "发送验证码", MinWidth = 104 };
    private readonly TextBlock _status = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap };
    private readonly ProgressBar _progress = new() { IsIndeterminate = true, Height = 2, IsVisible = false };
    private readonly CancellationTokenSource _lifetime = new();
    private bool _busy;

    public string RegisteredId => _id.Text?.Trim() ?? "";
    public string RegisteredPassword => _password.Text ?? "";

    public RegisterDialog()
    {
        Title = "注册 Starcloud ID";
        PrimaryButtonText = "注册";
        CloseButtonText = "取消";
        DefaultButton = DialogButton.Primary;
        MinWidth = 440;

        _sendCode.Click += SendCode_Click;
        PrimaryButtonClick += Register_Click;
        Closed += (_, _) =>
        {
            _lifetime.Cancel();
            _lifetime.Dispose();
        };

        var fields = new StackPanel { Spacing = 10, Margin = new Thickness(24, 20, 24, 12) };
        fields.Children.Add(new TextBlock
        {
            Text = "注册后即可使用邀请、时刻等在线功能；验证码会发到邮箱。",
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.7,
        });
        fields.Children.Add(Label("Starcloud ID"));
        fields.Children.Add(_id);
        fields.Children.Add(Label("邮箱"));
        fields.Children.Add(new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 8,
            Children =
            {
                _email,
                Place(_sendCode, 1),
            },
        });
        fields.Children.Add(Label("邮箱验证码"));
        fields.Children.Add(_code);
        fields.Children.Add(Label("密码"));
        fields.Children.Add(_password);
        fields.Children.Add(_status);
        fields.Children.Add(_progress);
        Content = fields;
    }

    private static TextBlock Label(string text) => new() { Text = text, FontSize = 12, Opacity = 0.72 };

    private static T Place<T>(T control, int column) where T : Control
    {
        Grid.SetColumn(control, column);
        return control;
    }

    private async void SendCode_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_busy) return;
        var email = _email.Text?.Trim() ?? "";
        _status.Foreground = null;
        _sendCode.IsEnabled = false;
        try
        {
            var cooldown = await LauncherUi.Accounts.SendStarcloudEmailCodeAsync(email, _lifetime.Token);
            _status.Text = "验证码已发送，请查收邮箱（含垃圾箱）。";
            for (var remaining = Math.Max(1, cooldown); remaining > 0; remaining--)
            {
                _sendCode.Content = $"{remaining}s 后重发";
                await Task.Delay(1000, _lifetime.Token);
            }
            _sendCode.Content = "重新发送";
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception ex)
        {
            _status.Text = ex.Message;
            _status.Foreground = new SolidColorBrush(Color.Parse("#D92D20"));
            _sendCode.Content = "发送验证码";
        }
        finally
        {
            if (!_lifetime.IsCancellationRequested) _sendCode.IsEnabled = true;
        }
    }

    private async void Register_Click(object? sender, DialogButtonClickEventArgs args)
    {
        args.Cancel = true; // 异步校验完成前不关窗
        if (_busy) return;
        SetBusy(true);
        _status.Foreground = null;
        try
        {
            await LauncherUi.Accounts.RegisterStarcloudAsync(
                RegisteredId, RegisteredPassword, _email.Text?.Trim() ?? "", _code.Text?.Trim() ?? "",
                _lifetime.Token);
            _status.Text = "注册成功，正在登录…";
            CloseWithResult(DialogResult.Primary);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception ex)
        {
            _status.Text = ex.Message;
            _status.Foreground = new SolidColorBrush(Color.Parse("#D92D20"));
            SetBusy(false);
        }
    }

    private void SetBusy(bool value)
    {
        _busy = value;
        IsPrimaryButtonEnabled = !value;
        IsSecondaryButtonEnabled = !value;
        _id.IsEnabled = _email.IsEnabled = _code.IsEnabled = _password.IsEnabled = !value;
        _sendCode.IsEnabled = !value;
        _progress.IsVisible = value;
    }
}
