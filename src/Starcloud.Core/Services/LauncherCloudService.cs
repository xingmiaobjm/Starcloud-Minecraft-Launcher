// 启动器云服务的契约类型（远程配置 / 签到状态）。

using System.Text.Json.Serialization;

namespace Starcloud.Core.Services;

/// <summary>启动器远程配置（/v1/launcher/config）。拉不到时全部用默认值。</summary>
public sealed record LauncherRemoteConfig
{
    /// <summary>联机功能总开关（大厅/房间/我的）。默认开；服务端维护或出事时可整体关掉</summary>
    [JsonPropertyName("multiplayer")]
    public bool Multiplayer { get; init; } = true;

    /// <summary>服务器公告（可空）：显示在设置页更新卡片上</summary>
    [JsonPropertyName("notice")]
    public string? Notice { get; init; }

    /// <summary>
    /// 反馈表单地址（双击标题 → 诊断弹窗里的「打开反馈表单」）。云端可静默换链接，
    /// 不必发版；字段缺失时用内置默认值，非法地址由 <see cref="FeedbackLink"/> 回落。
    /// </summary>
    [JsonPropertyName("feedback_url")]
    public string? FeedbackUrl { get; init; } = FeedbackLink.Default;

    public static LauncherRemoteConfig Default { get; } = new();
}

public sealed class LauncherCloudService
{
    /// <summary>签到状态（服务端 /v1/checkin 字段绑定：snake_case ↔ PascalCase）。</summary>
    public sealed record CheckinStatus(
        [property: JsonPropertyName("signed_today")] bool SignedToday,
        [property: JsonPropertyName("reward_tokens")] int RewardTokens,
        [property: JsonPropertyName("streak")] int Streak,
        [property: JsonPropertyName("month_days")] int MonthDays)
    {
        public string Summary => SignedToday
            ? $"已签到，+{RewardTokens} token，连续 {Streak} 天，本月 {MonthDays} 天"
            : "今天还没签到";
    }
}
