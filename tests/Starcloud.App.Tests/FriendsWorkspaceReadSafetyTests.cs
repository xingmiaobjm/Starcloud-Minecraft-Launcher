using System.Net;
using System.Text;
using Starcloud.App.Views;
using Starcloud.Core.Services;
using Xunit;

namespace Starcloud.App.Tests;

public sealed class FriendsWorkspaceReadSafetyTests
{
    private static StarcloudSession Session(string id = "self") => new(id, id, "test-only-credential", "cloud", DateTime.UtcNow);
    private const string FriendJson = """{"friends":[{"user_id":"friend","id":"FriendId","display_name":"Friend Name","avatar_url":null,"since":"2026-11-01","unread":2}]}""";
    private const string HistoryJson = """{"items":[{"id":10,"from_user_id":"friend","to_user_id":"self","content":"stored message","created_at":"2026-11-01T12:00:00Z","read_at":null}],"has_more":true,"next_before_id":10}""";

    [Fact]
    public async Task Signed_out_page_does_not_request_any_endpoint()
    {
        var handler = new RecordingHandler();
        using var model = Model(() => null, handler);
        await model.RefreshAsync();
        await model.SearchAsync("someone");
        Assert.False(model.IsSignedIn);
        Assert.Empty(handler.Requests);
        Assert.Empty(model.Rows);
    }

