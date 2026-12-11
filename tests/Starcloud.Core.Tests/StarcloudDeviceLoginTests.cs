// 浏览器授权登录（设备码流程）的协议契约测试。
//
// 钉住三件事：轮询的继续/终止语义、错误码到用户提示的映射、网络抖动不终止登录。
// 全部用假 HttpMessageHandler，不碰网络，也不碰真实的 starcloud-id.json。

using System.Net;
using System.Text;
using Starcloud.Core.Services;
using Xunit;

namespace Starcloud.Core.Tests;

public class StarcloudDeviceLoginTests
{
    private static DeviceCodeTicket Ticket(int expiresIn = 600) =>
        new("device-code-secret", "WQL9-WH4W", "https://starcloudfur.cn/device?code=WQL9-WH4W", expiresIn, 0);

    private static StarcloudDeviceLoginService Service(StubHandler handler) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("https://starcloudfur.cn") },
            TimeSpan.FromMilliseconds(1));

    private const string SuccessBody = """
        {
          "token": "v1.session",
          "api_key": "sk-abc",
          "user_id": "sc-3f9a1c04b7de",
          "display_name": "alice",
          "avatar_url": null,
          "login_at": "2026-12-10T20:41:24.000Z"
        }
        """;

    [Fact]
    public async Task 申请设备码_解析出用户码与授权地址()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, """
            {
              "device_code": "device-code-secret",
              "user_code": "WQL9-WH4W",
              "verification_uri": "https://starcloudfur.cn/device",
              "verification_uri_complete": "https://starcloudfur.cn/device?code=WQL9-WH4W",
              "callback_uri": "starcloud://auth?user_code=WQL9-WH4W",
              "expires_in": 600,
              "interval": 5
            }
            """));

        var ticket = await Service(handler).RequestCodeAsync("0.3.4");

        Assert.Equal("WQL9-WH4W", ticket.UserCode);
        Assert.Equal("https://starcloudfur.cn/device?code=WQL9-WH4W", ticket.VerificationUri);
        Assert.Equal(600, ticket.ExpiresIn);
        Assert.Equal(5, ticket.Interval);
    }

    [Fact]
    public async Task 申请失败时带出服务端文案()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.TooManyRequests,
            """{"error":{"code":"rate_limited","message":"请求过于频繁，请稍后再试"}}"""));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Service(handler).RequestCodeAsync("0.3.4"));
        Assert.Equal("请求过于频繁，请稍后再试", ex.Message);
    }

    [Fact]
    public async Task 用户未确认时继续轮询_确认后返回api_key()
    {
        var handler = new StubHandler(
            _ => Json(HttpStatusCode.BadRequest, """{"error":{"code":"authorization_pending"}}"""),
            _ => Json(HttpStatusCode.OK, SuccessBody));

        var result = await Service(handler).PollAsync(Ticket());

        Assert.Equal("sk-abc", result.ApiKey);
        Assert.Equal("alice", result.DisplayName);
        Assert.Equal(2, handler.Calls);
    }

    [Fact]
    public async Task 用户拒绝时停止并提示已取消()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.BadRequest,
            """{"error":{"code":"access_denied"}}"""));

        await Assert.ThrowsAsync<DeviceLoginCanceledException>(() => Service(handler).PollAsync(Ticket()));
        Assert.Equal(1, handler.Calls);
    }

    [Theory]
    [InlineData("expired_token")]
    [InlineData("invalid_grant")]
    public async Task 设备码过期或已兑换时要求重新获取(string code)
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.BadRequest,
            "{\"error\":{\"code\":\"" + code + "\"}}"));

        await Assert.ThrowsAsync<DeviceLoginExpiredException>(() => Service(handler).PollAsync(Ticket()));
    }

    [Fact]
    public async Task 账号封禁时给出封禁提示()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.Forbidden,
            """{"error":{"code":"account_banned"}}"""));

        await Assert.ThrowsAsync<DeviceLoginBannedException>(() => Service(handler).PollAsync(Ticket()));
    }

    [Fact]
    public async Task 未知错误码时带出服务端文案()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.InternalServerError,
            """{"error":{"code":"internal","message":"服务器开小差了"}}"""));

        var ex = await Assert.ThrowsAsync<DeviceLoginFailedException>(
            () => Service(handler).PollAsync(Ticket()));
        Assert.Equal("服务器开小差了", ex.Message);
    }

    [Fact]
    public async Task 网络抖动不终止登录_下一轮继续()
    {
        var handler = new StubHandler(
            _ => throw new HttpRequestException("模拟断网"),
            _ => Json(HttpStatusCode.OK, SuccessBody));

        var result = await Service(handler).PollAsync(Ticket());

        Assert.Equal("sk-abc", result.ApiKey);
        Assert.Equal(2, handler.Calls);
    }

    [Fact]
    public async Task 超过有效期仍未确认时提示过期()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.BadRequest,
            """{"error":{"code":"authorization_pending"}}"""));

        await Assert.ThrowsAsync<DeviceLoginExpiredException>(
            () => Service(handler).PollAsync(Ticket(expiresIn: 1)));
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) => new(status)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json"),
    };

    /// <summary>按调用次序依次返回响应；用完后重复最后一条。</summary>
    private sealed class StubHandler(params Func<HttpRequestMessage, HttpResponseMessage>[] replies)
        : HttpMessageHandler
    {
        private int _calls;

        public int Calls => _calls;

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var index = Math.Min(Interlocked.Increment(ref _calls) - 1, replies.Length - 1);
            return Task.FromResult(replies[index](request));
        }
    }
}
