// Nova 时刻数据模型与本地存储（NOVA_DESIGN.md 第 6 节「Nova 时刻」）：
//   存储：%APPDATA%/starcloud-launcher/nova.moments.json（时刻 + 战报 + 候选池）
//   战报卡文本：BuildReportText 按 NOVA_DESIGN.md 文案规范生成。

using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Starcloud.Core.Services;

/// <summary>高光候选提案：用户点头（Accept）才转正为时刻卡片</summary>
public sealed record NovaMomentCandidate(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("event_time")] DateTime EventTime,
    [property: JsonPropertyName("kind")] string Kind,      // challenge / death
    [property: JsonPropertyName("summary")] string Summary,
    [property: JsonPropertyName("caption")] string Caption,
    [property: JsonPropertyName("state")] string State)    // proposed / accepted / dismissed
{
    [JsonIgnore] public string TimeText => EventTime.ToString("HH:mm:ss");

    [JsonIgnore] public string KindText => Kind == "challenge" ? "🏆 挑战达成" : "💀 惨案时刻";
}

/// <summary>
/// Nova 时刻卡片（NOVA_INTEGRATION.md 第 6 节：解说语 / 事件标签 / 坐标 / 时间戳 / 片段范围）。
/// Coordinate 为空 = 日志不可解析，UI 不显示坐标行；对应画面在当次录屏的同一时间点。
/// </summary>
public sealed record NovaMoment(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("created_at")] DateTime CreatedAt,
    [property: JsonPropertyName("event_time")] DateTime EventTime,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("title")] string Title,          // 事件摘要（日志原文）
    [property: JsonPropertyName("caption")] string Caption,      // Nova 解说语
    [property: JsonPropertyName("coordinate")] string? Coordinate,
    [property: JsonPropertyName("clip_range")] string ClipRangeText)
{
    [JsonIgnore] public string TimeText => EventTime.ToString("HH:mm:ss");

    [JsonIgnore] public string KindText => Kind == "challenge" ? "🏆 挑战达成" : "💀 惨案时刻";

}

/// <summary>下机战报卡（NOVA_DESIGN.md：这盘干了啥——时长 / 进度 / 挑战 / 死亡 / 高光）</summary>
public sealed record NovaSessionReport(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("started_at")] DateTime StartedAt,
    [property: JsonPropertyName("ended_at")] DateTime EndedAt,
    [property: JsonPropertyName("version")] string? Version,
    [property: JsonPropertyName("advancements")] int Advancements,
    [property: JsonPropertyName("challenges")] int Challenges,
    [property: JsonPropertyName("deaths")] int Deaths,
    [property: JsonPropertyName("worst_death")] string? WorstDeath,
    [property: JsonPropertyName("moments_saved")] int MomentsSaved)
{
    [JsonIgnore] public string DurationText
    {
        get
        {
            var span = EndedAt - StartedAt;
            return span.TotalHours >= 1
                ? $"{(int)span.TotalHours} 小时 {span.Minutes} 分"
                : $"{Math.Max(1, (int)Math.Ceiling(span.TotalMinutes))} 分钟";
        }
    }
}

public sealed class NovaMomentsService
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    private readonly List<NovaMoment> _moments = [];
    private readonly List<NovaSessionReport> _reports = [];
    private readonly List<NovaMomentCandidate> _candidates = [];

    public NovaMomentsService() => Load();

    // ── 会话状态（NovaService 读取；当前无写入方） ──

    public bool IsSessionActive { get; private set; }

    public string? SessionVersion { get; private set; }

    public DateTime SessionStart { get; private set; }

    public IReadOnlyList<NovaMomentCandidate> Candidates => _candidates;

    public IReadOnlyList<NovaMoment> Moments => _moments;

    public IReadOnlyList<NovaSessionReport> Reports => _reports;

    public NovaSessionReport? LastReport =>
        _reports.OrderByDescending(r => r.EndedAt).FirstOrDefault();

    /// <summary>战报文本（NOVA_DESIGN.md 文案规范：具体不空谈，只写事实）</summary>
    public string BuildReportText(NovaSessionReport r)
    {
        var sb = new StringBuilder("【本局记录】");
        sb.Append($"\n• 对局：{r.StartedAt:HH:mm} ~ {r.EndedAt:HH:mm}（{r.DurationText}）");
        if (!string.IsNullOrEmpty(r.Version)) sb.Append($"\n• 版本：{r.Version}");
        sb.Append($"\n• 进度：解锁 {r.Advancements} 个，其中挑战 {r.Challenges} 个");
        sb.Append($"\n• 死亡：{r.Deaths} 次{(string.IsNullOrEmpty(r.WorstDeath) ? "" : $"（其中：{TrimForEcho(r.WorstDeath)}）")}");
        sb.Append($"\n• 记录：已保存 {r.MomentsSaved} 个时刻");
        if (r.Advancements + r.Challenges + r.Deaths == 0)
            sb.Append("\n本局日志中没有可记录的事件（可能全程未产生进度、挑战或死亡事件）。");
        return sb.ToString();
    }

    private static string TrimForEcho(string s) => s.Length <= 24 ? s : s[..24] + "…";

    // ── 持久化（只读加载） ──

    private sealed record MomentsStore(
        [property: JsonPropertyName("moments")] List<NovaMoment> Moments,
        [property: JsonPropertyName("reports")] List<NovaSessionReport> Reports,
        [property: JsonPropertyName("candidates")] List<NovaMomentCandidate> Candidates);

    private void Load()
    {
        try
        {
            if (!File.Exists(LauncherPaths.NovaMomentsFile)) return;
            var store = JsonSerializer.Deserialize<MomentsStore>(
                File.ReadAllText(LauncherPaths.NovaMomentsFile), JsonOpts);
            if (store is null) return;
            // readonly 字段不能整体重赋值，改清空后填充
            _moments.Clear();
            if (store.Moments is not null) _moments.AddRange(store.Moments);
            _reports.Clear();
            if (store.Reports is not null) _reports.AddRange(store.Reports);
            _candidates.Clear();
            if (store.Candidates is not null) _candidates.AddRange(store.Candidates);
        }
        catch
        {
            _moments.Clear();
            _reports.Clear();
            _candidates.Clear();
        }
    }
}
