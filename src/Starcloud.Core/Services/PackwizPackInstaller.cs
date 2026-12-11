// packwiz 整合包的完整安装入口。
// PackwizInstaller 只负责按 index / *.pw.toml 把 mod 下载进实例；这里补上：
//   · 包内普通文件（config、scripts 等）的落位——它们不是 mod，没有下载地址，必须从 zip 解出来；
//   · 版本推断（pack.toml 的 [versions] 优先，其次 mod 元数据），产出与其他整合包一致的
//     MrPackInstallResult，交给调用方联动安装原版与加载器。
// 元数据文件（pack.toml / index.toml / *.pw.toml）不落进实例，避免污染游戏目录。
using System.IO.Compression;
using System.Text.RegularExpressions;

namespace Starcloud.Core.Services;

/// <summary>packwiz 包元信息（导入前预览用）</summary>
public sealed record PackwizPackageInfo(
    string Name,
    string VersionId,
    string GameVersion,
    IReadOnlyDictionary<string, string> Dependencies,
    int DownloadFileCount,
    int ContentFileCount,
    long TotalBytes);

public static class PackwizPackInstaller
{
    private static readonly Regex NameLine = new(@"^\s*name\s*=\s*""([^""]*)""", RegexOptions.Compiled);
    private static readonly Regex VersionLine = new(@"^\s*version\s*=\s*""([^""]*)""", RegexOptions.Compiled);

