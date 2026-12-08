// 内核 · 平台声明匹配。
//
// 插件必须能说明"我支持哪些系统/架构"：桌面插件不该被安卓宿主加载，
// x64 原生依赖的插件也不该在 arm64 上跑。匹配规则刻意做得很小：
//   - 宿主传入一个标识（windows-x64 / linux-arm64 / android-arm64 / harmonyos-arm64…）；
//   - 插件写具体标识（精确匹配）或族名（windows / android…，任意架构）；
//   - 空声明或 "*" = 不限（纯 UI/声明式插件通常属于这类）。

using System.Collections.Generic;

namespace Starcloud.Stellaria.Kernel;

public static class PluginPlatforms
{
    public const string Any = "*";

    /// <summary>宿主标识的族名（第一个 '-' 之前）。</summary>
    public static string FamilyOf(string host)
    {
        if (string.IsNullOrWhiteSpace(host)) return "";
        var dash = host.IndexOf('-');
        return (dash > 0 ? host[..dash] : host).Trim().ToLowerInvariant();
    }

    /// <summary>插件的平台声明是否适用于当前宿主。</summary>
    public static bool Matches(IReadOnlyList<string>? declared, string? host)
    {
        if (declared is null || declared.Count == 0) return true;
        if (string.IsNullOrWhiteSpace(host) || host.Trim() == Any) return true;

        var normalizedHost = host.Trim().ToLowerInvariant();
        var family = FamilyOf(normalizedHost);

        foreach (var entry in declared)
        {
            if (string.IsNullOrWhiteSpace(entry)) continue;
            var value = entry.Trim().ToLowerInvariant();
            if (value == Any || value == normalizedHost || value == family) return true;
        }
        return false;
    }

    /// <summary>给诊断/插件页用的可读描述。</summary>
    public static string Describe(IReadOnlyList<string>? declared)
    {
        if (declared is null || declared.Count == 0) return "全部平台";
        return string.Join(", ", declared);
    }
}
