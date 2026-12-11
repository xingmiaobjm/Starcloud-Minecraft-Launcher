using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Starcloud.App.Services;
using Starcloud.App.Shell;
using Starcloud.App.ViewModels;
using Starcloud.Core.Services;

namespace Starcloud.App.Views;

public partial class AccountAddPage : UserControl
{
    private CancellationTokenSource? _login;
    private MicrosoftAuthService.DeviceCodeInfo? _deviceCode;
    private bool _busy;
    private readonly string _initialKind;

    public AccountAddPage() : this("microsoft") { }
    public AccountAddPage(string kind)
    {
        _initialKind = kind;
        AvaloniaXamlLoader.Load(this);
        this.FindControl<ListBox>("KindList")!.SelectedIndex = kind switch { "external" => 1, "offline" => 2, _ => 0 };
        RefreshOfflineTip();
        Unloaded += (_, _) => CancelLogin();
    }

    public event EventHandler? BackRequested;
    public event EventHandler<string>? AccountSaved;

    private T Find<T>(string name) where T : Control => this.FindControl<T>(name)!;
    private void Error(string? message)
    {
        Find<TextBlock>("ErrorText").Text = message;
        Find<Border>("ErrorPanel").IsVisible = !string.IsNullOrWhiteSpace(message);
    }
    private void SetBusy(bool busy)
    {
        _busy = busy;
        Find<ListBox>("KindList").IsEnabled = !busy;
        Find<Button>("MsLoginBtn").IsEnabled = !busy;
        Find<Button>("ExtLoginBtn").IsEnabled = !busy;
        Find<Button>("OfflineAddBtn").IsEnabled = !busy;
        Find<Button>("ExtCancelBtn").IsVisible = busy && Find<Border>("ExternalPanel").IsVisible;
        Find<TextBox>("ExtUrlBox").IsEnabled = !busy;
        Find<TextBox>("ExtNameBox").IsEnabled = !busy;
        Find<TextBox>("ExtPwdBox").IsEnabled = !busy;
    }
    private Border? _kindPanel;
    private async void Kind_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (this.FindControl<Border>("MsPanel") is not { } microsoft) return;
        if (this.FindControl<Border>("ExternalPanel") is not { } external) return;
        if (this.FindControl<Border>("OfflinePanel") is not { } offline) return;
        var kind = (Find<ListBox>("KindList").SelectedItem as ListBoxItem)?.Tag as string ?? _initialKind;
        var target = kind switch { "external" => external, "offline" => offline, _ => microsoft };
        var previous = _kindPanel;
        _kindPanel = target;
        Error(null);
        if (ReferenceEquals(target, previous)) return;

        if (previous is null)
        {
            microsoft.IsVisible = ReferenceEquals(target, microsoft);
            external.IsVisible = ReferenceEquals(target, external);
            offline.IsVisible = ReferenceEquals(target, offline);
            return;
        }

        foreach (var panel in new[] { microsoft, external, offline })
            if (!ReferenceEquals(panel, previous) && !ReferenceEquals(panel, target))
                panel.IsVisible = false;

