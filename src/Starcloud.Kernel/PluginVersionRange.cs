// 内核 · 版本区间：插件依赖只写一种字符串，解析规则集中在这。
//
// 支持：exact(1.2.3)、*(任意)、^(同主版本且不小于)、~(同主次且不小于)、
// >= > <= <。解析失败一律视为不匹配（宁可拒绝启动，也不静默放行）。

using System;
using System.Collections.Generic;

namespace Starcloud.Stellaria.Kernel;

public static class PluginVersionRange
{
    public static bool IsValid(string? range)
    {
        if (string.IsNullOrWhiteSpace(range)) return true;
        var text = range.Trim();
        if (text == "*") return true;
        if (text.StartsWith("^", StringComparison.Ordinal) || text.StartsWith("~", StringComparison.Ordinal))
            return TryParse(text[1..], out _);
        foreach (var op in new[] { ">=", "<=", ">", "<" })
            if (text.StartsWith(op, StringComparison.Ordinal))
                return TryParse(text[op.Length..], out _);
        return TryParse(text, out _);
    }

    /// <summary>插件版本 <paramref name="version"/> 是否满足依赖写的区间。</summary>
    public static bool Satisfies(string? version, string? range)
    {
        if (string.IsNullOrWhiteSpace(range) || range.Trim() == "*") return true;
        if (!TryParse(version, out var have)) return false;

        var text = range.Trim();
        if (text.StartsWith("^", StringComparison.Ordinal))
        {
            if (!TryParse(text[1..], out var min)) return false;
            return have >= min && (min.Major == 0 || have.Major == min.Major);
        }
        if (text.StartsWith("~", StringComparison.Ordinal))
        {
            if (!TryParse(text[1..], out var min)) return false;
            return have >= min && have.Major == min.Major && have.Minor == min.Minor;
        }
        if (text.StartsWith(">=", StringComparison.Ordinal))
            return TryParse(text[2..], out var min) && have >= min;
        if (text.StartsWith("<=", StringComparison.Ordinal))
            return TryParse(text[2..], out var max) && have <= max;
        if (text.StartsWith(">", StringComparison.Ordinal))
            return TryParse(text[1..], out var min) && have > min;
        if (text.StartsWith("<", StringComparison.Ordinal))
            return TryParse(text[1..], out var max) && have < max;

        return TryParse(text, out var exact) && have == exact;
    }

    public static bool TryParse(string? text, out Version version)
    {
        version = new Version(0, 0);
        if (string.IsNullOrWhiteSpace(text)) return false;
        // 去掉预发布/构建元数据：1.2.3-beta+build → 1.2.3
        var clean = text.Trim();
        var cut = clean.IndexOfAny(['-', '+']);
        if (cut > 0) clean = clean[..cut];
        return Version.TryParse(clean, out version!);
    }
}
