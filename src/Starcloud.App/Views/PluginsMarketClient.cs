using System.Net.Http;
using System.Security.Cryptography;
using CommunityToolkit.Mvvm.ComponentModel;
using Starcloud.Core.Plugins.Market;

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
    /// <summary>来源仓库 id（用于仓库筛选）</summary>
    public string SourceId { get; init; } = "";
    /// <summary>来源仓库显示名（用户可自定义）</summary>
    public string SourceName { get; init; } = "";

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
    public bool ShowSourceChip => !string.IsNullOrWhiteSpace(SourceName)
        && !string.Equals(SourceName, PluginMarketSourceDefaults.OfficialName, StringComparison.Ordinal);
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

/// <summary>多仓库拉取结果（App 视角）：目录条目已统一为 PluginsMarketEntry。</summary>
public sealed record PluginsMarketFetchResult(
    IReadOnlyList<PluginsMarketEntry> Entries,
    IReadOnlyList<MarketSourceFailure> Failures,
    IReadOnlyList<PluginMarketSource> Sources);

public interface IPluginMarketSource
{
    Task<PluginsMarketFetchResult> FetchAsync(IReadOnlyList<PluginMarketSource> sources, CancellationToken ct = default);
    Task<string> DownloadAsync(PluginsMarketEntry entry, CancellationToken ct = default);
}

/// <summary>
/// 插件市场目录：按仓库并发拉取（解析与去重逻辑在 Core 的 <see cref="MarketSourceClient"/>）。
/// 本地调试可用 STARCLOUD_PLUGIN_MARKET_URL 指向其他地址。
/// </summary>
public sealed class HttpPluginMarketSource : IPluginMarketSource
{
    private const long MaxPackageBytes = 256L * 1024 * 1024;
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(25) };
    private readonly MarketSourceClient _client;

    public HttpPluginMarketSource(MarketSourceClient? client = null) => _client = client ?? new MarketSourceClient();

    public static string Endpoint => PluginMarketSourceDefaults.OfficialUrl;

    public async Task<PluginsMarketFetchResult> FetchAsync(
        IReadOnlyList<PluginMarketSource> sources,
        CancellationToken ct = default)
    {
        var result = await _client.FetchAsync(sources, ct).ConfigureAwait(false);
        var entries = result.Entries.Select(e => new PluginsMarketEntry
        {
            Id = e.Id,
            Name = e.Name,
            Version = e.Version,
            Description = e.Description,
            Author = e.Author,
            Category = e.Category,
            DownloadUrl = e.DownloadUrl,
            Sha256 = e.Sha256,
            Size = e.Size,
            Official = e.Official,
            ApiVersion = e.ApiVersion,
            Permissions = e.Permissions,
            SourceId = e.SourceId,
            SourceName = e.SourceName,
        }).ToList();
        return new PluginsMarketFetchResult(entries, result.Failures, result.Sources);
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
}