        var order = new Border[] { microsoft, external, offline };
        await SectionTransition.PlayAsync(previous, target, forward: Array.IndexOf(order, target) > Array.IndexOf(order, previous));
    }
    private void Back_Click(object? sender, RoutedEventArgs e) { CancelLogin(); BackRequested?.Invoke(this, EventArgs.Empty); }
    private void CancelLogin_Click(object? sender, RoutedEventArgs e) => CancelLogin();
    private void CancelLogin() => _login?.Cancel();

    private async void MsLogin_Click(object? sender, RoutedEventArgs e)
    {
        if (_busy) return;
        SetBusy(true);
        Error(null);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMinutes(15));
        _login = cancellation;
        try
        {
            await LauncherUi.Accounts.EnsureInitializedAsync();
            var auth = new MicrosoftAuthService();
            Find<TextBlock>("MsStatus").Text = "正在向微软获取设备码…";
            _deviceCode = await auth.StartDeviceCodeAsync(cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            Find<SelectableTextBlock>("DeviceCodeText").Text = _deviceCode.UserCode;
            Find<SelectableTextBlock>("VerificationUriText").Text = _deviceCode.VerificationUri;
            Find<StackPanel>("DeviceCodePanel").IsVisible = true;
            Find<TextBlock>("MsStatus").Text = "请打开验证网站并完成授权，正在等待微软确认…";
            var interval = Math.Max(5, _deviceCode.Interval);
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(interval), cancellation.Token);
                var result = await auth.PollAsync(_deviceCode, cancellation.Token);
                cancellation.Token.ThrowIfCancellationRequested();
                if (result.State == "error") throw new InvalidOperationException(result.Message);
                if (result.State == "success" && result.Result is { } login)
                {
                    var account = await StarcloudAccountWorkspaceViewModel.SaveMicrosoftLoginAsync(login);
                    var lifetime = string.IsNullOrEmpty(login.RefreshToken) ? "（仅本次会话；微软未返回刷新凭据）" : "";
                    AccountSaved?.Invoke(this, $"Microsoft 账户已登录：{account.Username}{lifetime}");
                    return;
                }
                if (result.Message.Contains("降速", StringComparison.Ordinal)) interval += 5;
                Find<TextBlock>("MsStatus").Text = result.Message;
            }
        }
        catch (OperationCanceledException) { Find<TextBlock>("MsStatus").Text = "登录已取消或等待超时，请重新获取设备码。"; }
        catch (Exception ex) { Error($"Microsoft 登录失败：{ex.Message}"); Find<TextBlock>("MsStatus").Text = ""; }
        finally
        {
            _login = null;
            _deviceCode = null;
            Find<StackPanel>("DeviceCodePanel").IsVisible = false;
            SetBusy(false);
        }
    }

    private async void OpenVerification_Click(object? sender, RoutedEventArgs e)
    {
        if (_deviceCode is not { } code) return;
        try
        {
            var top = TopLevel.GetTopLevel(this) ?? throw new InvalidOperationException("无法访问系统浏览器。");
            if (top.Clipboard is not null) await top.Clipboard.SetTextAsync(code.UserCode);
            if (!Uri.TryCreate(code.VerificationUri, UriKind.Absolute, out var uri) || uri.Scheme != "https")
                throw new InvalidOperationException("微软返回的验证网址无效。");
            if (!await top.Launcher.LaunchUriAsync(uri)) throw new InvalidOperationException("无法打开浏览器，请复制上方网址并手动访问。");
        }
        catch (Exception ex) { Error(ex.Message); }
    }

    private async void External_Click(object? sender, RoutedEventArgs e) => await LoginExternalAsync();
    private async void External_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { e.Handled = true; await LoginExternalAsync(); }
    }
    private async Task LoginExternalAsync()
    {
        if (_busy) return;
        Error(null);
        var url = Find<TextBox>("ExtUrlBox").Text?.Trim() ?? "";
        var username = Find<TextBox>("ExtNameBox").Text?.Trim() ?? "";
        var password = Find<TextBox>("ExtPwdBox").Text ?? "";
        if (url.Length == 0 || username.Length == 0 || password.Length == 0) { Error("请填写认证服务器地址、用户名和密码。"); return; }
        SetBusy(true);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        _login = cancellation;
        try
        {
            await LauncherUi.Accounts.EnsureInitializedAsync();
            var yggdrasil = new YggdrasilService();
            Find<TextBlock>("ExtStatus").Text = "正在解析认证服务器并验证账户…";
            var server = await yggdrasil.ResolveServerAsync(url, cancellation.Token);
            var saved = LauncherUi.Accounts.Accounts.FirstOrDefault(a => a.Type == "external" &&
                a.Username == username && (a.ServerBase == server.Base || a.ServerAlias == url));
            var client = Guid.TryParse(saved?.ClientToken, out var parsed) ? parsed.ToString() : Guid.NewGuid().ToString();
            var login = await yggdrasil.AuthenticateAsync(server.Base, username, password, client, cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            var account = await StarcloudAccountWorkspaceViewModel.SaveExternalLoginAsync(server, url, login);
            AccountSaved?.Invoke(this, $"第三方账户已登录：{account.Username}");
            Find<TextBlock>("ExtStatus").Text = $"已登录：{account.Username}";
        }
        catch (OperationCanceledException) { Find<TextBlock>("ExtStatus").Text = "登录已取消或请求超时。"; }
        catch (Exception ex) { Error($"第三方登录失败：{ex.Message}"); Find<TextBlock>("ExtStatus").Text = ""; }
        finally { _login = null; Find<TextBox>("ExtPwdBox").Text = ""; SetBusy(false); }
    }

    private void OfflineName_TextChanged(object? sender, TextChangedEventArgs e) => RefreshOfflineTip();
    private void RefreshOfflineTip()
    {
        if (this.FindControl<TextBlock>("OfflineTip") is not { } tip) return;
        var name = Find<TextBox>("OfflineNameBox").Text?.Trim() ?? "";
        tip.Text = AccountStore.IsValidOfflineName(name)
            ? $"离线 UUID：{AccountStore.OfflineUuid(name)}（与其他启动器使用相同算法）"
            : "玩家名需为 3–16 位英文字母、数字或下划线。";
    }
    private async void OfflineAdd_Click(object? sender, RoutedEventArgs e) => await AddOfflineAsync();
    private async void Offline_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { e.Handled = true; await AddOfflineAsync(); }
    }
    private async Task AddOfflineAsync()
    {
        if (_busy) return;
        Error(null);
        var name = Find<TextBox>("OfflineNameBox").Text?.Trim() ?? "";
        if (!AccountStore.IsValidOfflineName(name)) { Error("用户名需为 3–16 位字母、数字或下划线。"); return; }
        SetBusy(true);
        try
        {
            var account = await StarcloudAccountWorkspaceViewModel.AddOfflineAsync(name);
            AccountSaved?.Invoke(this, $"离线账户已保存：{account.Username}");
        }
        catch (Exception ex) { Error($"添加失败：{ex.Message}"); }
        finally { SetBusy(false); }
    }
}