    /// <summary>读取 packwiz 包元信息：pack.toml 的名称 / 版本 + 版本推断 + 索引条目统计。</summary>
    public static PackwizPackageInfo ReadPackageInfo(string packPath, string? contentRoot = null)
    {
        var root = NormalizeRoot(contentRoot);
        var version = PackVersionSniffer.Sniff(packPath, root);
        var name = "";
        var packVersion = "";
        var downloads = 0;
        var content = 0;
        long bytes = 0;

        using var zip = PackZip.Open(packPath);
        foreach (var entry in zip.Entries)
        {
            if (entry.Name.Length == 0) continue;
            var relative = Relative(entry, root);
            if (relative is null) continue;

            if (relative.Equals("pack.toml", StringComparison.OrdinalIgnoreCase))
            {
                ReadPackToml(entry, ref name, ref packVersion);
                continue;
            }
            if (IsMetadata(relative)) continue;

            content++;
            bytes += Math.Max(entry.Length, 0);
        }

        // 下载条目：按元数据文件计数（可选组 / 服务端专属在安装时会跳过，这里只做预览估算）
        foreach (var entry in zip.Entries)
        {
            if (entry.Name.Length == 0) continue;
            var relative = Relative(entry, root);
            if (relative is null || !relative.EndsWith(".pw.toml", StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                using var stream = entry.Open();
                using var reader = new StreamReader(stream);
                var meta = PackwizToml.ParseMetafile(reader.ReadToEnd());
                if (meta.Optional || string.Equals(meta.Side, "server", StringComparison.OrdinalIgnoreCase)) continue;
                if (!string.IsNullOrWhiteSpace(meta.Url)) downloads++;
            }
            catch
            {
                // 元数据损坏：安装阶段会单独报告，预览先跳过
            }
        }

        return new PackwizPackageInfo(
            string.IsNullOrWhiteSpace(name) ? Path.GetFileNameWithoutExtension(packPath) : name,
            packVersion,
            version.Minecraft ?? "",
            DependenciesOf(version),
            downloads,
            content,
            bytes);
    }

    /// <summary>
    /// 安装 packwiz 整合包到 installRoot：
    /// 1) 把包内普通文件按包内相对路径铺进实例；2) 按索引下载 mod。
    /// 失败项由 PackwizInstaller 汇总（与 Modrinth 安装器一致：不因个别文件失败中断整包）。
    /// </summary>
    public static async Task<MrPackInstallResult> InstallAsync(
        string packPath, string? contentRoot, string installRoot,
        DownloadService downloader, IProgress<BatchProgress>? progress, CancellationToken ct)
    {
        var root = NormalizeRoot(contentRoot);
        var version = PackVersionSniffer.Sniff(packPath, root);
        var extracted = await Task.Run(() => ExtractContent(packPath, root, installRoot, progress, ct), ct);
        ct.ThrowIfCancellationRequested();

        var mods = await PackwizInstaller.InstallModsAsync(
            packPath, root, installRoot, downloader, progress, ct);

        LauncherLog.Write("pack",
            $"packwiz 安装完成：{Path.GetFileName(packPath)} → {installRoot}；"
            + $"mc={version.Minecraft ?? "?"}，加载器={version.Loader ?? "?"} {version.LoaderVersion ?? ""}；"
            + $"包内文件 {extracted.Files} 个 {extracted.Bytes / 1048576.0:F1} MB，"
            + $"mod 下载 {mods.Downloaded} 个，跳过 {mods.Skipped}，失败 {mods.Failed}");

        return new MrPackInstallResult(
            version.Minecraft ?? "",
            DependenciesOf(version),
            mods.Downloaded,
            extracted.Bytes);
    }

    private static (int Files, long Bytes) ExtractContent(
        string packPath, string root, string installRoot,
        IProgress<BatchProgress>? progress, CancellationToken ct)
    {
        Directory.CreateDirectory(installRoot);
        var entries = new List<(ZipArchiveEntry Entry, string Relative)>();
        long totalBytes = 0;
        using var archive = PackZip.Open(packPath);
        foreach (var entry in archive.Entries)
        {
            if (entry.Name.Length == 0) continue;
            var relative = Relative(entry, root);
            if (relative is null || IsMetadata(relative)) continue;
            entries.Add((entry, relative));
            totalBytes += Math.Max(entry.Length, 0);
        }

        var done = 0;
        long doneBytes = 0;
        foreach (var (entry, relative) in entries)
        {
            ct.ThrowIfCancellationRequested();
            var dest = PackPathGuard.Resolve(installRoot, relative, sanitize: true);
            if (dest is null)
            {
                LauncherLog.Write("pack", $"跳过非法压缩包路径：{entry.FullName}");
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            entry.ExtractToFile(dest, overwrite: true);
            done++;
            doneBytes += Math.Max(entry.Length, 0);
            progress?.Report(new BatchProgress("packwiz 文件", done, entries.Count, doneBytes, totalBytes,
                totalBytes > 0 ? (int)(doneBytes * 100 / totalBytes) : 0, null));
        }
        return (done, doneBytes);
    }

    /// <summary>包内相对路径（相对内容根）；不在根下返回 null。</summary>
    private static string? Relative(ZipArchiveEntry entry, string root)
    {
        var full = entry.FullName.Replace('\\', '/');
        if (root.Length == 0) return full;
        return full.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase)
            ? full[(root.Length + 1)..]
            : null;
    }

    private static bool IsMetadata(string relative) =>
        relative.Equals("pack.toml", StringComparison.OrdinalIgnoreCase)
        || relative.Equals("index.toml", StringComparison.OrdinalIgnoreCase)
        || relative.EndsWith(".pw.toml", StringComparison.OrdinalIgnoreCase);

    private static void ReadPackToml(ZipArchiveEntry entry, ref string name, ref string version)
    {
        try
        {
            using var stream = entry.Open();
            using var reader = new StreamReader(stream);
            for (var i = 0; i < 80 && reader.ReadLine() is { } line; i++)
            {
                var trimmed = line.Trim();
                if (trimmed.StartsWith('[')) break; // 顶层键在第一个表之前
                if (trimmed.StartsWith('#')) continue;
                if (name.Length == 0 && NameLine.Match(line) is { Success: true } nm)
                    name = nm.Groups[1].Value;
                if (version.Length == 0 && VersionLine.Match(line) is { Success: true } vm)
                    version = vm.Groups[1].Value;
            }
        }
        catch
        {
            // 读不到就用文件名兜底
        }
    }

    /// <summary>把版本推断结果映射成整合包依赖键（与 Modrinth 安装链路一致）。</summary>
    private static IReadOnlyDictionary<string, string> DependenciesOf(PackVersionInfo version)
    {
        var deps = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(version.Minecraft)) deps["minecraft"] = version.Minecraft!;
        var key = version.Loader?.ToLowerInvariant() switch
        {
            "fabric" => "fabric-loader",
            "quilt" => "quilt-loader",
            "forge" => "forge",
            "neoforge" => "neoforge",
            _ => null,
        };
        // 没有具体加载器版本时不写进依赖：安装链路会把空版本当成真实版本去请求
        if (key is not null && !string.IsNullOrWhiteSpace(version.LoaderVersion))
            deps[key] = version.LoaderVersion!;
        return deps;
    }

    private static string NormalizeRoot(string? contentRoot) =>
        string.IsNullOrWhiteSpace(contentRoot) ? "" : contentRoot.Replace('\\', '/').Trim('/');
}
