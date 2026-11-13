using System.Text.Json;
using Starcloud.Core.Services;

namespace Starcloud.App.ViewModels;

/// <summary>Settings-only projections. Never retain a credential in a row presented to the UI.</summary>
public sealed record NovaSettingsProfileRow(string Id, string Name, string Detail, bool IsActive);
public sealed record NovaSettingsPreset(string Name, string BaseUrl, bool KeyRequired, string[] Models);
public sealed record NovaSettingsMemory(string Stats, string Report);

public static class NovaSettingsData
{
    public static IReadOnlyList<NovaSettingsPreset> Presets { get; } =
    [
        new("DeepSeek", "https://api.deepseek.com/v1", true, ["deepseek-chat", "deepseek-reasoner"]),
        new("OpenAI", "https://api.openai.com/v1", true, ["gpt-4o", "gpt-4o-mini", "gpt-4.1", "gpt-4.1-mini", "o4-mini"]),
        new("通义千问 Qwen（阿里云百炼）", "https://dashscope.aliyuncs.com/compatible-mode/v1", true, ["qwen-plus", "qwen-turbo", "qwen-max", "qwq-plus"]),
        new("智谱 GLM", "https://open.bigmodel.cn/api/paas/v4", true, ["glm-4-plus", "glm-4-air", "glm-4-flash", "glm-4.5"]),
        new("Moonshot Kimi", "https://api.moonshot.cn/v1", true, ["kimi-k2-0905-preview", "moonshot-v1-128k", "moonshot-v1-32k", "moonshot-v1-8k"]),
        new("OpenRouter", "https://openrouter.ai/api/v1", true, ["openai/gpt-4o-mini", "anthropic/claude-sonnet-4", "google/gemini-2.5-flash", "deepseek/deepseek-chat"]),
        new("硅基流动 SiliconFlow", "https://api.siliconflow.cn/v1", true, ["deepseek-ai/DeepSeek-V3", "deepseek-ai/DeepSeek-R1", "Qwen/Qwen2.5-72B-Instruct"]),
        new("Ollama（本机，无需 Key）", "http://127.0.0.1:11434/v1", false, ["qwen3", "llama3.1", "deepseek-r1"]),
        new("自定义（手填接入地址，可不填 Key）", "", false, []),
    ];

    public static string HideCredentials(string text, IEnumerable<string?> secrets)
    {
        foreach (var secret in secrets.Where(s => !string.IsNullOrEmpty(s)).OrderByDescending(s => s!.Length))
            text = text.Replace(secret!, "[凭据已隐藏]", StringComparison.Ordinal);
        return text;
    }

    public static IReadOnlyList<NovaSettingsProfileRow> ProfileRows(LauncherSettings settings, string? sessionKey = null)
    {
        var secrets = settings.NovaLlmProfiles.Select(p => p.ApiKey).Append(sessionKey).Append(settings.NovaLlmApiKey).ToArray();
        var active = settings.ActiveLlmProfile()?.Id;
        return settings.NovaLlmProfiles.Select(p => new NovaSettingsProfileRow(p.Id,
            HideCredentials(string.IsNullOrWhiteSpace(p.Name) ? p.Model : p.Name, secrets),
            HideCredentials($"{DisplayEndpoint(p.BaseUrl)} · {p.Model}", secrets), p.Id == active)).ToArray();
    }

    private static string DisplayEndpoint(string raw) => Uri.TryCreate(raw, UriKind.Absolute, out var uri)
        && uri.Scheme is "http" or "https"
        ? uri.GetComponents(UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.SafeUnescaped)
        : "接入地址无效，请删除后重新添加";

