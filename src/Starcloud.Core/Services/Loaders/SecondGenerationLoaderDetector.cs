using System.Text;
using System.Text.Json;
using Starcloud.Stellaria.Kernel.Contracts;

namespace Starcloud.Core.Services.Loaders;

/// <summary>
/// 加载器识别：沿 inheritsFrom 链读版本 JSON、mmc-pack 与启动参数，
/// 用库坐标、mainClass、tweakClass、launchTarget 多路取证。
/// <para>由系统插件 starcloud.loader-detection 注册为 ILoaderDetector。</para>
/// </summary>
public sealed class SecondGenerationLoaderDetector : ILoaderDetector
{
    private const int MaxDepth = 8;

    /// <summary>混合加载器时的主加载器优先级（数组靠前优先）。</summary>
    private static readonly string[] KindPriority =
    [
        LoaderKinds.Cleanroom,
        LoaderKinds.NeoForge,
        LoaderKinds.Forge,
        LoaderKinds.Quilt,
        LoaderKinds.LegacyFabric,
        LoaderKinds.Ornithe,
        LoaderKinds.Babric,
        LoaderKinds.Fabric,
        LoaderKinds.LiteLoader,
        LoaderKinds.OptiFine,
        LoaderKinds.Rift,
    ];

    public LoaderInfo ResolveFromId(string versionId)
    {
        var (kind, loaderVersion) = LoaderIdParser.Resolve(versionId);
        return new LoaderInfo(kind, LoaderIdParser.ResolveMc(versionId), loaderVersion, Evidence: "id");
    }

