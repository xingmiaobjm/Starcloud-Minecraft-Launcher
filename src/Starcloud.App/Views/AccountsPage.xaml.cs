using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Input;
using Starcloud.App.Services;
using Starcloud.App.ViewModels;

namespace Starcloud.App.Views;

public partial class AccountsPage : UserControl
{
    private readonly StarcloudAccountWorkspaceViewModel _model = new();
    private readonly ContentControl _host;
    private readonly Control _list;
    private CancellationTokenSource? _starcloudLogin;

    public AccountsPage()
    {
        AvaloniaXamlLoader.Load(this);
        DataContext = _model;
        _host = this.FindControl<ContentControl>("AccountPageHost")!;
        _list = this.FindControl<Grid>("AccountListContent")!;
        Loaded += async (_, _) => { if (ReferenceEquals(_host.Content, _list)) await RefreshAsync(); };
        Unloaded += (_, _) => { _starcloudLogin?.Cancel(); _model.Dispose(); };
    }

    public Task RefreshAsync() => _model.RefreshAsync();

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
        if (status is not null) _model.StatusText = status;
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
        catch (Exception ex) { _model.ErrorText = ex.Message; }
        finally { button.IsEnabled = true; }
    }

    private T Find<T>(string name) where T : Control => this.FindControl<T>(name)!;
    private void ScLogin_Click(object? sender, RoutedEventArgs e)
    {
        Find<TextBlock>("ScLoginError").Text = "";
        Find<Grid>("ScLoginDialog").IsVisible = true;
        Find<TextBox>("ScIdBox").Focus();
    }
    private void CancelScLogin_Click(object? sender, RoutedEventArgs e)
    {
        _starcloudLogin?.Cancel();
        Find<TextBox>("ScPasswordBox").Text = "";
        Find<Grid>("ScLoginDialog").IsVisible = false;
    }
    private async void ScPassword_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { e.Handled = true; await LoginStarcloudAsync(); }
        else if (e.Key == Key.Escape) { e.Handled = true; CancelScLogin_Click(sender, e); }
    }
    private async void SubmitScLogin_Click(object? sender, RoutedEventArgs e) => await LoginStarcloudAsync();
    private async Task LoginStarcloudAsync()
    {
        if (_starcloudLogin is not null) return;
        var id = Find<TextBox>("ScIdBox").Text?.Trim() ?? "";
        var password = Find<TextBox>("ScPasswordBox").Text ?? "";
        if (id.Length == 0 || password.Length == 0) { Find<TextBlock>("ScLoginError").Text = "请输入 Starcloud ID 和密码。"; return; }
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        _starcloudLogin = cancellation;
        Find<Button>("ScSubmitLoginBtn").IsEnabled = false;
        Find<TextBox>("ScIdBox").IsEnabled = false;
        Find<TextBox>("ScPasswordBox").IsEnabled = false;
        Find<ProgressBar>("ScLoginProgress").IsVisible = true;
        Find<TextBlock>("ScLoginError").Text = "";
        try
        {
            await AppServices.Instance.Runtime.EnsureInitializedAsync();
            cancellation.Token.ThrowIfCancellationRequested();
            await AppServices.Instance.StarcloudId.LoginAsync(id, password, cancellation.Token);
            Find<Grid>("ScLoginDialog").IsVisible = false;
            _model.StatusText = "已登录 Starcloud ID。";
            await RefreshAsync();
        }
        catch (OperationCanceledException) { Find<TextBlock>("ScLoginError").Text = "登录已取消或请求超时。"; }
        catch (Exception ex) { Find<TextBlock>("ScLoginError").Text = ex.Message; }
        finally
        {
            _starcloudLogin = null;
            Find<TextBox>("ScPasswordBox").Text = "";
            Find<TextBox>("ScIdBox").IsEnabled = true;
            Find<TextBox>("ScPasswordBox").IsEnabled = true;
            Find<Button>("ScSubmitLoginBtn").IsEnabled = true;
            Find<ProgressBar>("ScLoginProgress").IsVisible = false;
        }
    }
    private void ScLogout_Click(object? sender, RoutedEventArgs e) => Find<Border>("ScLogoutConfirmation").IsVisible = true;
    private void CancelScLogout_Click(object? sender, RoutedEventArgs e) => Find<Border>("ScLogoutConfirmation").IsVisible = false;
    private async void ConfirmScLogout_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            AppServices.Instance.StarcloudId.Logout();
            Find<Border>("ScLogoutConfirmation").IsVisible = false;
            _model.StatusText = "已退出 Starcloud ID。";
            await RefreshAsync();
        }
        catch (Exception ex) { _model.ErrorText = $"退出登录失败：{ex.Message}"; }
    }
}
