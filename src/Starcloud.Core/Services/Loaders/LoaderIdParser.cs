using Starcloud.Stellaria.Kernel.Contracts;

namespace Starcloud.Core.Services.Loaders;

/// <summary>
/// 只按版本 id 前缀识别加载器。没有内核/文件系统的场景（Bridge、外部工具）用它；
/// 实例的权威识别走 ILoaderDetector（system plugin）。
/// <para>注意：id 可被用户重命名，不能作为唯一证据。</para>
/// </summary>
public static class LoaderIdParser
{
    public static (string Kind, string? LoaderVersion) Resolve(string versionId)
    {
        var id = (versionId ?? "").Trim();
        if (id.Length == 0) return (LoaderKinds.Vanilla, null);
        var lower = id.ToLowerInvariant();

        // 顺序很重要：分支加载器先于父加载器，NeoForge/Cleanroom 先于 Forge。
        if (lower.Contains("legacy-fabric-loader-", StringComparison.Ordinal) ||
            (lower.Contains("legacyfabric", StringComparison.Ordinal) && lower.Contains("loader", StringComparison.Ordinal)))
            return (LoaderKinds.LegacyFabric, AfterFabricMarker(id, "legacy-fabric-loader-"));

        if (lower.StartsWith("fabric-loader-", StringComparison.Ordinal))
            return (LoaderKinds.Fabric, SegmentAfter(id, "fabric-loader-"));

        if (lower.StartsWith("quilt-loader-", StringComparison.Ordinal))
            return (LoaderKinds.Quilt, SegmentAfter(id, "quilt-loader-"));

        if (lower.Contains("neoforge", StringComparison.Ordinal))
            return (LoaderKinds.NeoForge, NeoForgeVersionFromId(id));

        if (lower.StartsWith("cleanroom", StringComparison.Ordinal) ||
            lower.Contains("-cleanroom", StringComparison.Ordinal))
            return (LoaderKinds.Cleanroom, AfterMarker(id, "cleanroom"));

        if (lower.StartsWith("liteloader", StringComparison.Ordinal) ||
            lower.Contains("-liteloader", StringComparison.Ordinal))
            return (LoaderKinds.LiteLoader, AfterMarker(id, "liteloader"));

        if (lower.StartsWith("optifine", StringComparison.Ordinal) ||
            lower.Contains("-optifine", StringComparison.Ordinal) ||
            lower.Contains("_optifine", StringComparison.Ordinal))
            return (LoaderKinds.OptiFine, AfterMarker(id, "optifine"));

        if (lower.StartsWith("forge-", StringComparison.Ordinal) ||
            lower.Contains("-forge-", StringComparison.Ordinal) ||
            lower.Contains("-forge", StringComparison.Ordinal))
            return (LoaderKinds.Forge, ForgeVersionFromId(id));

        if (lower.StartsWith("ornithe", StringComparison.Ordinal) ||
            lower.Contains("-ornithe", StringComparison.Ordinal))
            return (LoaderKinds.Ornithe, AfterMarker(id, "ornithe"));

        if (lower.StartsWith("babric", StringComparison.Ordinal) ||
            lower.Contains("-babric", StringComparison.Ordinal))
            return (LoaderKinds.Babric, AfterMarker(id, "babric"));

        if (lower.StartsWith("rift", StringComparison.Ordinal) ||
            lower.Contains("-rift", StringComparison.Ordinal))
            return (LoaderKinds.Rift, AfterMarker(id, "rift"));

        return (LoaderKinds.Vanilla, null);
    }

