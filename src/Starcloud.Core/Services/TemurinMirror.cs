// Temurin（JDK 17/21/25 等）下载地址解析：Adoptium API 优先，国内镜像兜底。
//
// 为什么要有镜像兜底（2026-11-09 用户反馈）：
//   Temurin 的安装包本体托管在 GitHub Releases（adoptium/temurinXX-binaries），
//   Adoptium API 只给「重定向后的链接」，最终下载仍走 github.com。
//   国内网络 / 加速器半开时直连 GitHub 常被拒（"由于目标计算机积极拒绝，无法连接（github.com:443）"），
//   于是「自动下载 Java」整条链路失败 → 游戏启动直接失败。
//
// 清华镜像（mirrors.tuna.tsinghua.edu.cn/Adoptium/<major>/jdk/<arch>/<os>/）是纯文件列表页，
// 不经过 GitHub，实测国内可达且稳定；这里解析它的列表页取最新的 zip/tar.gz。

using System.Text.RegularExpressions;

namespace Starcloud.Core.Services;

/// <summary>Temurin 国内镜像地址解析</summary>
public static class TemurinMirror
{
    /// <summary>清华镜像根（Adoptium 目录）</summary>
    private const string TunaRoot = "https://mirrors.tuna.tsinghua.edu.cn/Adoptium";

    /// <summary>
    /// 解析镜像上的最新 Temurin 包地址；解析不到返回 null（调用方回落官方 API）。
    /// </summary>
    /// <param name="major">JDK 主版本（8/11/17/21/25…）</param>
    /// <param name="os">windows / linux / mac（Adoptium 口径）</param>
    /// <param name="arch">x64 / aarch64</param>
    /// <param name="ct">取消令牌</param>
    /// <param name="imageType">jdk / jre（默认 jdk，保持历史行为）</param>
    public static async Task<string?> TryGetUrlAsync(int major, string os, string arch,
        CancellationToken ct = default, string imageType = "jdk")
    {
        if (os is not ("windows" or "linux" or "mac")) return null;
        if (arch is not ("x64" or "aarch64")) return null;
        if (imageType is not ("jdk" or "jre")) return null;

        var url = $"{TunaRoot}/{major}/{imageType}/{arch}/{os}/";
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("StarcloudLauncher/1.0");
            using var resp = await http.GetAsync(url, ct);
            if (!resp.IsSuccessStatusCode) return null;
            var html = await resp.Content.ReadAsStringAsync(ct);
            return PickLatest(html, major, os, arch, imageType);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            LauncherLog.Write("java", $"Temurin 镜像查询失败（{url}）：{ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// 从目录页 HTML 里挑最新的包文件名。
    /// <para>文件名形如 OpenJDK17U-jdk_x64_windows_hotspot_17.0.21_9.zip；
    /// JRE 则是 OpenJDK17U-jre_x64_windows_hotspot_17.0.21_9.zip。
    /// mac 的扩展名是 .tar.gz，Linux 也是 .tar.gz。用「版本号字典序最大」取最新
    /// （17.0.21_9 &gt; 17.0.21_8 &gt; 17.0.20_9，因为同一段内补丁号优先比构建号）。</para>
    /// </summary>
    internal static string? PickLatest(string html, int major, string os, string arch, string imageType = "jdk")
    {
        if (imageType is not ("jdk" or "jre")) return null;
        var ext = os == "windows" ? "zip" : "tar.gz";
        var pattern = $"OpenJDK{major}U-{imageType}_{arch}_{os}_hotspot_([0-9._]+)\\.{Regex.Escape(ext)}";
        string? bestFile = null;
        string? bestVersion = null;
        foreach (Match m in Regex.Matches(html, pattern))
        {
            var version = m.Groups[1].Value;
            // 版本比较：按「数字段」逐段比，补丁优先于构建号
            if (bestVersion is null || CompareVersions(version, bestVersion) > 0)
            {
                bestFile = m.Value;
                bestVersion = version;
            }
        }
        return bestFile is null ? null : $"{TunaRoot}/{major}/{imageType}/{arch}/{os}/{bestFile}";
    }

    /// <summary>比较两个点分版本串（17.0.21_9 &gt; 17.0.21_8 &gt; 17.0.9_1）。</summary>
    internal static int CompareVersions(string a, string b)
    {
        var pa = a.Split('.', '_');
        var pb = b.Split('.', '_');
        for (var i = 0; i < Math.Max(pa.Length, pb.Length); i++)
        {
            var na = i < pa.Length && int.TryParse(pa[i], out var x) ? x : -1;
            var nb = i < pb.Length && int.TryParse(pb[i], out var y) ? y : -1;
            if (na != nb) return na.CompareTo(nb);
        }
        return 0;
    }
}
