using System.Text.Json.Serialization;

namespace Starcloud.Core.Plugins.Market;

/// <summary>插件市场的一个仓库来源；名称可由用户自定义，Id 用于筛选与去重。</summary>
public sealed class PluginMarketSource
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("url")]
    public string Url { get; set; } = "";

    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; } = true;

    public PluginMarketSource Clone() => new() { Id = Id, Name = Name, Url = Url, Enabled = Enabled };
}

/// <summary>默认仓库与启用的仓库列表解析规则。</summary>
public static class PluginMarketSourceDefaults
{
    public const string OfficialId = "official";
    public const string OfficialName = "Starcloud 官方";
    public const string DefaultOfficialUrl = "https://starcloudfur.cn/v1/plugins";

    public static string OfficialUrl =>
        Environment.GetEnvironmentVariable("STARCLOUD_PLUGIN_MARKET_URL") is { Length: > 0 } url
            ? url.Trim()
            : DefaultOfficialUrl;

    public static PluginMarketSource CreateOfficial() => new()
    {
        Id = OfficialId,
        Name = OfficialName,
        Url = OfficialUrl,
        Enabled = true,
    };

    /// <summary>没有配置任何仓库（含旧版本配置）时回落到官方仓库；配置过则尊重用户的增删改。</summary>
    public static IReadOnlyList<PluginMarketSource> Effective(IEnumerable<PluginMarketSource?>? configured)
    {
        var list = configured?
            .Where(s => s is not null && !string.IsNullOrWhiteSpace(s.Url))
            .Select(s => Sanitize(s!))
            .ToList() ?? [];
        return list.Count > 0 ? list : [CreateOfficial()];
    }

    public static PluginMarketSource Sanitize(PluginMarketSource source)
    {
        var url = (source.Url ?? "").Trim();
        var name = string.IsNullOrWhiteSpace(source.Name) ? url : source.Name.Trim();
        var id = string.IsNullOrWhiteSpace(source.Id) ? url : source.Id.Trim();
        return new PluginMarketSource { Id = id, Name = name, Url = url, Enabled = source.Enabled };
    }
}

/// <summary>规范化后的一条云端插件记录（带来源仓库信息）。</summary>
public sealed record MarketPluginEntry(
    string Id,
    string Name,
    string Version,
    string Description,
    string Author,
    string Category,
    string? DownloadUrl,
    string? Sha256,
    long Size,
    bool Official,
    string ApiVersion,
    IReadOnlyList<string> Permissions,
    string SourceId,
    string SourceName);

/// <summary>单个仓库拉取失败，不影响其他仓库。</summary>
public sealed record MarketSourceFailure(string SourceId, string SourceName, string Url, string Message);

/// <summary>并发拉取并合并后的结果：Entries 按插件 id 去重（保留最高版本），Failures 按源顺序排列。</summary>
public sealed record MarketSourceFetchResult(
    IReadOnlyList<MarketPluginEntry> Entries,
    IReadOnlyList<MarketSourceFailure> Failures,
    IReadOnlyList<PluginMarketSource> Sources);
