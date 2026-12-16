using System.Globalization;
using System.Net.Http;
using System.Text.Json;

namespace Starcloud.Core.Plugins.Market;

/// <summary>
/// 多仓库插件市场客户端：按配置的仓库并发拉取，沿用同一套市场响应 schema，
/// 按插件 id 去重保留最高版本；单个仓库超时/报错只记入 Failures，不影响其他仓库。
/// </summary>
public sealed class MarketSourceClient
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(25);
    private static readonly HttpClient SharedHttp = new() { Timeout = Timeout.InfiniteTimeSpan };
    private readonly HttpClient _http;
    private readonly TimeSpan _sourceTimeout;

    public MarketSourceClient(HttpClient? http = null, TimeSpan? sourceTimeout = null)
    {
        _http = http ?? SharedHttp;
        _sourceTimeout = sourceTimeout is { } timeout && timeout > TimeSpan.Zero ? timeout : DefaultTimeout;
    }

    public async Task<MarketSourceFetchResult> FetchAsync(
        IEnumerable<PluginMarketSource>? configured,
        CancellationToken ct = default)
    {
        var sources = PluginMarketSourceDefaults.Effective(configured)
            .Where(s => s.Enabled)
            .ToList();
        if (sources.Count == 0)
            return new MarketSourceFetchResult([], [], []);

        var fetched = await Task.WhenAll(sources.Select(source => FetchOneAsync(source, ct))).ConfigureAwait(false);

        var order = new List<string>();
        var byId = new Dictionary<string, MarketPluginEntry>(StringComparer.Ordinal);
        var failures = new List<MarketSourceFailure>();
        foreach (var (_, entries, failure) in fetched)
        {
            if (failure is not null)
            {
                failures.Add(failure);
                continue;
            }
            foreach (var entry in entries)
            {
                if (byId.TryGetValue(entry.Id, out var current))
                {
                    if (CompareVersions(entry.Version, current.Version) > 0)
                        byId[entry.Id] = entry;
                    continue;
                }
                order.Add(entry.Id);
                byId[entry.Id] = entry;
            }
        }

        var merged = order.Select(id => byId[id]).ToList();
        return new MarketSourceFetchResult(merged, failures, sources);
    }

    private async Task<(PluginMarketSource Source, IReadOnlyList<MarketPluginEntry> Entries, MarketSourceFailure? Failure)> FetchOneAsync(
        PluginMarketSource source,
        CancellationToken ct)
    {
        if (!Uri.TryCreate(source.Url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            return (source, [], Failure(source, "仓库地址必须是有效的 http(s) URL"));

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(_sourceTimeout);
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, uri);
            req.Headers.UserAgent.ParseAdd("Starcloud/PluginMarket");
            using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                return (source, [], Failure(source, $"服务返回 HTTP {(int)resp.StatusCode}"));

            await using var stream = await resp.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: timeout.Token).ConfigureAwait(false);
            return (source, ParseEntries(doc.RootElement, source), null);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return (source, [], Failure(source, $"请求超时（{_sourceTimeout.TotalSeconds:0.#} 秒）"));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var message = ex is HttpRequestException ? $"网络错误：{ex.Message}"
                : ex is JsonException ? $"返回数据不是有效 JSON：{ex.Message}"
                : ex.Message;
            return (source, [], Failure(source, message));
        }
    }

    private static MarketSourceFailure Failure(PluginMarketSource source, string message) =>
        new(source.Id, source.Name, source.Url, string.IsNullOrWhiteSpace(message) ? "未知错误" : message);

    private static IReadOnlyList<MarketPluginEntry> ParseEntries(JsonElement root, PluginMarketSource source)
    {
        if (!TryFindArray(root, out var array))
            throw new InvalidDataException("返回的数据里没有插件列表");

        var entries = new List<MarketPluginEntry>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var id = ReadString(item, "id", "plugin_id", "pluginId");
            var name = ReadString(item, "name", "title", "display_name", "displayName");
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name)) continue;
            if (!PluginManifest.IsValidPluginId(id) || !ids.Add(id)) continue;
            entries.Add(new MarketPluginEntry(
                Id: id,
                Name: name,
                Version: ReadString(item, "version", "latest_version", "latestVersion") ?? "",
                Description: ReadString(item, "description", "summary", "intro") ?? "",
                Author: ReadString(item, "author", "publisher", "developer") ?? "",
                Category: NormalizeCategory(ReadString(item, "category", "kind", "type")),
                DownloadUrl: ReadString(item, "download_url", "downloadUrl", "package_url", "packageUrl", "url"),
                Sha256: ReadString(item, "sha256", "checksum", "package_sha256", "packageSha256"),
                Size: ReadLong(item, "size", "package_size", "packageSize", "file_size", "fileSize"),
                Official: ReadBool(item, "official", "verified", "is_official", "isOfficial"),
                ApiVersion: ReadString(item, "api_version", "apiVersion", "api") ?? "",
                Permissions: ReadList(item, "permissions", "permission"),
                SourceId: source.Id,
                SourceName: source.Name));
        }
        return entries;
    }

    /// <summary>比较两个版本号：核心段按数字逐段比较（1.10.0 &gt; 1.2.0），非数字则退回字符串比较。</summary>
    public static int CompareVersions(string? left, string? right)
    {
        var l = ParseVersion(left);
        var r = ParseVersion(right);
        if (l is not null && r is not null)
        {
            var length = Math.Max(l.Length, r.Length);
            for (var i = 0; i < length; i++)
            {
                var x = i < l.Length ? l[i] : 0;
                var y = i < r.Length ? r[i] : 0;
                if (x != y) return x < y ? -1 : 1;
            }
            return 0;
        }
        if (l is not null) return 1;
        if (r is not null) return -1;
        return string.CompareOrdinal(NormalizeVersion(left).ToLowerInvariant(), NormalizeVersion(right).ToLowerInvariant());
    }

    private static string NormalizeVersion(string? raw)
    {
        var value = (raw ?? "").Trim().TrimStart('v', 'V');
        var cut = value.IndexOfAny(['-', '+']);
        return cut >= 0 ? value[..cut] : value;
    }

    private static long[]? ParseVersion(string? raw)
    {
        var value = NormalizeVersion(raw);
        if (value.Length == 0) return [];
        var parts = value.Split('.');
        var numbers = new long[parts.Length];
        for (var i = 0; i < parts.Length; i++)
        {
            if (!long.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out numbers[i]))
                return null;
        }
        return numbers;
    }

    private static string NormalizeCategory(string? raw) => raw?.Trim().ToLowerInvariant() switch
    {
        "application" or "app" or "应用" or "应用插件" => "应用插件",
        "developer" or "dev" or "developer_tools" or "developertools" or "开发者工具" => "开发者工具",
        _ => "实用工具",
    };

    private static bool TryFindArray(JsonElement element, out JsonElement array)
    {
        if (element.ValueKind == JsonValueKind.Array) { array = element; return true; }
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var key in new[] { "plugins", "items", "data" })
            {
                if (!TryGetProperty(element, key, out var child)) continue;
                if (TryFindArray(child, out array)) return true;
            }
        }
        array = default;
        return false;
    }

    private static string? ReadString(JsonElement obj, params string[] names)
    {
        if (!TryGetAny(obj, out var value, names)) return null;
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString()?.Trim(),
            JsonValueKind.Number => value.GetRawText(),
            _ => null,
        };
    }

    private static long ReadLong(JsonElement obj, params string[] names)
    {
        if (!TryGetAny(obj, out var value, names)) return 0;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number)) return number;
        return value.ValueKind == JsonValueKind.String && long.TryParse(value.GetString(), out number) ? number : 0;
    }

    private static bool ReadBool(JsonElement obj, params string[] names)
    {
        if (!TryGetAny(obj, out var value, names)) return false;
        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.String => bool.TryParse(value.GetString(), out var parsed) && parsed,
            _ => false,
        };
    }

    private static IReadOnlyList<string> ReadList(JsonElement obj, params string[] names)
    {
        if (!TryGetAny(obj, out var value, names)) return [];
        if (value.ValueKind == JsonValueKind.Array)
            return value.EnumerateArray()
                .Where(v => v.ValueKind == JsonValueKind.String)
                .Select(v => v.GetString()?.Trim())
                .Where(v => !string.IsNullOrWhiteSpace(v))
                .Cast<string>()
                .ToArray();
        if (value.ValueKind == JsonValueKind.String)
            return (value.GetString() ?? "").Split([',', ';', '、'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return [];
    }

    private static bool TryGetAny(JsonElement obj, out JsonElement value, params string[] names)
    {
        foreach (var name in names)
            if (TryGetProperty(obj, name, out value)) return true;
        value = default;
        return false;
    }

    private static bool TryGetProperty(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.TryGetProperty(name, out value)) return true;
        foreach (var property in obj.EnumerateObject())
        {
            if (!string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)) continue;
            value = property.Value;
            return true;
        }
        value = default;
        return false;
    }
}