    public static string ValidateEndpoint(string raw)
    {
        var normalized = LlmEndpoint.NormalizeBaseUrl(raw);
        if (!Uri.TryCreate(normalized, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http")
            || string.IsNullOrEmpty(uri.Host)) throw new ArgumentException("请填写有效的 HTTP 或 HTTPS 接入地址。");
        if (uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0)
            throw new ArgumentException("接入地址不能含用户名、密码、查询参数或片段；凭据请填入专用输入框。");
        return normalized;
    }

    public static NovaLlmProfile CreateProfile(string name, string address, string key, string model, bool keyRequired)
    {
        var url = ValidateEndpoint(address);
        if (string.IsNullOrWhiteSpace(model)) throw new ArgumentException("请选择或填写模型名。");
        if (keyRequired && string.IsNullOrWhiteSpace(key)) throw new ArgumentException("请填入该服务商的 API Key。");
        return new NovaLlmProfile { Name = name.Trim(), BaseUrl = url, ApiKey = key.Trim(), Model = model.Trim() };
    }

    public static void AddProfile(LauncherSettings settings, NovaLlmProfile profile)
    {
        var first = settings.NovaLlmProfiles.Count == 0;
        settings.NovaLlmProfiles.Add(profile);
        if (first) settings.NovaLlmActiveId = profile.Id;
    }

    public static void ActivateProfile(LauncherSettings settings, string id)
    {
        if (!settings.NovaLlmProfiles.Any(p => p.Id == id)) throw new InvalidOperationException("该模型已不存在，请刷新页面。");
        settings.NovaLlmActiveId = id;
    }

    public static void DeleteProfile(LauncherSettings settings, string id)
    {
        var active = settings.ActiveLlmProfile()?.Id;
        var deletedLegacy = settings.NovaLlmProfiles.Any(p => p.Id == id
            && p.BaseUrl == settings.NovaLlmBaseUrl && p.Model == settings.NovaLlmModel);
        settings.NovaLlmProfiles.RemoveAll(p => p.Id == id);
        if (active == id) settings.NovaLlmActiveId = settings.NovaLlmProfiles.FirstOrDefault()?.Id;
        // Core migrates these legacy fields back into a profile on next launch.
        // Clear them only when their matching profile was explicitly deleted.
        if (deletedLegacy)
        { settings.NovaLlmBaseUrl = ""; settings.NovaLlmApiKey = ""; settings.NovaLlmModel = ""; }
    }

    public static string QuotaHint(LauncherSettings settings, StarcloudSession? session, NovaQuota? quota)
    {
        if (session is null) return "还没登录 Starcloud ID：登录后 Nova 走云端模型，额度记在账号上。";
        if (!settings.NovaGatewayEnabled) return "云端模型已关闭；开启后可刷新当前账户的额度。";
        if (NovaGatewayClient.HasOwnModel(settings)) return "已接入你自己的模型：Nova 优先用它，云端模型只在它不可用时兜底，所以这里不显示云端额度。";
        if (!NovaGatewayClient.CanUse(settings, session)) return "当前会话无法使用云端模型，请重新登录。";
        return quota is { Limit: > 0 } ? "" : "还没取到当前账户的额度数值（可点右上角刷新）。";
    }

    public static NovaSettingsMemory ReadMemory(string path)
    {
        if (!File.Exists(path)) return new("已记录对局 0 场 · 收藏时刻 0 个", "暂无回顾。");
        // Core's tolerant loader treats corruption as empty. Validate first so unknown never becomes zero.
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("reports", out var reports)
            || !root.TryGetProperty("moments", out var moments)
            || reports.ValueKind != JsonValueKind.Array || moments.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("游戏记录文件格式不正确。");
        var parsedReports = reports.Deserialize<List<NovaSessionReport>>()!;
        var parsedMoments = moments.Deserialize<List<NovaMoment>>()!;
        if (parsedReports.Any(r => r is null || string.IsNullOrWhiteSpace(r.Id) || r.StartedAt == default
                || r.EndedAt < r.StartedAt || r.Advancements < 0 || r.Challenges < 0 || r.Deaths < 0 || r.MomentsSaved < 0)
            || parsedMoments.Any(m => m is null || string.IsNullOrWhiteSpace(m.Id) || m.EventTime == default))
            throw new InvalidDataException("游戏记录包含无效项目。");
        var last = parsedReports.OrderByDescending(r => r.EndedAt).FirstOrDefault();
        return new($"已记录对局 {parsedReports.Count} 场 · 收藏时刻 {parsedMoments.Count} 个",
            last is null ? "暂无回顾。" : new NovaMomentsService().BuildReportText(last));
    }
}
