// 插件环境常量：API 版本、官方构建标识、官方签名公钥
// 合规声明（plugin-spec.md §7）：插件规范仅提供游戏启动参数扩展、UI 扩展能力；
// 启动器本体不提供、不支持、不接管任何账号身份验证功能。

using System.Text.Json;

namespace Starcloud.Core.Plugins;

/// <summary>插件系统环境常量（官方国内发布版打包时可通过 CI 覆盖标识）</summary>
public static partial class PluginEnvironment
{
    /// <summary>1.x API 版本（现行运行时）</summary>
    public const string ApiVersion = "1.0";

    /// <summary>2.0 API 版本（规范草案；清单与权限模型、整包签名已实现，运行时与声明式 UI 未实现）</summary>
    public const string ApiVersion2 = "2.0";

    /// <summary>本体接受（可通过清单校验）的 API 版本全集</summary>
    public static readonly string[] SupportedApiVersions = [ApiVersion, ApiVersion2];

    /// <summary>
    /// 本体能够实际执行的 API 版本。
    /// 2.0 以「声明式优先」方式加载：清单与能力桥接、整包签名、声明式 UI 已实现；
    /// 但 async 钩子与预算、ctx.tasks.spawn、WASM 运行时、HTML 面板仍未实现，
    /// 这些能力在桥接时一律不给（fail-closed），并在日志里说明原因。
    /// </summary>
    public static readonly string[] RuntimeApiVersions = [ApiVersion, ApiVersion2];

    /// <summary>
    /// 是否官方国内发布版（requires_official_ai 插件仅此构建可启用）。
    /// 默认 false；官方国内渠道打包时置 true。
    /// </summary>
    public const bool OfficialChinaBuild = false;

    /// <summary>部署注入的签名公钥文件名：与可执行文件同目录，随安装包分发。</summary>
    public const string SigningKeysFileName = "plugin-signing-keys.json";

    /// <summary>构建期注入的 1.x 公钥；null = 未注入。</summary>
    private const string? BuiltinOfficialPublicKey = null;

    /// <summary>构建期注入的 2.0 公钥表；空表 = 未注入。</summary>
    private static readonly IReadOnlyDictionary<string, string> BuiltinOfficialPublicKeys =
        new Dictionary<string, string>(StringComparer.Ordinal);

    private static readonly IReadOnlyDictionary<string, string> EmptyKeys =
        new Dictionary<string, string>(StringComparer.Ordinal);

    private static int _signingKeysWarning;

    /// <summary>
    /// 官方插件签名公钥（1.x：ECDSA P-256，SubjectPublicKeyInfo 的 base64）。
    /// 优先级：环境变量 STARCLOUD_PLUGIN_PUBLIC_KEY → 部署注入文件 → 构建期内置。
    /// null = 未注入公钥，所有插件按「第三方未验证」标记。
    /// </summary>
    public static string? OfficialPublicKey =>
        FirstNonEmpty(Environment.GetEnvironmentVariable("STARCLOUD_PLUGIN_PUBLIC_KEY"),
            LoadInjectedKeys().Official, BuiltinOfficialPublicKey);

    /// <summary>
    /// 2.0 官方签名公钥表：keyId → ECDSA P-256 SubjectPublicKeyInfo（base64），用于密钥轮换。
    /// 构建期内置 ← 部署注入文件 ← 环境变量 STARCLOUD_PLUGIN_PUBLIC_KEYS（JSON 对象），后者覆盖前者。
    /// 空表 = 未注入公钥，2.0 签名一律按「未签名」降级（不阻断安装，启用时逐个免责确认）。
    /// </summary>
    public static IReadOnlyDictionary<string, string> OfficialPublicKeys
    {
        get
        {
            var merged = new Dictionary<string, string>(BuiltinOfficialPublicKeys, StringComparer.Ordinal);
            foreach (var (id, key) in LoadInjectedKeys().Keys) merged[id] = key;
            var raw = Environment.GetEnvironmentVariable("STARCLOUD_PLUGIN_PUBLIC_KEYS");
            if (!string.IsNullOrWhiteSpace(raw))
                foreach (var (id, key) in ParseKeysJson(raw)) merged[id] = key;
            return merged;
        }
    }

    private sealed record InjectedKeys(string? Official, IReadOnlyDictionary<string, string> Keys);

    /// <summary>
    /// 读取部署注入文件（<see cref="SigningKeysFileName"/>）：
    /// <c>{ "officialPublicKey": "...", "officialPublicKeys": { "official-2026": "..." } }</c>。
    /// 文件缺失/损坏不阻断启动，损坏时记一次日志（fail-closed：不产生任何信任）。
    /// </summary>
    private static InjectedKeys LoadInjectedKeys()
    {
        var path = Path.Combine(AppContext.BaseDirectory, SigningKeysFileName);
        if (!File.Exists(path)) return new InjectedKeys(null, EmptyKeys);
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            });
            var root = doc.RootElement;
            var official = root.TryGetProperty("officialPublicKey", out var op) &&
                           op.ValueKind == JsonValueKind.String
                ? op.GetString()
                : null;
            var keys = new Dictionary<string, string>(StringComparer.Ordinal);
            if (root.TryGetProperty("officialPublicKeys", out var map) &&
                map.ValueKind == JsonValueKind.Object)
            {
                foreach (var kv in map.EnumerateObject())
                    if (kv.Value.ValueKind == JsonValueKind.String &&
                        kv.Value.GetString() is { Length: > 0 } value)
                        keys[kv.Name] = value;
            }
            return new InjectedKeys(official is { Length: > 0 } ? official : null, keys);
        }
        catch (Exception ex)
        {
            WarnSigningKeysOnce($"插件签名公钥注入文件无法解析：{path}（{ex.Message}）");
            return new InjectedKeys(null, EmptyKeys);
        }
    }

    private static IReadOnlyDictionary<string, string> ParseKeysJson(string raw)
    {
        var keys = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            using var doc = JsonDocument.Parse(raw);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                throw new FormatException("STARCLOUD_PLUGIN_PUBLIC_KEYS 必须是 keyId → 公钥 的 JSON 对象");
            foreach (var kv in doc.RootElement.EnumerateObject())
                if (kv.Value.ValueKind == JsonValueKind.String &&
                    kv.Value.GetString() is { Length: > 0 } value)
                    keys[kv.Name] = value;
        }
        catch (Exception ex)
        {
            WarnSigningKeysOnce($"插件签名公钥环境变量无法解析：{ex.Message}");
        }
        return keys;
    }

    private static string? FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));

    private static void WarnSigningKeysOnce(string message)
    {
        if (Interlocked.Exchange(ref _signingKeysWarning, 1) == 1) return;
        try { Starcloud.Core.Services.LauncherLog.Write("plugin", message); } catch { /* 日志失败不影响裁决 */ }
    }

    /// <summary>该 API 版本是否可通过清单校验</summary>
    public static bool IsSupportedApi(string apiVersion) => SupportedApiVersions.Contains(apiVersion);

    /// <summary>该 API 版本能否在当前本体上执行</summary>
    public static bool CanRunApi(string apiVersion) => RuntimeApiVersions.Contains(apiVersion);
}
