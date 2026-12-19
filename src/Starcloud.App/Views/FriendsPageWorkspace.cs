using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Starcloud.Core.Services;

namespace Starcloud.App.Views;

/// <summary>State owned solely by FriendsPage. Reads never acknowledge messages or mutate relationships.</summary>
public sealed class FriendsPageWorkspace : ObservableObject, IDisposable
{
    private readonly Func<StarcloudSession?> _session;
    private readonly Func<StarcloudSession, FriendsService> _client;
    private StarcloudSession? _activeSession;
    private CancellationTokenSource _lifetime = new();
    private CancellationTokenSource? _refresh;
    private CancellationTokenSource? _conversation;
    private CancellationTokenSource? _search;
    private int _generation;
    private int _selectionRevision;
    private bool _isSignedIn, _isLoading, _isReading, _isWriting, _isSearching;
    private string? _error, _status;
    private string _filter = "";
    private IReadOnlyList<FriendsConversationRow> _allRows = [];
    private IReadOnlyList<FriendsConversationRow> _rows = [];
    private IReadOnlyList<FriendsChatRow> _messages = [];
    private IReadOnlyList<FriendsSearchRow> _searchResults = [];
    private FriendRequests _requests = new([], []);
    private FriendInvites _invites = new([], []);
    private FriendsConversationRow? _selected;
    private long? _beforeId;
    private bool _hasMore;
    private bool _requestsFailed;

    public FriendsPageWorkspace(Func<StarcloudSession?> session, Func<StarcloudSession, FriendsService>? client = null)
    {
        _session = session;
        // Capture the actual shared session for each operation, so a later login cannot change its identity mid-request.
        _client = client ?? (current => new FriendsService(() => current.ApiKey));
    }

    public bool IsSignedIn { get => _isSignedIn; private set => SetProperty(ref _isSignedIn, value); }
    public bool IsLoading { get => _isLoading; private set => SetProperty(ref _isLoading, value); }
    public bool IsReading { get => _isReading; private set { SetProperty(ref _isReading, value); OnPropertyChanged(nameof(CanLoadOlder)); } }
    public bool IsWriting { get => _isWriting; private set { SetProperty(ref _isWriting, value); OnPropertyChanged(nameof(CanSend)); } }
    public bool IsSearching { get => _isSearching; private set => SetProperty(ref _isSearching, value); }
    public string? Error
    {
        get => _error;
        private set
        {
            SetProperty(ref _error, value);
            OnPropertyChanged(nameof(HasError));
            OnPropertyChanged(nameof(HasNoFriends));
            // 错误统一走框架层 Toast（左上角），页面里不再挂红色横幅。
            if (!string.IsNullOrWhiteSpace(value))
                Starcloud.App.Views.Controls.Toast.Show(value, Starcloud.App.Views.Controls.ToastKind.Error);
        }
    }
    public bool HasError => !string.IsNullOrWhiteSpace(Error);
    public string? Status
    {
        get => _status;
        private set
        {
            SetProperty(ref _status, value);
            OnPropertyChanged(nameof(HasStatus));
            if (!string.IsNullOrWhiteSpace(value))
                Starcloud.App.Views.Controls.Toast.Show(value);
        }
    }
    public bool HasStatus => !string.IsNullOrWhiteSpace(Status);
    public IReadOnlyList<FriendsConversationRow> Rows { get => _rows; private set => SetProperty(ref _rows, value); }
    public IReadOnlyList<FriendsChatRow> Messages { get => _messages; private set { SetProperty(ref _messages, value); OnPropertyChanged(nameof(HasMessages)); } }
    public bool HasMessages => Messages.Count > 0;
    public IReadOnlyList<FriendsSearchRow> SearchResults { get => _searchResults; private set => SetProperty(ref _searchResults, value); }
    public FriendRequests Requests { get => _requests; private set { SetProperty(ref _requests, value); OnPropertyChanged(nameof(IncomingRequestRows)); OnPropertyChanged(nameof(HasNoIncomingRequests)); } }
    public IReadOnlyList<FriendsRequestRow> IncomingRequestRows => Requests.Incoming.Select(request => new FriendsRequestRow(request)).ToArray();
    public bool HasNoIncomingRequests => !_requestsFailed && !IsLoading && Requests.Incoming.Count == 0;
    public FriendInvites Invites { get => _invites; private set => SetProperty(ref _invites, value); }
    public string FriendCountText => $"{_allRows.Count(row => row.Friend is not null)} 位好友";
    public bool HasNoFriends => !IsLoading && !HasError && !_allRows.Any(row => row.Friend is not null);
    public FriendsConversationRow? Selected => _selected;
    public bool HasConversation => _selected?.Friend is not null;
    public bool ShowRequests => _selected?.Kind == "requests";
    public bool ShowInvites => _selected?.Kind == "invites";
    public bool ShowWatermark => _selected is null;
    public string ChatName => _selected?.Name ?? "";
    public string ChatId => _selected?.Friend?.Id ?? "";
    public string ChatInitial => _selected?.Initial ?? "";
    public bool CanSend => IsSignedIn && HasConversation && !IsWriting;
    public bool CanLoadOlder => HasConversation && _hasMore && !IsReading;
    public string Filter { get => _filter; set { if (SetProperty(ref _filter, value)) ApplyFilter(); } }

