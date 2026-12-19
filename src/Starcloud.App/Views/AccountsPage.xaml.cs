using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Starcloud.App.Services;
using Starcloud.App.Views.Controls;
using Starcloud.App.ViewModels;
using Starcloud.App.Views.Dialogs;
using Starcloud.Core.Services;

namespace Starcloud.App.Views;

public partial class AccountsPage : UserControl
{
    private readonly StarcloudAccountWorkspaceViewModel _model = new();
    private readonly ContentControl _host;
    private readonly Control _list;
    private CancellationTokenSource? _starcloudLogin;
    private DeviceCodeTicket? _deviceTicket;

    public AccountsPage()
    {
        AvaloniaXamlLoader.Load(this);
        DataContext = _model;
        _host = this.FindControl<ContentControl>("AccountPageHost")!;
        _list = this.FindControl<Grid>("AccountListContent")!;
        Loaded += async (_, _) =>
        {
            if (ReferenceEquals(_host.Content, _list)) await RefreshAsync();
            ShowSkinHintOnce();
        };
        Unloaded += (_, _) => { _starcloudLogin?.Cancel(); _model.Dispose(); };
    }

    /// <summary>首次进入账户界面时提示本地皮肤的作用范围。</summary>
    private void ShowSkinHintOnce()
    {
        try
        {
            if (AppServices.Instance.Settings.AccountSkinHintShown) return;
            if (this.FindControl<Grid>("SkinHintDialog") is { } dialog) dialog.IsVisible = true;
        }
        catch (InvalidOperationException) { }
    }

    private async void DismissSkinHint_Click(object? sender, RoutedEventArgs e)
    {
        if (this.FindControl<Grid>("SkinHintDialog") is { } dialog) dialog.IsVisible = false;
        try { await AppServices.Instance.SettingsStore.UpdateAsync(s => s.AccountSkinHintShown = true); }
        catch (Exception) { }
    }

    public async Task RefreshAsync()
    {
        await _model.RefreshAsync();
        if (string.IsNullOrWhiteSpace(_model.ErrorText)) return;
        if (await ErrorDialog.ShowForAsync(this, "读取账户失败", _model.ErrorText!))
            await RefreshAsync();
    }

    public void NavigateToAddAccount(string kind = "microsoft")
    {
        var page = new AccountAddPage(kind);
        page.BackRequested += (_, _) => ReturnToList(null);
        page.AccountSaved += (_, message) => ReturnToList(message);
        _host.Content = page;
    }

    public void NavigateToAccountDetail(string uuid)
    {
        var page = new AccountDetailPage(uuid);
        page.BackRequested += (_, _) => ReturnToList(null);
        page.AccountRemoved += (_, message) => ReturnToList(message);
        page.ReauthenticateRequested += (_, kind) => NavigateToAddAccount(kind);
        _host.Content = page;
    }

    private async void ReturnToList(string? status)
    {
        _host.Content = _list;
        if (status is not null) Toast.Show(status);
        await RefreshAsync();
    }