    public LoaderInfo Detect(string dotMinecraft, string versionId)
    {
        if (string.IsNullOrWhiteSpace(dotMinecraft) || string.IsNullOrWhiteSpace(versionId))
            return new LoaderInfo(LoaderKinds.Vanilla, null, null, Evidence: "empty");

        var evidence = new VersionEvidence();
        ReadChain(dotMinecraft, versionId.Trim(), evidence);
        ReadMmcPackNearRoot(dotMinecraft, evidence);

        var mc = ExtractMc(evidence, versionId);
        var hits = new List<LoaderHit>();
        var seenKinds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Hit(string kind, string? version, string source)
        {
            var index = hits.FindIndex(h => string.Equals(h.Kind, kind, StringComparison.OrdinalIgnoreCase));
            if (index < 0)
            {
                hits.Add(new LoaderHit(kind, version, source));
                seenKinds.Add(kind);
                return;
            }
            // 同类命中：补全版本号/证据，但不重复添加
            var existing = hits[index];
            if (string.IsNullOrEmpty(existing.Version) && !string.IsNullOrEmpty(version))
                hits[index] = existing with { Version = version, Source = existing.Source + "; " + source };
            else if (!existing.Source.Contains(source, StringComparison.Ordinal))
                hits[index] = existing with { Source = existing.Source + "; " + source };
        }

        // 1) mmc-pack 组件（Prism/MultiMC 导入实例的权威声明）
        foreach (var (uid, version) in evidence.Components)
        {
            var id = uid.ToLowerInvariant();
            if (id == "net.minecraft") continue;
            if (id is "net.minecraftforge") Hit(LoaderKinds.Forge, version, $"mmc:{uid}");
            else if (id.StartsWith("net.neoforged", StringComparison.Ordinal)) Hit(LoaderKinds.NeoForge, version, $"mmc:{uid}");
            else if (id.Contains("cleanroom", StringComparison.Ordinal)) Hit(LoaderKinds.Cleanroom, version, $"mmc:{uid}");
            else if (id.Contains("legacyfabric", StringComparison.Ordinal)) Hit(LoaderKinds.LegacyFabric, version, $"mmc:{uid}");
            else if (id.Contains("ornithe", StringComparison.Ordinal)) Hit(LoaderKinds.Ornithe, version, $"mmc:{uid}");
            else if (id.Contains("babric", StringComparison.Ordinal)) Hit(LoaderKinds.Babric, version, $"mmc:{uid}");
            else if (id.Contains("quilt", StringComparison.Ordinal)) Hit(LoaderKinds.Quilt, version, $"mmc:{uid}");
            else if (id.Contains("fabric", StringComparison.Ordinal)) Hit(LoaderKinds.Fabric, version, $"mmc:{uid}");
            else if (id.Contains("liteloader", StringComparison.Ordinal)) Hit(LoaderKinds.LiteLoader, version, $"mmc:{uid}");
            else if (id.Contains("optifine", StringComparison.Ordinal)) Hit(LoaderKinds.OptiFine, version, $"mmc:{uid}");
            else if (id.Contains("rift", StringComparison.Ordinal)) Hit(LoaderKinds.Rift, version, $"mmc:{uid}");
        }

        // 2) 库坐标
        foreach (var raw in evidence.Libraries)
        {
            var (group, artifact, version) = ParseCoordinate(raw);
            var g = group.ToLowerInvariant();
            var a = artifact.ToLowerInvariant();
            var lower = raw.ToLowerInvariant();

            if (g.StartsWith("net.neoforged.", StringComparison.Ordinal) ||
                g == "net.neoforged" && a is "forge" or "neoforge" or "fmlloader" or "bus" or "core")
            {
                // bus/core 的版本是模块版本（8.0.5），不是 NeoForge 版本；
                // 只有 neoforge/fmlloader/forge 的坐标版本才能当 loader 版本。
                var neoLoaderVersion = a is "forge" or "neoforge" or "fmlloader"
                    ? NeoForgeVersion(version, mc)
                    : null;
                Hit(LoaderKinds.NeoForge, neoLoaderVersion, $"library:{raw}");
            }
            else if (g == "net.minecraftforge" && a is "forge" or "fml" or "fmlloader")
            {
                Hit(LoaderKinds.Forge, ForgeVersion(version, mc), $"library:{raw}");
            }
            else if (g.StartsWith("com.cleanroommc", StringComparison.Ordinal) || lower.Contains("cleanroom", StringComparison.Ordinal))
            {
                Hit(LoaderKinds.Cleanroom, version, $"library:{raw}");
            }
            else if (g == "com.mumfrey" && a.Contains("liteloader", StringComparison.Ordinal))
            {
                Hit(LoaderKinds.LiteLoader, version, $"library:{raw}");
            }
            else if (g == "optifine" || a is "optifine" or "launchwrapper-of")
            {
                Hit(LoaderKinds.OptiFine, version, $"library:{raw}");
            }
            else if (g == "net.legacyfabric" || lower.Contains("legacyfabric", StringComparison.Ordinal))
            {
                Hit(LoaderKinds.LegacyFabric, version, $"library:{raw}");
            }
            else if (g == "net.ornithemc" || lower.Contains("ornithe", StringComparison.Ordinal) ||
                     lower.Contains("calamus", StringComparison.Ordinal))
            {
                Hit(LoaderKinds.Ornithe, version, $"library:{raw}");
            }
            else if (lower.Contains("babric", StringComparison.Ordinal))
            {
                Hit(LoaderKinds.Babric, version, $"library:{raw}");
            }
            else if (g == "org.dimdev" && a.Contains("rift", StringComparison.Ordinal) ||
                     lower.Contains("riftloader", StringComparison.Ordinal))
            {
                Hit(LoaderKinds.Rift, version, $"library:{raw}");
            }
            else if (g == "org.quiltmc" && a.Contains("quilt-loader", StringComparison.Ordinal) ||
                     lower.Contains("quilt-loader", StringComparison.Ordinal))
            {
                Hit(LoaderKinds.Quilt, version, $"library:{raw}");
            }
            else if (g == "net.fabricmc" && a.Contains("fabric-loader", StringComparison.Ordinal))
            {
                Hit(LoaderKinds.Fabric, version, $"library:{raw}");
            }
        }

        bool LooksNeoForge() =>
            seenKinds.Contains(LoaderKinds.NeoForge) ||
            (ArgValue(evidence.Arguments, "--fml.forgeGroup")?.Contains("neoforged", StringComparison.OrdinalIgnoreCase) ?? false) ||
            evidence.Arguments.Any(a => a.Contains("neoforge", StringComparison.OrdinalIgnoreCase));

        // 3) mainClass
        foreach (var main in evidence.MainClasses)
        {
            var lower = main.ToLowerInvariant();
            if (lower.Contains("bootstraplauncher", StringComparison.Ordinal))
            {
                if (LooksNeoForge()) Hit(LoaderKinds.NeoForge, FindVersion(hits, LoaderKinds.NeoForge), $"mainClass:{main}");
                else if (seenKinds.Contains(LoaderKinds.Cleanroom)) Hit(LoaderKinds.Cleanroom, FindVersion(hits, LoaderKinds.Cleanroom), $"mainClass:{main}");
                else Hit(LoaderKinds.Forge, FindVersion(hits, LoaderKinds.Forge), $"mainClass:{main}");
            }
            else if (lower.Contains("modlauncher", StringComparison.Ordinal))
            {
                if (LooksNeoForge()) Hit(LoaderKinds.NeoForge, FindVersion(hits, LoaderKinds.NeoForge), $"mainClass:{main}");
                else if (seenKinds.Contains(LoaderKinds.Cleanroom)) Hit(LoaderKinds.Cleanroom, FindVersion(hits, LoaderKinds.Cleanroom), $"mainClass:{main}");
                else Hit(LoaderKinds.Forge, FindVersion(hits, LoaderKinds.Forge), $"mainClass:{main}");
            }
            else if (lower.Contains("rift", StringComparison.Ordinal))
            {
                Hit(LoaderKinds.Rift, null, $"mainClass:{main}");
            }
            else if (lower.Contains("ornithe", StringComparison.Ordinal))
            {
                Hit(LoaderKinds.Ornithe, null, $"mainClass:{main}");
            }
            else if (lower.Contains("babric", StringComparison.Ordinal))
            {
                Hit(LoaderKinds.Babric, null, $"mainClass:{main}");
            }
            else if (lower.Contains("neoforge", StringComparison.Ordinal))
            {
                Hit(LoaderKinds.NeoForge, null, $"mainClass:{main}");
            }
            else if (lower.Contains("quilt", StringComparison.Ordinal))
            {
                Hit(LoaderKinds.Quilt, null, $"mainClass:{main}");
            }
            else if (lower.Contains("knotclient", StringComparison.Ordinal) ||
                     lower.Contains("fabricmc", StringComparison.Ordinal))
            {
                // KnotClient 被 Fabric / Quilt / Legacy Fabric / Ornithe / Babric 共用；
                // 已有更具体命中时不再补一个 Fabric。
                if (!seenKinds.Contains(LoaderKinds.Quilt) &&
                    !seenKinds.Contains(LoaderKinds.LegacyFabric) &&
                    !seenKinds.Contains(LoaderKinds.Ornithe) &&
                    !seenKinds.Contains(LoaderKinds.Babric))
                    Hit(LoaderKinds.Fabric, null, $"mainClass:{main}");
            }
        }

        // 4) 参数：tweakClass / launchTarget / fml 参数
        var joinedArgs = string.Join(' ', evidence.Arguments);
        foreach (var arg in TweakClasses(evidence.Arguments))
        {
            var lower = arg.ToLowerInvariant();
            if (lower.Contains("fmltweaker", StringComparison.Ordinal)) Hit(LoaderKinds.Forge, null, $"tweakClass:{arg}");
            else if (lower.Contains("liteloadertweaker", StringComparison.Ordinal)) Hit(LoaderKinds.LiteLoader, null, $"tweakClass:{arg}");
            else if (lower.Contains("optifinetweaker", StringComparison.Ordinal) ||
                     lower.Contains("optifinetransformationservice", StringComparison.Ordinal))
                Hit(LoaderKinds.OptiFine, null, $"tweakClass:{arg}");
            else if (lower.Contains("cleanroom", StringComparison.Ordinal)) Hit(LoaderKinds.Cleanroom, null, $"tweakClass:{arg}");
        }

        if (joinedArgs.Contains("fmltweaker", StringComparison.OrdinalIgnoreCase))
            Hit(LoaderKinds.Forge, null, "arg:FMLTweaker");
        if (joinedArgs.Contains("liteloadertweaker", StringComparison.OrdinalIgnoreCase))
            Hit(LoaderKinds.LiteLoader, null, "arg:LiteLoaderTweaker");
        if (joinedArgs.Contains("optifinetweaker", StringComparison.OrdinalIgnoreCase) ||
            joinedArgs.Contains("optifinetransformationservice", StringComparison.OrdinalIgnoreCase))
            Hit(LoaderKinds.OptiFine, null, "arg:OptiFine");
        if (joinedArgs.Contains("cleanroomtweaker", StringComparison.OrdinalIgnoreCase))
            Hit(LoaderKinds.Cleanroom, null, "arg:CleanroomTweaker");

        var launchTarget = ArgValue(evidence.Arguments, "--launchTarget");
        if (launchTarget is not null)
        {
            var target = launchTarget.ToLowerInvariant();
            if (target.Contains("neoforge", StringComparison.Ordinal)) Hit(LoaderKinds.NeoForge, null, $"arg:{launchTarget}");
            else if (target is "fmlclient" or "forgeclient")
            {
                if (LooksNeoForge()) Hit(LoaderKinds.NeoForge, null, $"arg:{launchTarget}");
                else if (seenKinds.Contains(LoaderKinds.Cleanroom)) Hit(LoaderKinds.Cleanroom, null, $"arg:{launchTarget}");
                else Hit(LoaderKinds.Forge, null, $"arg:{launchTarget}");
            }
        }

        var forgeGroup = ArgValue(evidence.Arguments, "--fml.forgeGroup");
        if (forgeGroup is not null)
        {
            if (forgeGroup.Contains("neoforged", StringComparison.OrdinalIgnoreCase))
                Hit(LoaderKinds.NeoForge, ArgValue(evidence.Arguments, "--fml.forgeVersion") ?? FindVersion(hits, LoaderKinds.NeoForge), "arg:forgeGroup");
            else if (forgeGroup.Contains("minecraftforge", StringComparison.OrdinalIgnoreCase))
                Hit(LoaderKinds.Forge, ArgValue(evidence.Arguments, "--fml.forgeVersion") ?? FindVersion(hits, LoaderKinds.Forge), "arg:forgeGroup");
        }

        if (joinedArgs.Contains("--fml.forgeVersion", StringComparison.OrdinalIgnoreCase))
        {
            var forgeVersion = ArgValue(evidence.Arguments, "--fml.forgeVersion");
            if (forgeVersion is { Length: > 0 })
            {
                if (LooksNeoForge()) Hit(LoaderKinds.NeoForge, forgeVersion, "arg:forgeVersion");
                else Hit(LoaderKinds.Forge, forgeVersion, "arg:forgeVersion");
            }
        }
        // 2026 起的新版 NeoForge 用 --fml.neoForgeVersion（没有 forgeVersion/forgeclient）
        if (ArgValue(evidence.Arguments, "--fml.neoForgeVersion") is { Length: > 0 } neoVersion)
            Hit(LoaderKinds.NeoForge, neoVersion, "arg:neoForgeVersion");

        // 5) 版本 id 兜底：只在没有强证据时使用（id 可被用户任意重命名）
        if (hits.Count == 0)
        {
            var byId = LoaderIdParser.Resolve(versionId);
            if (byId.Kind != LoaderKinds.Vanilla)
                Hit(byId.Kind, byId.LoaderVersion, "id");
        }

        mc ??= NormalizeMc(evidence.ClientVersion)
              ?? ComponentsMc(evidence)
              ?? NormalizeMc(evidence.RootId)
              ?? NormalizeMc(evidence.Jar)
              ?? LoaderIdParser.ResolveMc(versionId);

        if (hits.Count == 0)
            return new LoaderInfo(LoaderKinds.Vanilla, mc, null, Evidence: "no-loader");

        var ordered = hits
            .OrderBy(h => Array.IndexOf(KindPriority, h.Kind) is var i && i >= 0 ? i : int.MaxValue)
            .ToList();
        var primary = ordered[0];
        var loaderVersion = primary.Version ?? FindVersion(hits, primary.Kind);
        // Legacy Fabric 的 loader 版本在 net.fabricmc:fabric-loader 上，
        // net.legacyfabric:intermediary 的版本是 MC 版本，不能当 loader 版本。
        if (primary.Kind == LoaderKinds.LegacyFabric && FindVersion(hits, LoaderKinds.Fabric) is { } fabricLoader)
            loaderVersion = fabricLoader;
        return new LoaderInfo(
            primary.Kind,
            mc,
            loaderVersion,
            ordered.Select(h => h.Kind).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            string.Join("; ", ordered.Select(h => h.Source).Distinct(StringComparer.Ordinal)));
    }

