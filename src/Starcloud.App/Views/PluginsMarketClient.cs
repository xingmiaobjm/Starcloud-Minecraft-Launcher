using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using Starcloud.Core.Plugins;

namespace Starcloud.App.Views;

/// <summary>
/// 云端插件市场的一条目录记录。它只描述“可以下载什么”，不参与插件运行；
/// 安装后仍由 <see cref="PluginsPageBackend.InstallAsync"/> 校验清单、完整性与签名。
/// </summary>
public sealed class PluginsMarketEntry : ObservableObject
{
    private string _installedVersion = "";
    public required string Id { get; init; }
    public required string Name { get; init; }
    public string Version { get; init; } = "";
    public string Description { get; init; } = "";
    public string Author { get; init; } = "";
    public string Category { get; init; } = "实用工具";
    public string? DownloadUrl { get; init; }
    public string? Sha256 { get; init; }
    public long Size { get; init; }
    public bool Official { get; init; }
    public string ApiVersion { get; init; } = "";
    public IReadOnlyList<string> Permissions { get; init; } = [];

    public bool IsInstalled => _installedVersion.Length > 0;
    public bool CanInstall => !IsInstalled && !string.IsNullOrWhiteSpace(DownloadUrl);
    public bool ShowInstall => CanInstall;
    public bool ShowManage => IsInstalled;
    public string InstalledVersion => _installedVersion;
    public string StatusText => IsInstalled ? $"已安装 {_installedVersion}" : CanInstall ? "未安装" : "暂不可安装";
    public string ActionText => IsInstalled ? "管理" : "安装";
    public string DescriptionText => string.IsNullOrWhiteSpace(Description) ? "未提供描述" : Description;
    public string AuthorText => string.IsNullOrWhiteSpace(Author) ? "未知作者" : Author;
    public string VersionText => string.IsNullOrWhiteSpace(Version) ? "—" : $"v{Version.TrimStart('v', 'V')}";
    public bool ShowVersionChip => !string.IsNullOrWhiteSpace(Version);
    public string ApiText => string.IsNullOrWhiteSpace(ApiVersion) ? "" : $"API {ApiVersion}";
    public bool ShowApiChip => !string.IsNullOrWhiteSpace(ApiVersion);
    public string TrustText => Official ? "官方" : "社区";
    public bool ShowOfficialChip => Official;
    public bool ShowCommunityChip => !Official;
    public string PermissionsText => Permissions.Count == 0 ? "无特殊权限" : string.Join("、", Permissions);
    public string SizeText => Size <= 0 ? "大小未知"
        : Size >= 1024L * 1024 ? $"{Size / 1024d / 1024d:F1} MB"
        : $"{Math.Max(1, Size / 1024)} KB";
    public string MetaText => $"{AuthorText} · {VersionText} · {SizeText}";
    public string CategoryTitle => Category;
    public string IconGlyph => Category switch
    {
        "应用插件" => "\uEABC",
        "开发者工具" => "\uEC24",
        _ => "\uEA93",
    };

    public void SetInstalledVersion(string? version)
    {
        var next = (version ?? "").Trim();
        if (_installedVersion == next) return;
        _installedVersion = next;
        OnPropertyChanged(nameof(InstalledVersion));
        OnPropertyChanged(nameof(IsInstalled));
        OnPropertyChanged(nameof(CanInstall));
        OnPropertyChanged(nameof(ShowInstall));
        OnPropertyChanged(nameof(ShowManage));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(ActionText));
    }
}

public interface IPluginMarketSource
{
    Task<IReadOnlyList<PluginsMarketEntry>> ListAsync(CancellationToken ct = default);
    Task<string> DownloadAsync(PluginsMarketEntry entry, CancellationToken ct = default);
}