    private async void Refresh_Click(object? sender, RoutedEventArgs e) => await RefreshAsync();
    private void AddAccount_Click(object? sender, RoutedEventArgs e) => NavigateToAddAccount();
    private void Account_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string uuid }) NavigateToAccountDetail(uuid);
    }

    private async void SetDefault_Click(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not Button { Tag: string uuid } button) return;
        button.IsEnabled = false;
        try { await StarcloudAccountWorkspaceViewModel.SetDefaultAsync(uuid); await RefreshAsync(); }
        catch (Exception ex) { _model.ErrorText = ex.Message; Toast.Show(ex.Message, ToastKind.Error); }
        finally { button.IsEnabled = true; }
    }

    private T Find<T>(string name) where T : Control => this.FindControl<T>(name)!;
    private async void ScLogin_Click(object? sender, RoutedEventArgs e)
    {
        Find<TextBlock>("ScLoginError").Text = "";
        Find<Grid>("ScLoginDialog").IsVisible = true;
        await StartDeviceLoginAsync();
    }

    private void CancelScLogin_Click(object? sender, RoutedEventArgs e)
    {
        _starcloudLogin?.Cancel();
        Find<Grid>("ScLoginDialog").IsVisible = false;
        Find<TextBlock>("ScLoginStatusText").Text = "已取消登录。";
    }

    private async void SubmitScLogin_Click(object? sender, RoutedEventArgs e) => await StartDeviceLoginAsync();

    /// <summary>把设备码复制到剪贴板：浏览器授权页在另一台设备上打开时用得上。</summary>
    private async void CopyScCode_Click(object? sender, RoutedEventArgs e)
    {
        if (_deviceTicket is not { } ticket) return;
        if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        try
        {
            await clipboard.SetValueAsync(DataFormat.Text, ticket.UserCode);
            Find<TextBlock>("ScLoginStatusText").Text = "设备码已复制。";
        }
        catch (Exception ex) { Find<TextBlock>("ScLoginError").Text = $"复制失败：{ex.Message}"; }
    }

    /// <summary>重新用系统默认浏览器打开授权页（用户关掉浏览器后可以再点一次）。</summary>
    private void OpenScBrowser_Click(object? sender, RoutedEventArgs e)
    {
        if (_deviceTicket is not { } ticket) return;
        OpenInBrowser(ticket.VerificationUri);
    }

    /// <summary>
    /// 浏览器授权登录：申请设备码 → 用系统默认浏览器打开授权页 → 轮询到用户确认。
    /// 设备码过期或被拒绝后按钮变「重新获取设备码」，可原地重来。
    /// </summary>
    private async Task StartDeviceLoginAsync()
    {
        if (_starcloudLogin is not null) return;
        var cancellation = new CancellationTokenSource();
        _starcloudLogin = cancellation;
        _deviceTicket = null;
        Find<TextBlock>("ScLoginError").Text = "";
        Find<TextBlock>("ScUserCodeText").Text = "— — —";
        Find<TextBlock>("ScLoginStatusText").Text = "正在申请设备码…";
        Find<Button>("ScCopyCodeBtn").IsEnabled = false;
        Find<Button>("ScOpenBrowserBtn").IsEnabled = false;
        Find<Button>("ScSubmitLoginBtn").IsEnabled = false;
        Find<ProgressBar>("ScLoginProgress").IsVisible = true;
        try
        {
            await LauncherUi.Accounts.EnsureInitializedAsync();
            cancellation.Token.ThrowIfCancellationRequested();
            var ticket = await LauncherUi.Accounts.RequestStarcloudDeviceCodeAsync(ClientVersion, cancellation.Token);
            _deviceTicket = ticket;
            Find<TextBlock>("ScUserCodeText").Text = ticket.UserCode;
            Find<Button>("ScCopyCodeBtn").IsEnabled = true;
            Find<Button>("ScOpenBrowserBtn").IsEnabled = true;
            Find<TextBlock>("ScLoginStatusText").Text = "已打开浏览器，请确认授权；完成后本窗口会自动关闭。";
            OpenInBrowser(ticket.VerificationUri);

            var session = await LauncherUi.Accounts.PollStarcloudDeviceLoginAsync(ticket, cancellation.Token);
            Find<Grid>("ScLoginDialog").IsVisible = false;
            Toast.Show($"已登录 Starcloud ID：{session.DisplayName}");
            await RefreshAsync();
        }
        catch (OperationCanceledException)
        {
            if (Find<Grid>("ScLoginDialog").IsVisible)
                Find<TextBlock>("ScLoginError").Text = "登录已取消。";
        }
        catch (DeviceLoginException ex)
        {
            Find<TextBlock>("ScLoginError").Text = ex.Message;
            Find<TextBlock>("ScLoginStatusText").Text = "点「重新获取设备码」再试一次。";
        }
        catch (Exception ex)
        {
            Find<TextBlock>("ScLoginError").Text = ex.Message;
            Find<TextBlock>("ScLoginStatusText").Text = "点「重新获取设备码」再试一次。";
        }
        finally
        {
            _starcloudLogin = null;
            Find<Button>("ScSubmitLoginBtn").IsEnabled = true;
            Find<ProgressBar>("ScLoginProgress").IsVisible = false;
        }
    }

    /// <summary>客户端版本号，仅用于授权页展示，不参与鉴权。</summary>
    private static string ClientVersion =>
        typeof(AccountsPage).Assembly.GetName().Version?.ToString(3) ?? "";

    /// <summary>用系统默认浏览器打开授权页；打不开不算登录失败，用户仍可复制设备码手动打开。</summary>
    private void OpenInBrowser(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Find<TextBlock>("ScLoginError").Text = $"无法打开浏览器，请手动访问 {url}（{ex.Message}）";
        }
    }

    /// <summary>注册 Starcloud ID：成功注册后直接进入浏览器授权登录，不需要再填密码。</summary>
    private async void ScRegister_Click(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        var dialog = new RegisterDialog();
        if (await dialog.ShowAsync(owner) != DialogResult.Primary) return;
        Find<TextBlock>("ScLoginStatusText").Text = $"账号 {dialog.RegisteredId} 注册成功，继续在浏览器中完成登录。";
        await StartDeviceLoginAsync();
    }
    private async void ScLogout_Click(object? sender, RoutedEventArgs e)
    {
        // 破坏性操作用 Modal 二次确认，而不是在卡片里就地展开一块确认区。
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        var dialog = new ThemedDialog
        {
            Title = "退出 Starcloud ID",
            PrimaryButtonText = "退出登录",
            CloseButtonText = "取消",
            DefaultButton = DialogButton.Close, // 默认落在取消上，避免回车误退
            Content = new TextBlock
            {
                Text = "确定退出 Starcloud ID？本机会话凭据将被清除。",
                TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                MaxWidth = 360,
                Margin = new Thickness(20),
            },
        };
        if (await dialog.ShowAsync(owner) != DialogResult.Primary) return;
        try
        {
            LauncherUi.Accounts.LogoutStarcloud();
            Toast.Show("已退出 Starcloud ID。");
            await RefreshAsync();
        }
        catch (Exception ex) { _model.ErrorText = $"退出登录失败：{ex.Message}"; Toast.Show($"退出登录失败：{ex.Message}", ToastKind.Error); }
    }
}