    // ── 证据读取 ──

    private static void ReadChain(string dotMc, string versionId, VersionEvidence evidence)
    {
        var current = versionId;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var root = Path.GetFullPath(dotMc);

        for (var depth = 0; depth < MaxDepth && current.Length > 0; depth++)
        {
            if (!seen.Add(current)) break;
            var dir = Path.Combine(root, "versions", current);
            var jsonPath = Path.Combine(dir, current + ".json");
            if (!File.Exists(jsonPath)) break;

            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(jsonPath, Encoding.UTF8));
                var element = doc.RootElement;
                if (element.ValueKind != JsonValueKind.Object) break;

                if (element.TryGetProperty("mainClass", out var main) && main.ValueKind == JsonValueKind.String)
                    AddDistinct(evidence.MainClasses, main.GetString());

                if (element.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String)
                {
                    evidence.RootId = id.GetString();
                    AddDistinct(evidence.VersionIds, id.GetString());
                }

                if (element.TryGetProperty("clientVersion", out var cv) && cv.ValueKind == JsonValueKind.String)
                    evidence.ClientVersion ??= cv.GetString();

                if (element.TryGetProperty("jar", out var jar) && jar.ValueKind == JsonValueKind.String)
                    evidence.Jar ??= jar.GetString();

                if (element.TryGetProperty("minecraftArguments", out var legacy) && legacy.ValueKind == JsonValueKind.String)
                    evidence.Arguments.AddRange(Tokenize(legacy.GetString() ?? ""));

                if (element.TryGetProperty("arguments", out var arguments) && arguments.ValueKind == JsonValueKind.Object)
                {
                    AddArguments(arguments, "game", evidence.Arguments);
                    AddArguments(arguments, "jvm", evidence.Arguments);
                }

                if (element.TryGetProperty("libraries", out var libraries) && libraries.ValueKind == JsonValueKind.Array)
                {
                    foreach (var lib in libraries.EnumerateArray())
                    {
                        if (lib.ValueKind != JsonValueKind.Object) continue;
                        if (lib.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String)
                            AddDistinct(evidence.Libraries, name.GetString());
                    }
                }

                ReadMmcPackAt(dir, evidence);

                if (element.TryGetProperty("inheritsFrom", out var parent) && parent.ValueKind == JsonValueKind.String)
                    current = parent.GetString() ?? "";
                else
                    current = "";
            }
            catch
            {
                // JSON 损坏：用已收集的证据继续判断
                break;
            }
        }
    }

    private static void AddArguments(JsonElement arguments, string group, List<string> destination)
    {
        if (!arguments.TryGetProperty(group, out var items) || items.ValueKind != JsonValueKind.Array) return;
        foreach (var item in items.EnumerateArray())
        {
            switch (item.ValueKind)
            {
                case JsonValueKind.String:
                    AddDistinct(destination, item.GetString());
                    break;
                case JsonValueKind.Object:
                    if (!item.TryGetProperty("value", out var value)) break;
                    if (value.ValueKind == JsonValueKind.String)
                        AddDistinct(destination, value.GetString());
                    else if (value.ValueKind == JsonValueKind.Array)
                        foreach (var v in value.EnumerateArray())
                            if (v.ValueKind == JsonValueKind.String) AddDistinct(destination, v.GetString());
                    break;
            }
        }
    }

    private static void ReadMmcPackAt(string versionDir, VersionEvidence evidence)
    {
        var path = Path.Combine(versionDir, "mmc-pack.json");
        if (!File.Exists(path)) return;

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path, Encoding.UTF8));
            if (!doc.RootElement.TryGetProperty("components", out var components) ||
                components.ValueKind != JsonValueKind.Array) return;
            foreach (var item in components.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                var uid = item.TryGetProperty("uid", out var u) && u.ValueKind == JsonValueKind.String
                    ? u.GetString() : null;
                var version = item.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.String
                    ? v.GetString() : null;
                if (string.IsNullOrWhiteSpace(uid)) continue;
                if (!evidence.Components.Any(c =>
                        string.Equals(c.Uid, uid, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(c.Version, version, StringComparison.Ordinal)))
                    evidence.Components.Add((uid!, version));
            }
        }
        catch
        {
            // 元数据损坏：忽略，用 JSON/ID 兜底
        }
    }

    private static void ReadMmcPackNearRoot(string dotMc, VersionEvidence evidence)
    {
        // 实例根目录的 mmc-pack.json（Prism/MultiMC）通常比 .minecraft 高一层；
        // 两个位置都看，避免导入实例时漏掉权威组件。
        var full = Path.GetFullPath(dotMc);
        ReadMmcPackAt(full, evidence);
        var parent = Path.GetDirectoryName(full);
        if (parent is { Length: > 0 }) ReadMmcPackAt(parent, evidence);
    }

    // ── 版本/参数提取 ──

    private static string? ExtractMc(VersionEvidence evidence, string versionId)
    {
        var fromArg = GameVersionFilter.OrNull(ArgValue(evidence.Arguments, "--fml.mcVersion"));
        if (fromArg is not null) return fromArg;

        var mc = NormalizeMc(evidence.ClientVersion);
        if (mc is not null) return mc;

        mc = ComponentsMc(evidence);
        if (mc is not null) return mc;

        mc = NormalizeMc(evidence.RootId);
        if (mc is not null) return mc;

        mc = NormalizeMc(evidence.Jar);
        if (mc is not null) return mc;

        // 链上每个 JSON 的 id（从叶子到根）里找第一个像版本号的
        foreach (var id in evidence.VersionIds)
        {
            mc = NormalizeMc(id);
            if (mc is not null) return mc;
        }

        return LoaderIdParser.ResolveMc(versionId);
    }

    /// <summary>1.20.1-2 这种“同名副本”目录后缀不是 MC 版本；-pre/-rc 后缀保留。</summary>
    private static string? NormalizeMc(string? value)
    {
        var v = GameVersionFilter.OrNull(value);
        if (v is null) return null;
        var dash = v.LastIndexOf('-');
        if (dash > 0 &&
            v[(dash + 1)..].All(char.IsAsciiDigit) &&
            v[..dash].Contains('.') &&
            !v[..dash].Contains('-'))
            return v[..dash];
        return v;
    }

    private static string? ComponentsMc(VersionEvidence evidence)
    {
        foreach (var (uid, version) in evidence.Components)
            if (string.Equals(uid, "net.minecraft", StringComparison.OrdinalIgnoreCase))
                return GameVersionFilter.OrNull(version);
        return null;
    }

    /// <summary>取 `--key value` 形式的参数值；没有则 null。</summary>
    private static string? ArgValue(IReadOnlyList<string> args, string key)
    {
        for (var i = 0; i < args.Count - 1; i++)
            if (string.Equals(args[i], key, StringComparison.OrdinalIgnoreCase) && args[i + 1].Length > 0)
                return args[i + 1];
        return null;
    }

    private static IEnumerable<string> TweakClasses(IReadOnlyList<string> args)
    {
        for (var i = 0; i < args.Count - 1; i++)
            if (string.Equals(args[i], "--tweakClass", StringComparison.OrdinalIgnoreCase))
                yield return args[i + 1];
    }

    private static IEnumerable<string> Tokenize(string text)
    {
        var current = new StringBuilder();
        var quote = '\0';
        var escape = false;
        foreach (var ch in text)
        {
            if (escape)
            {
                current.Append(ch);
                escape = false;
                continue;
            }
            if (ch == '\\')
            {
                escape = true;
                continue;
            }
            if (quote != '\0')
            {
                if (ch == quote) quote = '\0';
                else current.Append(ch);
                continue;
            }
            if (ch is '"' or '\'')
            {
                quote = ch;
                continue;
            }
            if (char.IsWhiteSpace(ch))
            {
                if (current.Length > 0)
                {
                    yield return current.ToString();
                    current.Clear();
                }
            }
            else current.Append(ch);
        }
        if (current.Length > 0) yield return current.ToString();
    }

    private static void AddDistinct(List<string> list, string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        if (!list.Contains(value, StringComparer.Ordinal)) list.Add(value);
    }

    private static string? FindVersion(List<LoaderHit> hits, string kind) =>
        hits.FirstOrDefault(h => string.Equals(h.Kind, kind, StringComparison.OrdinalIgnoreCase))?.Version;

    private static string? ForgeVersion(string? coordinateVersion, string? mc)
    {
        if (string.IsNullOrEmpty(coordinateVersion)) return null;
        if (mc is { Length: > 0 } && coordinateVersion.StartsWith(mc + "-", StringComparison.OrdinalIgnoreCase))
            return coordinateVersion[(mc.Length + 1)..];

        // 1.20.1-47.4.0 / 1.7.10-10.13.4.1614-1.7.10：去掉第一段 MC 版本
        var dash = coordinateVersion.IndexOf('-');
        if (dash > 0 && GameVersionFilter.OrNull(coordinateVersion[..dash]) is not null)
            return coordinateVersion[(dash + 1)..];

        return coordinateVersion;
    }

    private static string? NeoForgeVersion(string? coordinateVersion, string? mc) =>
        ForgeVersion(coordinateVersion, mc) ?? coordinateVersion;

    private static (string Group, string Artifact, string? Version) ParseCoordinate(string name)
    {
        var raw = name.Trim();
        var at = raw.IndexOf('@');
        if (at >= 0) raw = raw[..at];
        var parts = raw.Split(':');
        return parts.Length >= 3
            ? (parts[0], parts[1], parts[2])
            : (raw, "", null);
    }

    private sealed record LoaderHit(string Kind, string? Version, string Source);

    private sealed class VersionEvidence
    {
        public List<string> MainClasses { get; } = [];
        public List<string> Libraries { get; } = [];
        public List<string> Arguments { get; } = [];
        public List<string> VersionIds { get; } = [];
        public List<(string Uid, string? Version)> Components { get; } = [];
        public string? ClientVersion { get; set; }
        public string? RootId { get; set; }
        public string? Jar { get; set; }
    }
}