    public void SynchronizeSession()
    {
        var current = _session();
        if (ReferenceEquals(current, _activeSession) && !_lifetime.IsCancellationRequested) return;
        Pause();
        _lifetime.Dispose();
        _lifetime = new CancellationTokenSource();
        _activeSession = current;
        IsSignedIn = current is not null && !string.IsNullOrWhiteSpace(current.ApiKey);
        _allRows = []; Rows = []; Messages = []; SearchResults = [];
        _requestsFailed = false; Requests = new([], []); Invites = new([], []);
        _selected = null; _beforeId = null; _hasMore = false;
        Error = null; Status = null;
        NotifySelection(); NotifyCounts();
    }

    private bool IsCurrent(StarcloudSession session, CancellationToken token) =>
        !token.IsCancellationRequested && ReferenceEquals(session, _session()) && ReferenceEquals(session, _activeSession);

    public async Task RefreshAsync()
    {
        SynchronizeSession();
        if (!IsSignedIn || _activeSession is not { } session) return;
        _refresh?.Cancel();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _refresh = cancellation;
        var token = cancellation.Token;
        var generation = ++_generation;
        IsLoading = true; Error = null; NotifyCounts();
        try
        {
            var client = _client(session);
            // Each endpoint reports failure independently; unavailable requests are never presented as a successful empty response.
            var friendsTask = ReadAsync(() => client.GetFriendsAsync(token), "好友列表");
            var requestsTask = ReadAsync(() => client.GetRequestsAsync(token), "好友申请");
            var invitesTask = ReadAsync(() => client.GetInvitesAsync(token), "联机邀请");
            await Task.WhenAll(friendsTask, requestsTask, invitesTask);
            if (!IsCurrent(session, token) || generation != _generation) return;
            var failures = new List<string>();
            _requestsFailed = requestsTask.Result.Error is not null;
            if (requestsTask.Result.Value is { } requests) Requests = requests;
            OnPropertyChanged(nameof(HasNoIncomingRequests));
            if (invitesTask.Result.Value is { } invites) Invites = invites;
            failures.AddRange(new[] { friendsTask.Result.Error, requestsTask.Result.Error, invitesTask.Result.Error }.OfType<string>());
            var friends = friendsTask.Result.Value;
            var rows = new List<FriendsConversationRow>
            {
                FriendsConversationRow.System("requests", "好友申请", requestsTask.Result.Error is null ? Requests.Incoming.Count == 0 ? "没有新的申请" : $"{Requests.Incoming.Count} 条新的申请" : "读取失败，请刷新重试", Requests.Incoming.Count),
            };
            if (Invites.Incoming.Count + Invites.Outgoing.Count > 0 || invitesTask.Result.Error is not null)
                rows.Add(FriendsConversationRow.System("invites", "联机邀请", invitesTask.Result.Error is null ? $"{Invites.Incoming.Count} 条收到的邀请" : "读取失败，请刷新重试", Invites.Incoming.Count));
            if (friends is not null)
            {
                // Limit concurrent history reads, including for large real friend lists.
                using var throttle = new SemaphoreSlim(4);
                var previews = await Task.WhenAll(friends.Select(async friend =>
                {
                    await throttle.WaitAsync(token);
                    try
                    {
                        token.ThrowIfCancellationRequested();
                        var preview = await ReadAsync(() => client.GetConversationAsync(friend.UserId, limit: 1, ct: token), "会话预览");
                        return new FriendsConversationRow(friend, preview.Value?.Items.OrderBy(message => message.Id).LastOrDefault(), preview.Error is not null);
                    }
                    finally { throttle.Release(); }
                }));
                rows.AddRange(previews.OrderByDescending(row => row.LastMessageId).ThenBy(row => row.Name));
            }
            else rows.AddRange(_allRows.Where(row => row.Friend is not null));
            if (!IsCurrent(session, token) || generation != _generation) return;
            _allRows = rows; ApplyFilter(); NotifyCounts();
            if (_selected?.Friend is { } selected && friends is not null && !friends.Any(friend => friend.UserId == selected.UserId))
                await SelectAsync(null);
            Error = failures.Count == 0 ? null : string.Join("；", failures);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (IsCurrent(session, token)) Error = $"读取好友失败：{ex.Message}"; }
        finally
        {
            if (generation == _generation) { IsLoading = false; NotifyCounts(); OnPropertyChanged(nameof(HasNoIncomingRequests)); }
            if (ReferenceEquals(_refresh, cancellation)) _refresh = null;
        }
    }

