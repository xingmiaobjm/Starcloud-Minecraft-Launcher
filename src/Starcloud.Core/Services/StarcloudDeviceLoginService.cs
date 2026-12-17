// Starcloud ID 浏览器授权登录（设备码流程，RFC 8628 风格）。
//
// 为什么不用密码：客户端不再收集、传输用户密码，授权全程在系统默认浏览器里完成。
//   申请  POST /v1/auth/device/code   → { device_code, user_code, verification_uri_complete, expires_in, interval }
//   轮询  POST /v1/auth/device/token  → 200 拿 api_key；否则按 error.code 决定继续还是终止
//
// device_code 是这次授权的唯一秘密：只存在内存里，不写日志、不进诊断包、不落盘。
// 服务端返回的 api_key 与密码登录拿到的是同一种长期凭据，因此会话结构与下游服务都不用改。

using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Starcloud.Core.Services;

/// <summary>设备码票据（申请接口的响应）</summary>
public sealed record DeviceCodeTicket(
    [property: JsonPropertyName("device_code")] string DeviceCode,
    [property: JsonPropertyName("user_code")] string UserCode,
    [property: JsonPropertyName("verification_uri_complete")] string VerificationUri,
    [property: JsonPropertyName("expires_in")] int ExpiresIn,
    [property: JsonPropertyName("interval")] int Interval);

/// <summary>轮询成功后的凭据（<see cref="Token"/> 只是 15 分钟会话令牌，本项目不使用）</summary>
public sealed record DeviceLoginResult(
    [property: JsonPropertyName("token")] string Token,
    [property: JsonPropertyName("api_key")] string ApiKey,
    [property: JsonPropertyName("user_id")] string UserId,
    [property: JsonPropertyName("display_name")] string DisplayName,
    [property: JsonPropertyName("avatar_url")] string? AvatarUrl,
    [property: JsonPropertyName("login_at")] DateTimeOffset LoginAt);

/// <summary>设备码登录的可预期失败；Message 可直接展示给用户</summary>
public class DeviceLoginException(string message) : Exception(message);

/// <summary>用户在浏览器里点了拒绝</summary>
public sealed class DeviceLoginCanceledException() : DeviceLoginException("授权已取消。");

/// <summary>设备码过期，或已经被兑换过</summary>
public sealed class DeviceLoginExpiredException() : DeviceLoginException("设备码已过期，请重新获取。");

/// <summary>账号被封禁</summary>
public sealed class DeviceLoginBannedException() : DeviceLoginException("该账号已被封禁，无法登录。");

/// <summary>其它服务端错误码</summary>
public sealed class DeviceLoginFailedException(string message) : DeviceLoginException(message);

/// <summary>
/// 设备码登录：申请票据 + 轮询兑换。
/// <para>无状态（票据由调用方持有），可安全并发；轮询循环随 <see cref="CancellationToken"/> 结束。</para>
/// </summary>
public sealed class StarcloudDeviceLoginService
{
    private readonly HttpClient _http;
    private readonly TimeSpan _minInterval;

    /// <param name="http">测试可注入；为空时自建指向 <see cref="StarcloudIdService.AuthBaseUrl"/> 的客户端。</param>
    /// <param name="minInterval">轮询间隔下限（服务端建议 5 秒）；测试可压到毫秒级。</param>
    public StarcloudDeviceLoginService(HttpClient? http = null, TimeSpan? minInterval = null)
    {
        _http = http ?? new HttpClient
        {
            BaseAddress = new Uri(StarcloudIdService.AuthBaseUrl),
            Timeout = TimeSpan.FromSeconds(30),
        };
        _minInterval = minInterval is { TotalMilliseconds: > 0 } custom ? custom : TimeSpan.FromSeconds(5);
    }

    /// <summary>申请设备码（POST /v1/auth/device/code）</summary>
    public async Task<DeviceCodeTicket> RequestCodeAsync(
        string? clientVersion = null, CancellationToken ct = default)
    {
        using var res = await _http.PostAsJsonAsync("/v1/auth/device/code", new
        {
            client_name = "StarCloud Launcher",
            client_version = clientVersion ?? "",
        }, ct);

        if (!res.IsSuccessStatusCode)
            throw new InvalidOperationException(
                (await ReadErrorAsync(res, ct)).Message ?? "无法申请设备码，请稍后再试");

        var ticket = await res.Content.ReadFromJsonAsync<DeviceCodeTicket>(cancellationToken: ct);
        if (ticket is null || string.IsNullOrWhiteSpace(ticket.DeviceCode) ||
            string.IsNullOrWhiteSpace(ticket.UserCode))
            throw new InvalidOperationException("设备码响应不完整，请稍后再试");
        return ticket;
    }

    /// <summary>
    /// 轮询兑换（POST /v1/auth/device/token），直到成功、被拒绝、过期或取消。
    /// <para>第一次轮询前先等一个 interval：立刻请求大概率只会拿到 authorization_pending。</para>
    /// </summary>
    public async Task<DeviceLoginResult> PollAsync(DeviceCodeTicket ticket, CancellationToken ct = default)
    {
        var interval = TimeSpan.FromSeconds(Math.Max(ticket.Interval, 1));
        if (interval < _minInterval) interval = _minInterval;
        var expires = ticket.ExpiresIn > 0 ? ticket.ExpiresIn : 600;
        var deadline = DateTimeOffset.UtcNow.AddSeconds(expires);

        while (DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(interval, ct);

            HttpResponseMessage res;
            try
            {
                res = await _http.PostAsJsonAsync("/v1/auth/device/token",
                    new { device_code = ticket.DeviceCode }, ct);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                continue; // 单次请求超时：按本轮失败处理，下一轮继续
            }
            catch (HttpRequestException)
            {
                continue; // 网络抖动同理：登录不该因为一次断线就失败
            }

            using (res)
            {
                if (res.IsSuccessStatusCode)
                {
                    var result = await res.Content.ReadFromJsonAsync<DeviceLoginResult>(cancellationToken: ct);
                    if (result is null || string.IsNullOrWhiteSpace(result.ApiKey))
                        throw new DeviceLoginFailedException("登录响应缺少 api_key，请重试。");
                    return result; // 200 之后 device_code 已被消费，必须立刻退出
                }

                var (code, message) = await ReadErrorAsync(res, ct);
                switch (code)
                {
                    case "authorization_pending":
                        continue;
                    case "slow_down":
                        interval += TimeSpan.FromSeconds(5);
                        continue;
                    case "access_denied":
                        throw new DeviceLoginCanceledException();
                    case "expired_token":
                    case "invalid_grant":
                        throw new DeviceLoginExpiredException();
                    case "account_banned":
                        throw new DeviceLoginBannedException();
                    default:
                        throw new DeviceLoginFailedException(
                            string.IsNullOrWhiteSpace(message) ? "登录失败，请稍后再试。" : message);
                }
            }
        }

        throw new DeviceLoginExpiredException();
    }

    /// <summary>后端错误体统一是 {"error":{"code","message"}}；解析失败时返回空码。</summary>
    private static async Task<(string? Code, string? Message)> ReadErrorAsync(
        HttpResponseMessage res, CancellationToken ct)
    {
        try
        {
            var body = await res.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.Object)
            {
                var code = err.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String
                    ? c.GetString() : null;
                var message = err.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String
                    ? m.GetString() : null;
                return (code, message);
            }
        }
        catch
        {
            // 非 JSON / 空响应：交给调用方的兜底文案
        }
        return (null, null);
    }
}