/// <summary>
/// 插件市场目录：GET https://starcloudfur.cn/v1/plugins。
/// 服务端返回数组，或 { "plugins": [...] } / { "items": [...] } / { "data": ... } 包装。
/// 本地调试可用 STARCLOUD_PLUGIN_MARKET_URL 指向其他地址。
/// </summary>
public sealed class HttpPluginMarketSource : IPluginMarketSource
{
    private const long MaxPackageBytes = 256L * 1024 * 1024;
    private const string DefaultEndpoint = "https://starcloudfur.cn/v1/plugins";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(25) };
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    public static string Endpoint =>
        Environment.GetEnvironmentVariable("STARCLOUD_PLUGIN_MARKET_URL") is { Length: > 0 } url
            ? url.Trim()
            : DefaultEndpoint;

    public async Task<IReadOnlyList<PluginsMarketEntry>> ListAsync(CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, Endpoint);
        req.Headers.UserAgent.ParseAdd("Starcloud/PluginMarket");
        using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"市场服务返回 HTTP {(int)resp.StatusCode}。");
        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        if (!TryFindArray(doc.RootElement, out var array))
            throw new InvalidDataException("市场返回的数据里没有插件列表。");

        var entries = new List<PluginsMarketEntry>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var id = ReadString(item, "id", "plugin_id", "pluginId");
            var name = ReadString(item, "name", "title", "display_name", "displayName");
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name)) continue;
            if (!PluginManifest.IsValidPluginId(id) || !ids.Add(id)) continue;
            entries.Add(new PluginsMarketEntry
            {
                Id = id,
                Name = name,
                Version = ReadString(item, "version", "latest_version", "latestVersion") ?? "",
                Description = ReadString(item, "description", "summary", "intro") ?? "",
                Author = ReadString(item, "author", "publisher", "developer") ?? "",
                Category = NormalizeCategory(ReadString(item, "category", "kind", "type")),
                DownloadUrl = ReadString(item, "download_url", "downloadUrl", "package_url", "packageUrl", "url"),
                Sha256 = ReadString(item, "sha256", "checksum", "package_sha256", "packageSha256"),
                Size = ReadLong(item, "size", "package_size", "packageSize", "file_size", "fileSize"),
                Official = ReadBool(item, "official", "verified", "is_official", "isOfficial"),
                ApiVersion = ReadString(item, "api_version", "apiVersion", "api") ?? "",
                Permissions = ReadList(item, "permissions", "permission"),
            });
        }
        return entries;
    }

    public async Task<string> DownloadAsync(PluginsMarketEntry entry, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(entry.DownloadUrl))
            throw new InvalidOperationException("该插件没有提供下载地址。");
        if (!Uri.TryCreate(entry.DownloadUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException("插件下载地址必须是 HTTPS。");

        var directory = Path.Combine(Path.GetTempPath(), "starcloud-plugin-market");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"{entry.Id}-{Guid.NewGuid():N}{PackageExtension(uri)}");
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, uri);
            req.Headers.UserAgent.ParseAdd("Starcloud/PluginMarket");
            using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!resp.IsSuccessStatusCode)
                throw new HttpRequestException($"下载失败：HTTP {(int)resp.StatusCode}。");
            if (resp.Content.Headers.ContentLength is > MaxPackageBytes)
                throw new InvalidDataException("插件包超过 256 MB，已停止下载。");

            await using (var input = await resp.Content.ReadAsStreamAsync(ct))
            await using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                long total = 0;
                int read;
                while ((read = await input.ReadAsync(buffer, ct)) > 0)
                {
                    total += read;
                    if (total > MaxPackageBytes) throw new InvalidDataException("插件包超过 256 MB，已停止下载。");
                    await output.WriteAsync(buffer.AsMemory(0, read), ct);
                }
            }

            if (!string.IsNullOrWhiteSpace(entry.Sha256))
            {
                await using var file = File.OpenRead(path);
                var actual = Convert.ToHexString(await SHA256.HashDataAsync(file, ct));
                if (!string.Equals(actual, entry.Sha256.Trim(), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("插件包 SHA-256 与市场记录不一致，已丢弃下载。");
            }
            return path;
        }
        catch
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
            throw;
        }
    }

    private static string PackageExtension(Uri uri)
    {
        var ext = Path.GetExtension(uri.AbsolutePath).ToLowerInvariant();
        return ext is ".mclplug" or ".scplug" or ".hmplug" or ".zip" ? ext : ".mclplug";
    }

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

    private static string NormalizeCategory(string? raw) => raw?.Trim().ToLowerInvariant() switch
    {
        "application" or "app" or "应用" or "应用插件" => "应用插件",
        "developer" or "dev" or "developer_tools" or "developertools" or "开发者工具" => "开发者工具",
        _ => "实用工具",
    };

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