    [Fact]
    public async Task Refresh_filter_selection_and_older_history_only_issue_gets_and_never_mark_read()
    {
        var session = Session();
        var handler = new RecordingHandler();
        using var model = Model(() => session, handler);
        await model.RefreshAsync();
        Assert.Equal("1 位好友", model.FriendCountText);
        Assert.Equal("好友申请", model.Rows[0].Name);
        var friend = Assert.Single(model.Rows.Where(row => row.Friend is not null));
        Assert.Equal("stored message", friend.Preview);
        Assert.Equal(2, friend.Unread);
        model.Filter = "FRIENDID";
        Assert.Contains(friend, model.Rows);
        await model.SelectAsync(friend);
        Assert.Single(model.Messages);
        Assert.False(model.Messages[0].IsMine);
        Assert.True(model.CanLoadOlder);
        await model.LoadOlderAsync();
        Assert.Single(model.Messages);
        Assert.False(model.CanLoadOlder);
        Assert.All(handler.Requests, request => Assert.Equal("GET", request.Method));
        Assert.DoesNotContain(handler.Requests, request => request.Path.Contains("read", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Search_does_not_add_a_friend_and_explicit_add_is_not_repeated()
    {
        var session = Session();
        var handler = new RecordingHandler();
        using var model = Model(() => session, handler);
        await model.SearchAsync("NewId");
        var result = Assert.Single(model.SearchResults);
        Assert.True(result.CanAdd);
        Assert.All(handler.Requests, request => Assert.Equal("GET", request.Method));
        Assert.True(await model.AddAsync(result.Profile));
        Assert.False(Assert.Single(model.SearchResults).CanAdd);
        Assert.False(await model.AddAsync(result.Profile));
        Assert.Single(handler.Requests.Where(request => request.Method == "POST" && request.Path == "/v1/friends/requests"));
    }

    [Fact]
    public async Task Empty_search_does_not_call_service_and_reset_clears_previous_results()
    {
        var handler = new RecordingHandler();
        var session = Session();
        using var stableModel = Model(() => session, handler);
        await stableModel.SearchAsync("  ");
        Assert.Empty(handler.Requests);
        // 空查询不再回写提示文案（搜索框 Watermark 已表达），否则会变成一条没有信息量的 Toast。
        Assert.Null(stableModel.Status);
        await stableModel.SearchAsync("NewId");
        Assert.Single(stableModel.SearchResults);
        stableModel.ResetSearch();
        Assert.Empty(stableModel.SearchResults);
        Assert.False(stableModel.HasStatus);
    }

    [Fact]
    public async Task Request_rows_show_only_incoming_and_empty_state_does_not_mask_failure()
    {
        var session = Session();
        var handler = new RecordingHandler { IncludeRequests = true };
        using var model = Model(() => session, handler);
        await model.RefreshAsync();
        var row = Assert.Single(model.IncomingRequestRows);
        Assert.Equal("A", row.Initial);
        Assert.Equal("hi", row.Message);
        Assert.False(model.HasNoIncomingRequests);
        var failing = new RecordingHandler { FailRequests = true };
        using var failedModel = Model(() => session, failing);
        await failedModel.RefreshAsync();
        Assert.False(failedModel.HasNoIncomingRequests);
        Assert.True(failedModel.HasError);
    }

    [Fact]
    public async Task Text_is_sent_only_by_the_explicit_send_operation()
    {
        var session = Session();
        var handler = new RecordingHandler();
        using var model = Model(() => session, handler);
        await model.RefreshAsync();
        await model.SelectAsync(Assert.Single(model.Rows.Where(row => row.Friend is not null)));
        Assert.False(await model.SendAsync("  "));
        Assert.DoesNotContain(handler.Requests, request => request.Method != "GET");
        Assert.True(await model.SendAsync("explicit message"));
        Assert.Contains(model.Messages, message => message.Content == "explicit message" && message.IsMine);
        Assert.Single(handler.Requests.Where(request => request.Method == "POST" && request.Path.EndsWith("/messages", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Request_failure_is_reported_without_erasing_successful_friend_data()
    {
        var session = Session();
        var handler = new RecordingHandler { FailRequests = true };
        using var model = Model(() => session, handler);
        await model.RefreshAsync();
        Assert.True(model.HasError);
        Assert.Contains("好友申请", model.Error);
        Assert.Single(model.Rows.Where(row => row.Friend is not null));
        Assert.Contains("读取失败", model.Rows[0].Preview);
    }

    [Fact]
    public async Task Logout_clears_private_data_and_discards_late_responses()
    {
        StarcloudSession? session = Session();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new RecordingHandler { DelayFriends = release.Task };
        using var model = Model(() => session, handler);
        var pending = model.RefreshAsync();
        session = null;
        model.SynchronizeSession();
        release.SetResult();
        await pending;
        Assert.False(model.IsSignedIn);
        Assert.Empty(model.Rows);
        Assert.Empty(model.Messages);
        Assert.Empty(model.SearchResults);
    }

    [Theory]
    [InlineData("accept", "POST", "/v1/friends/requests/in-1/accept")]
    [InlineData("reject", "POST", "/v1/friends/requests/in-1/reject")]
    [InlineData("cancel", "DELETE", "/v1/friends/requests/out-1")]
    public async Task Explicit_request_actions_use_the_correct_service_and_direction(string action, string method, string path)
    {
        var session = Session();
        var handler = new RecordingHandler { IncludeRequests = true };
        using var model = Model(() => session, handler);
        await model.RefreshAsync();
        var incoming = Assert.Single(model.Requests.Incoming);
        var outgoing = Assert.Single(model.Requests.Outgoing);
        Assert.False(await model.AcceptRequestAsync(outgoing));
        Assert.False(await model.CancelRequestAsync(incoming));
        Assert.DoesNotContain(handler.Requests, request => request.Method != "GET");
        var success = action switch
        {
            "accept" => await model.AcceptRequestAsync(incoming),
            "reject" => await model.RejectRequestAsync(incoming),
            _ => await model.CancelRequestAsync(outgoing),
        };
        Assert.True(success);
        Assert.Single(handler.Requests.Where(request => request.Method == method && request.Path == path));
        Assert.True(model.HasStatus);
    }

    [Fact]
    public async Task Failed_request_action_preserves_the_request_and_reports_error()
    {
        var session = Session();
        var handler = new RecordingHandler { IncludeRequests = true, FailAction = true };
        using var model = Model(() => session, handler);
        await model.RefreshAsync();
        var request = Assert.Single(model.Requests.Incoming);
        Assert.False(await model.AcceptRequestAsync(request));
        Assert.Single(model.Requests.Incoming);
        Assert.Contains("处理好友申请失败", model.Error);
        Assert.False(model.IsWriting);
    }

    private static FriendsPageWorkspace Model(Func<StarcloudSession?> session, RecordingHandler handler) =>
        new(session, current => new FriendsService(() => current.ApiKey, handler: handler));

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public List<(string Method, string Path)> Requests { get; } = [];
        public bool FailRequests { get; init; }
        public bool IncludeRequests { get; init; }
        public bool FailAction { get; init; }
        public Task? DelayFriends { get; init; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            Requests.Add((request.Method.Method, path));
            if (path == "/v1/friends" && DelayFriends is not null) await DelayFriends;
            var body = path switch
            {
                "/v1/friends" => FriendJson,
                "/v1/friends/requests" => IncludeRequests ? """{"incoming":[{"request_id":"in-1","message":"hi","created_at":"2026-11-01","user":{"user_id":"a","id":"A","display_name":"A"}}],"outgoing":[{"request_id":"out-1","created_at":"2026-11-01","user":{"user_id":"b","id":"B","display_name":"B"}}]}""" : "{\"incoming\":[],\"outgoing\":[]}",
                "/v1/friends/invites" => "{\"incoming\":[],\"outgoing\":[]}",
                "/v1/friends/search" => """{"users":[{"user_id":"new-user","id":"NewId","display_name":"New Friend","avatar_url":null,"relation":"none"}]}""",
                _ => request.Method == HttpMethod.Post ? """{"message":{"id":11,"from_user_id":"self","to_user_id":"friend","content":"explicit message","created_at":"2026-11-01T12:01:00Z","read_at":null}}""" : HistoryJson,
            };
            var status = (FailRequests && path == "/v1/friends/requests") || (FailAction && request.Method != HttpMethod.Get) ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK;
            return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }
}
