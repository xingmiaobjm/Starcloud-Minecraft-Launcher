using Avalonia.Controls;
using Avalonia;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.Threading;
using Starcloud.App.Services;
using Starcloud.App.Services.Contracts;
using Starcloud.App.Shell;
using Starcloud.App.Views.Dialogs;
using Starcloud.Core.Services;

namespace Starcloud.App.Views;

public partial class FriendsPage : UserControl
{
    private readonly IFriendsServices _services;
    private readonly FriendsPageWorkspace _model;
    private bool _active;
    private bool _subscribed;
    private bool _restoringSelection;
    private Grid? _openOverlay;
    private MainWindow? _overlayWindow;
    public FriendsPage() : this(new AppNovaFriendsServices(AppServices.Instance)) { }

    internal FriendsPage(IFriendsServices services)
    {
        _services = services;
        _model = new FriendsPageWorkspace(() => services.Accounts.CurrentSession);
        AvaloniaXamlLoader.Load(this);
        DataContext = _model;
        Loaded += OnLoaded;
        Unloaded += (_, _) =>
        {
            CloseOverlay();
            _active = false;
            if (_subscribed) { _services.Accounts.SessionChanged -= OnSessionChanged; _subscribed = false; }
            _model.Pause();
            Find<TextBox>("MessageInput").Text = "";
            Find<Grid>("AddFriendPanel").IsVisible = false;
            Find<Grid>("RequestsPanel").IsVisible = false;
        };
    }

