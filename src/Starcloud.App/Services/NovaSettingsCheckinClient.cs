using System.Net.Http.Headers;
using System.Text.Json;
using Starcloud.Core.Services;

namespace Starcloud.App.Services;

/// <summary>Explicit check-in requests; malformed data stays unknown.</summary>
internal sealed class NovaSettingsCheckinClient(HttpClient http)
{
    public async Task<LauncherCloudService.CheckinStatus> RequestAsync(StarcloudSession session, bool checkIn, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(checkIn ? HttpMethod.Post : HttpMethod.Get, StarcloudIdService.AuthBaseUrl + "/v1/checkin");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.ApiKey);
        using var response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode) throw new HttpRequestException("签到服务请求失败。", null, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("signed_today", out var signed) || signed.ValueKind is not (JsonValueKind.True or JsonValueKind.False)
            || !root.TryGetProperty("reward_tokens", out var reward) || !reward.TryGetInt32(out var rewardValue) || rewardValue < 0
            || !root.TryGetProperty("streak", out var streak) || !streak.TryGetInt32(out var streakValue) || streakValue < 0
            || !root.TryGetProperty("month_days", out var days) || !days.TryGetInt32(out var daysValue) || daysValue < 0)
            throw new InvalidDataException("签到服务返回了无效状态。");
        return new LauncherCloudService.CheckinStatus(signed.GetBoolean(), rewardValue, streakValue, daysValue);
    }
}