    /// <summary>
    /// 从 id 里取 MC 版本。取不到返回 null（交给版本 JSON / mmc-pack 的权威信息）。
    /// </summary>
    public static string? ResolveMc(string versionId)
    {
        var id = (versionId ?? "").Trim();
        if (id.Length == 0) return null;

        if (LooksLikeMc(id)) return id;
        var lower = id.ToLowerInvariant();

        // Cleanroom 只有 1.12.2；它的版本号（0.4.1-alpha）不能当 MC 版本。
        if (lower.Contains("cleanroom", StringComparison.Ordinal)) return "1.12.2";

        // Fabric/Quilt/Legacy Fabric：MC 版本在 id 末尾；从后往前找，避免把 loader 版本当 MC。
        if (lower.StartsWith("fabric-loader-", StringComparison.Ordinal) ||
            lower.StartsWith("quilt-loader-", StringComparison.Ordinal) ||
            lower.Contains("legacy-fabric-loader-", StringComparison.Ordinal))
        {
            var parts = id.Split('-', StringSplitOptions.RemoveEmptyEntries);
            for (var i = parts.Length - 1; i >= 0; i--)
                if (LooksLikeMc(parts[i])) return parts[i];
        }

        if (lower.Contains("neoforge", StringComparison.Ordinal))
        {
            // 1.20.1-neoforge-47.1.106 → 1.20.1
            var marker = lower.IndexOf("neoforge", StringComparison.Ordinal);
            var before = id[..marker].Trim('-', '_', ' ');
            if (LooksLikeMc(before)) return before;

            var rest = id[(marker + "neoforge".Length)..].Trim('-', '_', ' ');
            // neoforge-1.20.1-47.1.106 → 1.20.1
            var dash = rest.IndexOf('-');
            if (dash > 0 && LooksLikeMc(rest[..dash])) return rest[..dash];
            // neoforge-1.20.1 → 1.20.1（不能把 26.2.0.88 这种四段号当 MC）
            if (LooksLikeMc(rest) && rest.Count(c => c == '.') <= 2) return rest;

            // neoforge-20.4.237 → 1.20.4；21.1.106 → 1.21.1；26.2.0.57 → 26.2
            var segs = rest.Split('.');
            if (segs.Length >= 2 && int.TryParse(segs[0], out var major) && major >= 20 &&
                int.TryParse(segs[1], out var minor))
            {
                if (major >= 26) return $"{segs[0]}.{segs[1]}";
                return minor == 0 ? $"1.{major}" : $"1.{major}.{minor}";
            }
        }

        // Forge / LiteLoader / OptiFine / Ornithe / Babric / Rift：取第一个像 MC 的 token。
        foreach (var token in id.Split(['-', '_', ' '], StringSplitOptions.RemoveEmptyEntries))
            if (LooksLikeMc(token)) return token;

        return null;
    }

    /// <summary>fabric-loader-{loader}-{mc} → loader 段</summary>
    private static string? SegmentAfter(string id, string prefix)
    {
        var rest = AfterMarker(id, prefix);
        if (string.IsNullOrEmpty(rest)) return null;
        var dash = rest.IndexOf('-');
        return dash > 0 ? rest[..dash] : rest;
    }

    /// <summary>legacy-fabric-loader-{loader}-{mc} → loader 段</summary>
    private static string? AfterFabricMarker(string id, string prefix)
    {
        var idx = id.IndexOf(prefix, StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return null;
        var rest = id[(idx + prefix.Length)..];
        var dash = rest.IndexOf('-');
        return dash > 0 ? rest[..dash] : (rest.Length > 0 ? rest : null);
    }

    private static string? AfterMarker(string id, string marker)
    {
        var idx = id.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return null;
        var rest = id[(idx + marker.Length)..].Trim('-', '_', ' ');
        return rest.Length == 0 ? null : rest;
    }

    private static string? ForgeVersionFromId(string id)
    {
        var idx = id.IndexOf("forge", StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return null;
        var rest = id[(idx + "forge".Length)..].Trim('-', '_', ' ');
        if (rest.Length == 0) return null;

        // forge-1.20.1-47.4.0：去掉第一段 MC；1.20.1-forge-47.4.0 本来就是 loader 版本。
        var dash = rest.IndexOf('-');
        if (dash > 0 && LooksLikeMc(rest[..dash])) rest = rest[(dash + 1)..];
        return rest.Length == 0 ? null : rest;
    }

    private static string? NeoForgeVersionFromId(string id)
    {
        var idx = id.IndexOf("neoforge", StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return null;
        var rest = id[(idx + "neoforge".Length)..].Trim('-', '_', ' ');
        if (rest.Length == 0) return null;

        var dash = rest.IndexOf('-');
        if (dash > 0 && LooksLikeMc(rest[..dash])) rest = rest[(dash + 1)..];
        return rest.Length == 0 ? null : rest;
    }

    private static bool LooksLikeMc(string? value)
    {
        var v = GameVersionFilter.OrNull(value);
        if (v is null) return false;
        // 带连字符的只接受预发布/候选版；1.7.10-Forge...、fabric-loader-... 不是 MC 版本。
        if (v.Contains('-'))
        {
            var suffix = v[(v.IndexOf('-') + 1)..];
            if (!suffix.StartsWith("pre", StringComparison.OrdinalIgnoreCase) &&
                !suffix.StartsWith("rc", StringComparison.OrdinalIgnoreCase)) return false;
        }
        // Minecraft 正式版从 1.x 开始；快照是 24w14a；2026 起出现 26.x 命名。
        return v.StartsWith("1.", StringComparison.Ordinal) ||
               v.StartsWith("26.", StringComparison.Ordinal) ||
               (v.Length >= 5 && char.IsDigit(v[0]) && char.IsDigit(v[1]) && v[2] == 'w');
    }
}