    private static async Task<(T? Value, string? Error)> ReadAsync<T>(Func<Task<T>> read, string label) where T : class
    {
        try { return (await read(), null); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { return (null, $"{label}读取失败：{ex.Message}"); }
    }

    private void ApplyFilter() => Rows = _allRows.Where(row => row.Friend is null || string.IsNullOrWhiteSpace(Filter) ||
        row.Name.Contains(Filter, StringComparison.OrdinalIgnoreCase) || row.Friend.Id.Contains(Filter, StringComparison.OrdinalIgnoreCase) ||
        row.Friend.UserId.Contains(Filter, StringComparison.OrdinalIgnoreCase)).ToArray();

    public async Task SelectAsync(FriendsConversationRow? row)
    {
        SynchronizeSession();
        _conversation?.Cancel();
        ++_selectionRevision;
        _selected = IsSignedIn && (row is null || _allRows.Contains(row)) ? row : null;
        Messages = []; _beforeId = null; _hasMore = false; IsReading = false;
        NotifySelection();
        if (HasConversation) await ReadConversationAsync(false);
    }

    public Task LoadOlderAsync() => CanLoadOlder ? ReadConversationAsync(true) : Task.CompletedTask;

    private async Task ReadConversationAsync(bool older)
    {
        if (_activeSession is not { } session || _selected?.Friend is not { } friend) return;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _conversation = cancellation;
        var token = cancellation.Token;
        var revision = _selectionRevision;
        IsReading = true; Error = null;
        try
        {
            var page = await _client(session).GetConversationAsync(friend.UserId, older ? _beforeId : null, ct: token);
            if (!IsCurrent(session, token) || revision != _selectionRevision) return;
            var existing = older ? Messages : [];
            Messages = page.Items.Select(message => new FriendsChatRow(message, session.UserId, friend.DisplayName))
                .Concat(existing).DistinctBy(message => message.Id).OrderBy(message => message.Id).ToArray();
            _hasMore = page.HasMore && page.NextBeforeId is > 0 && page.NextBeforeId != _beforeId;
            _beforeId = page.NextBeforeId;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (IsCurrent(session, token) && revision == _selectionRevision) Error = $"读取聊天记录失败：{ex.Message}"; }
        finally
        {
            if (revision == _selectionRevision) IsReading = false;
            if (ReferenceEquals(_conversation, cancellation)) _conversation = null;
        }
    }

    public async Task SearchAsync(string query)
    {
        SynchronizeSession();
        if (!IsSignedIn || _activeSession is not { } session) return;
        _search?.Cancel();
        query = query.Trim();
        // 空查询不再回写提示文案：搜索框的 Watermark 已经表达了同一件事，走 Toast 只会变成噪音。
        if (query.Length == 0) { SearchResults = []; Status = null; Error = null; IsSearching = false; return; }
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _search = cancellation;
        IsSearching = true; Error = null; SearchResults = [];
        try
        {
            var results = await _client(session).SearchAsync(query, cancellation.Token);
            if (IsCurrent(session, cancellation.Token) && ReferenceEquals(_search, cancellation))
            {
                SearchResults = results.Select(result => new FriendsSearchRow(result, session.UserId)).ToArray();
                Status = results.Count == 0 ? "没有找到匹配的用户。" : null;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (IsCurrent(session, cancellation.Token)) Error = $"搜索失败：{ex.Message}"; }
        finally { if (ReferenceEquals(_search, cancellation)) { IsSearching = false; _search = null; } }
    }

    public void ResetSearch()
    {
        _search?.Cancel(); _search = null; IsSearching = false;
        SearchResults = []; Error = null; Status = null;
    }

    // Only the explicit Send/Add button handlers call these methods. Loading, selection and polling never call them.
    public async Task<bool> SendAsync(string content)
    {
        SynchronizeSession();
        if (!CanSend || _activeSession is not { } session || _selected?.Friend is not { } friend || string.IsNullOrWhiteSpace(content)) return false;
        var token = _lifetime.Token;
        var revision = _selectionRevision;
        IsWriting = true; Error = null; Status = null;
        try
        {
            var message = await _client(session).SendMessageAsync(friend.UserId, content.Trim(), token);
            if (!IsCurrent(session, token)) return false;
            if (revision == _selectionRevision)
                Messages = Messages.Append(new FriendsChatRow(message, session.UserId, friend.DisplayName)).DistinctBy(row => row.Id).OrderBy(row => row.Id).ToArray();
            Status = "消息已发送。";
            await RefreshAsync();
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception ex) { if (IsCurrent(session, token)) Error = $"发送失败：{ex.Message}"; return false; }
        finally { if (IsCurrent(session, token)) IsWriting = false; }
    }

    /// <summary>标记已读只由显式操作触发；选择会话、读取历史都不会改动未读状态。</summary>
    public async Task<bool> MarkReadAsync(FriendsConversationRow row)
    {
        SynchronizeSession();
        if (row.Friend is not { } friend || IsWriting || _activeSession is not { } session) return false;
        var token = _lifetime.Token;
        IsWriting = true; Error = null; Status = null;
        try
        {
            var updated = await _client(session).MarkReadAsync(friend.UserId, token);
            if (!IsCurrent(session, token)) return false;
            Status = updated > 0 ? $"已将 {updated} 条消息标记为已读。" : "没有未读消息。";
            await RefreshAsync();
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception ex) { if (IsCurrent(session, token)) Error = $"标记已读失败：{ex.Message}"; return false; }
        finally { if (IsCurrent(session, token)) IsWriting = false; }
    }

    public async Task<bool> RemoveFriendAsync(FriendsConversationRow row)
    {
        SynchronizeSession();
        if (row.Friend is not { } friend || IsWriting || _activeSession is not { } session) return false;
        var token = _lifetime.Token;
        IsWriting = true; Error = null; Status = null;
        try
        {
            await _client(session).RemoveFriendAsync(friend.UserId, token);
            if (!IsCurrent(session, token)) return false;
            if (_selected == row) await SelectAsync(null);
            Status = $"已删除好友：{row.Name}";
            await RefreshAsync();
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception ex) { if (IsCurrent(session, token)) Error = $"删除好友失败：{ex.Message}"; return false; }
        finally { if (IsCurrent(session, token)) IsWriting = false; }
    }

    public async Task<bool> AddAsync(FriendSearchResult target)
    {
        SynchronizeSession();
        if (!IsSignedIn || IsWriting || _activeSession is not { } session || target.UserId == session.UserId || target.Relation != "none" ||
            !SearchResults.Any(result => result.Profile.UserId == target.UserId && result.CanAdd)) return false;
        var token = _lifetime.Token;
        IsWriting = true; Error = null; Status = null;
        try
        {
            await _client(session).SendRequestAsync(target.UserId, null, token);
            if (!IsCurrent(session, token)) return false;
            SearchResults = SearchResults.Select(result => result.Profile.UserId == target.UserId ? new FriendsSearchRow(result.Profile with { Relation = "outgoing" }, session.UserId) : result).ToArray();
            Status = "好友申请已发送，等待对方通过。";
            await RefreshAsync();
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception ex) { if (IsCurrent(session, token)) Error = $"添加好友失败：{ex.Message}"; return false; }
        finally { if (IsCurrent(session, token)) IsWriting = false; }
    }

    public Task<bool> AcceptRequestAsync(FriendRequestView request) => ActOnRequestAsync(request, "accept");
    public Task<bool> RejectRequestAsync(FriendRequestView request) => ActOnRequestAsync(request, "reject");
    public Task<bool> CancelRequestAsync(FriendRequestView request) => ActOnRequestAsync(request, "cancel");

    private async Task<bool> ActOnRequestAsync(FriendRequestView request, string action)
    {
        SynchronizeSession();
        var list = action == "cancel" ? Requests.Outgoing : Requests.Incoming;
        if (!IsSignedIn || IsWriting || _activeSession is not { } session ||
            string.IsNullOrWhiteSpace(request.RequestId) || !list.Any(item => item.RequestId == request.RequestId)) return false;
        var token = _lifetime.Token;
        IsWriting = true; Error = null; Status = null;
        try
        {
            var client = _client(session);
            if (action == "accept") await client.AcceptRequestAsync(request.RequestId, token);
            else if (action == "reject") await client.RejectRequestAsync(request.RequestId, token);
            else await client.CancelRequestAsync(request.RequestId, token);
            if (!IsCurrent(session, token)) return false;
            Requests = action == "cancel"
                ? new(Requests.Incoming, Requests.Outgoing.Where(item => item.RequestId != request.RequestId).ToArray())
                : new(Requests.Incoming.Where(item => item.RequestId != request.RequestId).ToArray(), Requests.Outgoing);
            Status = action == "accept" ? "已接受好友申请。" : action == "reject" ? "已拒绝好友申请。" : "已撤回好友申请。";
            await RefreshAsync();
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception ex) { if (IsCurrent(session, token)) Error = $"处理好友申请失败：{ex.Message}"; return false; }
        finally { if (IsCurrent(session, token)) IsWriting = false; }
    }

    public void Pause()
    {
        ++_generation; ++_selectionRevision;
        _lifetime.Cancel(); _refresh?.Cancel(); _conversation?.Cancel(); _search?.Cancel();
        IsLoading = false; IsReading = false; IsWriting = false; IsSearching = false;
    }
    public void Dispose() { Pause(); _lifetime.Dispose(); }
    private void NotifyCounts() { OnPropertyChanged(nameof(FriendCountText)); OnPropertyChanged(nameof(HasNoFriends)); }
    public bool HasFriendSelected => _selected?.Friend is not null;
    private void NotifySelection()
    {
        foreach (var name in new[] { nameof(Selected), nameof(HasConversation), nameof(ShowRequests), nameof(ShowInvites), nameof(ShowWatermark), nameof(ChatName), nameof(ChatId), nameof(ChatInitial), nameof(CanSend), nameof(CanLoadOlder), nameof(HasFriendSelected) }) OnPropertyChanged(name);
    }
}

public sealed class FriendsConversationRow
{
    private FriendsConversationRow(string kind, string name, string preview, int unread)
    { Kind = kind; Name = name; Preview = preview; Unread = unread; }
    public FriendsConversationRow(FriendProfile friend, FriendMessage? last, bool previewFailed)
    {
        Friend = friend; Kind = "friend"; Name = string.IsNullOrWhiteSpace(friend.DisplayName) ? friend.Id : friend.DisplayName;
        Preview = previewFailed ? "预览读取失败，点击重试" : last is null ? "暂无消息" : FriendsChatRow.Display(last.Content);
        Unread = friend.Unread; LastMessageId = last?.Id ?? 0;
        TimeText = DateTimeOffset.TryParse(last?.CreatedAt, out var date) ? date.ToLocalTime().ToString("MM-dd", CultureInfo.CurrentCulture) : "";
    }
    public static FriendsConversationRow System(string kind, string name, string preview, int unread) => new(kind, name, preview, unread);
    public string Kind { get; }
    public FriendProfile? Friend { get; }
    public string Name { get; }
    public string Preview { get; }
    public string Initial => string.IsNullOrWhiteSpace(Name) ? "?" : Name[..1].ToUpperInvariant();
    public bool IsSystem => Friend is null;
    public bool IsRequest => Kind == "requests";
    public bool IsInvite => Kind == "invites";
    public string SystemGlyph => Kind == "requests" ? "\uEB92" : "\uE8F2";
    public string TimeText { get; } = "";
    public int Unread { get; }
    public bool HasUnread => Unread > 0;
    public long LastMessageId { get; }
}

public sealed class FriendsChatRow(FriendMessage message, string currentUserId, string friendName)
{
    public long Id => message.Id;
    public bool IsMine => message.FromUserId == currentUserId;
    public string SenderInitial => IsMine ? "我" : string.IsNullOrWhiteSpace(friendName) ? "?" : friendName[..1].ToUpperInvariant();
    public string Content => Display(message.Content);
    public string TimeText => DateTimeOffset.TryParse(message.CreatedAt, out var date) ? date.ToLocalTime().ToString("MM-dd HH:mm", CultureInfo.CurrentCulture) : message.CreatedAt;
    public static string Display(string content) => FriendsService.TryParseRoomInviteMessage(content) is { } invite
        ? $"联机邀请：{invite.Name ?? invite.Code}（{invite.Code}）\n当前平台尚未接入房间服务。"
        : FriendsService.TryParseFileMessage(content) is { } file ? $"附件：{file.Name}（{file.Size:N0} 字节）\n此页尚未接入附件下载。" : content;
}

public sealed class FriendsSearchRow(FriendSearchResult profile, string currentUserId)
{
    public FriendSearchResult Profile => profile;
    public string DisplayName => string.IsNullOrWhiteSpace(profile.DisplayName) ? profile.Id : profile.DisplayName;
    public string Id => profile.Id;
    public string Initial => string.IsNullOrWhiteSpace(DisplayName) ? "?" : DisplayName[..1].ToUpperInvariant();
    public bool CanAdd => profile.UserId != currentUserId && profile.Relation == "none";
    public string ActionText => profile.UserId == currentUserId ? "自己" : profile.Relation switch
    { "friend" => "已是好友", "outgoing" => "已申请", "incoming" => "待你处理", "none" => "添加", _ => "暂不可添加" };
}

public sealed class FriendsRequestRow(FriendRequestView request)
{
    public FriendRequestView Request => request;
    public string DisplayName => string.IsNullOrWhiteSpace(request.User.DisplayName) ? request.User.Id : request.User.DisplayName;
    public string Initial => string.IsNullOrWhiteSpace(DisplayName) ? "?" : DisplayName[..1].ToUpperInvariant();
    public string Message => string.IsNullOrWhiteSpace(request.Message) ? "请求添加你为好友" : request.Message;
}