    private T Find<T>(string name) where T : Control => this.FindControl<T>(name)!;
    private async void OnLoaded(object? sender, RoutedEventArgs e)
    {
        _active = true;
        try
        {
            await _services.Accounts.EnsureInitializedAsync();
            if (!_active) return;
            if (!_subscribed) { _services.Accounts.SessionChanged += OnSessionChanged; _subscribed = true; }
            await RefreshAsync();
        }
        catch (Exception ex) { LauncherUi.State.ReportError($"读取好友服务失败：{ex.Message}"); }
    }
    private void OnSessionChanged() => Dispatcher.UIThread.Post(async () =>
    {
        if (!_active) return;
        CloseOverlay();
        Find<TextBox>("MessageInput").Text = "";
        Find<TextBox>("SearchBox").Text = "";
        Find<Grid>("AddFriendPanel").IsVisible = false;
        Find<Grid>("RequestsPanel").IsVisible = false;
        await RefreshAsync();
    });
    public async Task RefreshAsync()
    {
        await _services.Accounts.EnsureInitializedAsync();
        await _model.RefreshAsync();
        // 好友列表逐行从左羽化入场（与下载页版本列表同一手感）。
        ListReveal.FeatherIn(this, Find<ListBox>("ConversationList"));
    }
    private async void Refresh_Click(object? sender, RoutedEventArgs e)
    {
        await RefreshAsync();
        if (_model.Selected is { } selected)
            await _model.SelectAsync(_model.Rows.FirstOrDefault(row => row.Kind == selected.Kind && row.Friend?.UserId == selected.Friend?.UserId));
    }
    private async void Conversation_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_restoringSelection || e.AddedItems.Count == 0 || e.AddedItems[0] is not FriendsConversationRow row) return;
        if (row.Kind == "requests")
        {
            _restoringSelection = true;
            Find<ListBox>("ConversationList").SelectedItem = _model.Selected;
            _restoringSelection = false;
            await OpenRequestsAsync();
            return;
        }
        Find<TextBox>("MessageInput").Text = "";
        await _model.SelectAsync(row);
        Find<ScrollViewer>("MessageScroll").ScrollToEnd();
    }
    private async void LoadOlder_Click(object? sender, RoutedEventArgs e) => await _model.LoadOlderAsync();
    private async void Send_Click(object? sender, RoutedEventArgs e)
    {
        var input = Find<TextBox>("MessageInput");
        var draft = input.Text ?? "";
        var selected = _model.Selected;
        if (await _model.SendAsync(draft))
        {
            if (ReferenceEquals(selected, _model.Selected) && input.Text == draft) input.Text = "";
            Find<ScrollViewer>("MessageScroll").ScrollToEnd();
        }
    }
    private async void MarkRead_Click(object? sender, RoutedEventArgs e)
    {
        if (_model.Selected is { Friend: not null } row) await _model.MarkReadAsync(row);
    }
    private async void RemoveFriend_Click(object? sender, RoutedEventArgs e)
    {
        if (_model.Selected is not { Friend: not null } row) return;
        if (!await ConfirmAsync("删除好友", $"确定要删除好友「{row.Name}」吗？\n删除后好友关系解除，聊天记录不再显示。此操作不可撤销。", "删除", true)) return;
        await _model.RemoveFriendAsync(row);
    }
    private async Task<bool> ConfirmAsync(string title, string message, string primary, bool destructive = false)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner)
            throw new InvalidOperationException("当前页面没有可用于确认操作的窗口。");
        var dialog = new ThemedDialog
        {
            Title = title, PrimaryButtonText = primary, CloseButtonText = "取消",
            DefaultButton = destructive ? DialogButton.Close : DialogButton.Primary,
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, MaxWidth = 460, Margin = new Thickness(24) }
        };
        return await dialog.ShowAsync(owner) == DialogResult.Primary;
    }
    private async void AcceptRequest_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: FriendRequestView request }) await _model.AcceptRequestAsync(request);
    }
    private async void RejectRequest_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: FriendRequestView request }) await _model.RejectRequestAsync(request);
    }
    private void GoLogin_Click(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is MainWindow window) window.NavigateToPage("Accounts");
    }
    private void Section_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is TabControl tabs && ReferenceEquals(e.Source, tabs) && tabs.SelectedIndex == 1)
        {
            CloseOverlay();
            this.FindControl<Grid>("AddFriendPanel")?.SetCurrentValue(IsVisibleProperty, false);
            this.FindControl<Grid>("RequestsPanel")?.SetCurrentValue(IsVisibleProperty, false);
        }
    }
    private void OpenAdd_Click(object? sender, RoutedEventArgs e)
    {
        if (!_model.IsSignedIn) return;
        _model.ResetSearch();
        Find<TextBox>("SearchBox").Text = "";
        ShowOverlay(Find<Grid>("AddFriendPanel"), Find<TextBox>("SearchBox"));
    }
    private void CloseAdd_Click(object? sender, RoutedEventArgs e) { CloseOverlay(); _model.ResetSearch(); }
    private async void OpenRequests_Click(object? sender, RoutedEventArgs e) => await OpenRequestsAsync();
    private async Task OpenRequestsAsync()
    {
        if (!_model.IsSignedIn) return;
        ShowOverlay(Find<Grid>("RequestsPanel"), Find<Button>("CloseRequestsButton"));
        await _model.RefreshAsync();
        _restoringSelection = true;
        var selected = _model.Selected;
        Find<ListBox>("ConversationList").SelectedItem = selected is null ? null :
            _model.Rows.FirstOrDefault(row => row.Kind == selected.Kind && row.Friend?.UserId == selected.Friend?.UserId);
        _restoringSelection = false;
    }
    private void CloseRequests_Click(object? sender, RoutedEventArgs e) => CloseOverlay();

    private void ShowOverlay(Grid overlay, Control initialFocus)
    {
        CloseOverlay();
        if (TopLevel.GetTopLevel(this) is not MainWindow window)
        {
            _openOverlay = overlay;
            overlay.IsVisible = true;
            initialFocus.Focus();
            return;
        }
        if (window.TryShowOverlay(overlay, DismissOverlay, initialFocus))
        {
            _overlayWindow = window;
            _openOverlay = overlay;
        }
    }

    private void DismissOverlay()
    {
        var wasSearch = ReferenceEquals(_openOverlay, Find<Grid>("AddFriendPanel"));
        CloseOverlay();
        if (wasSearch) _model.ResetSearch();
    }

    private void CloseOverlay()
    {
        if (_openOverlay is not { } overlay)
        {
            Find<Grid>("AddFriendPanel").IsVisible = false;
            Find<Grid>("RequestsPanel").IsVisible = false;
            return;
        }
        overlay.IsVisible = false;
        _overlayWindow?.HideOverlay(overlay);
        _openOverlay = null;
        _overlayWindow = null;
    }
    private async void Search_Click(object? sender, RoutedEventArgs e) => await _model.SearchAsync(Find<TextBox>("SearchBox").Text ?? "");
    private async void SearchBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { e.Handled = true; await _model.SearchAsync(Find<TextBox>("SearchBox").Text ?? ""); }
    }
    private async void AddFriend_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: FriendSearchResult target }) await _model.AddAsync(target);
    }
}
