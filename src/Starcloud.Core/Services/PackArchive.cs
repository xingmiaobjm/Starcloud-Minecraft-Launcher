// 整合包归档识别与路径安全：Modrinth .mrpack / CurseForge .zip / MultiMC·Prism 实例包
//
// 导入侧共用：先嗅探归档属于哪种格式（并容忍外层多套一层目录），再统一用 PackPathGuard
// 校验包内相对路径，避免 JSON 或归档中的 ".." / 盘符把文件写到目标目录之外。

using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace Starcloud.Core.Services;

/// <summary>支持的整合包归档格式</summary>
public enum ModPackFormat
{
    Modrinth,
    CurseForge,
    MultiMc,
    /// <summary>packwiz（pack.toml + index）：mod 由索引里的 URL 引用，不是打包在 zip 里</summary>
    Packwiz,
    /// <summary>ATLauncher（instance.json）：结构接近 MultiMC，按裸内容铺入</summary>
    AtLauncher,
    /// <summary>HMCL 旧导出格式（modpack.json）：按裸内容铺入</summary>
    Hmcl,
    /// <summary>Technic（bin/modpack.jar 声明自定义版本）：内容铺入 + 版本 JSON 从 jar 内提取</summary>
    Technic,
    /// <summary>
    /// MCBBS（mcbbs.packmeta / 带 addons 的 manifest.json）：国内主流整合包格式。
    /// addons 声明 game/forge/fabric 等组件版本，overrides 下的内容铺进实例。
    /// </summary>
    Mcbbs,
    /// <summary>没有清单文件的通用 zip：按 .minecraft / mods / config 结构直接铺进实例</summary>
    Raw,
}

/// <summary>归档识别结果（EntryRoot 为包内根目录，根级包为 null）</summary>
public sealed record ModPackProbe(ModPackFormat Format, string? EntryRoot)
{
    /// <summary>
    /// 内层归档在外层 zip 里的完整名字（嵌套包才有：外层只是壳，真包在里面）。
    /// <para>由 <see cref="ModPackDetector"/> 探测时标记；安装前
    /// <see cref="ModPackArchive.FlattenIfNested"/> 据此抽出内层再拍平。</para>
    /// </summary>
    public string? NestedEntry { get; init; }

    public string FormatName => Format switch
    {
        ModPackFormat.Modrinth => "Modrinth",
        ModPackFormat.CurseForge => "CurseForge",
        _ => "MultiMC / Prism",
    };

    /// <summary>包内根目录（posix 相对路径，根级包为空串）</summary>
    public string Root => EntryRoot ?? "";

    /// <summary>把包内相对路径拼成归档内的完整条目名</summary>
    public string Entry(string relative) =>
        string.IsNullOrEmpty(EntryRoot) ? relative : $"{EntryRoot}/{relative}";
}

/// <summary>
/// 整合包 zip 的统一打开方式：
///   · 未打 UTF-8 标志的中文包按 GBK(936) 回退解码，避免 overrides 里的中文文件名变成乱码；
///   · 其余照常用 UTF-8（.NET 默认）。
/// </summary>
public static class PackZip
{
    static PackZip() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static ZipArchive Open(string path)
    {
        var utf8 = ZipFile.Open(path, ZipArchiveMode.Read);
        try
        {
            if (!utf8.Entries.Any(e => e.FullName.Contains('�'))) return utf8;
        }
        catch
        {
            return utf8;
        }
        utf8.Dispose();
        try
        {
            return ZipFile.Open(path, ZipArchiveMode.Read, Encoding.GetEncoding(936));
        }
        catch
        {
            return ZipFile.Open(path, ZipArchiveMode.Read);
        }
    }

    /// <summary>解压全部条目到目录（逐条过 PackPathGuard，拒绝 zip-slip）。</summary>
    public static void ExtractTo(string archivePath, string destDir)
    {
        Directory.CreateDirectory(destDir);
        using var zip = Open(archivePath);
        foreach (var entry in zip.Entries)
        {
            if (entry.Name.Length == 0) continue;
            var dest = PackPathGuard.Resolve(destDir, entry.FullName);
            if (dest is null)
            {
                LauncherLog.Write("pack", $"跳过非法压缩包路径：{entry.FullName}");
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            entry.ExtractToFile(dest, overwrite: true);
        }
    }

    /// <summary>
    /// 只解压「在指定前缀下」的条目（逐条过 PackPathGuard）。
    /// <para>为什么需要：Modrinth 整合包的 overrides 往往有几百 MB，原来的做法是
    /// <b>整包解压到临时目录 → 再把 overrides 拷到实例目录</b> ——
    /// 同一份数据写两遍磁盘，大包要几分钟。改成按需只取 overrides 与索引，
    /// 直接落到目标目录，省掉一次全量解压 + 一次全量拷贝。</para>
    /// </summary>
    /// <param name="archivePath">压缩包路径</param>
    /// <param name="destDir">目标目录（条目的相对路径原样落在这里）</param>
    /// <param name="prefixes">要解压的条目名前缀（如 overrides / client-overrides）</param>
    /// <returns>实际解压的文件数</returns>
    public static int ExtractPrefixes(string archivePath, string destDir, IReadOnlyList<string> prefixes)
    {
        if (prefixes.Count == 0) return 0;
        Directory.CreateDirectory(destDir);
        // 解压是最花时间的一步（几百 MB 能跑几十秒）：数量 / 字节 / 耗时 / 目的地全要落日志，
        // 否则用户说「导入慢」时无法回答时间去了哪（2026-11-06 排障教训）。
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var count = 0;
        long bytes = 0;
        var skipped = 0;
        using var zip = Open(archivePath);
        foreach (var entry in zip.Entries)
        {
            if (entry.Name.Length == 0) continue;
            var full = entry.FullName.Replace('\\', '/');
            // 只要前缀下的条目；前缀本身是目录项时跳过（entry.Name 为空已在上面挡掉）
            var matched = false;
            foreach (var prefix in prefixes)
            {
                if (full.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase))
                {
                    matched = true;
                    break;
                }
            }
            if (!matched) continue;

            // 落盘时去掉前缀（overrides/xxx → xxx），与原来「解压到临时目录再整目录拷贝」的结果一致
            var relative = StripPrefix(full, prefixes);
            var dest = PackPathGuard.Resolve(destDir, relative);
            if (dest is null)
            {
                skipped++;
                LauncherLog.Write("pack", $"跳过非法压缩包路径：{entry.FullName}");
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            entry.ExtractToFile(dest, overwrite: true);
            count++;
            bytes += Math.Max(entry.Length, 0);
            // 逐条目走 Trace（调试强度才记录）；大文件（≥64 MiB）升到 Debug，
            // 这类条目自己就能占掉一半耗时，不用开最强档也能看见
            LauncherLog.Trace("pack", $"解压 #{count}：{relative}（{entry.Length} B）");
            if (entry.Length >= 64 * 1024 * 1024)
                LauncherLog.Debug("pack",
                    $"解压大文件：{relative}（{entry.Length / 1048576.0:F0} MB）");
        }
        sw.Stop();
        LauncherLog.Write("pack",
            $"解压完成：[{string.Join(", ", prefixes)}] → {destDir}，{count} 个文件 {bytes / 1048576.0:F1} MB，"
            + $"{sw.Elapsed.TotalSeconds:F1}s"
            + (skipped > 0 ? $"，跳过非法路径 {skipped} 个" : "")
            + $"（{bytes / 1048576.0 / Math.Max(0.001, sw.Elapsed.TotalSeconds):F0} MB/s）");
        return count;
    }

    /// <summary>去掉条目名里匹配到的前缀（取最长的那个），返回包内相对路径。</summary>
    private static string StripPrefix(string fullName, IReadOnlyList<string> prefixes)
    {
        var best = prefixes[0];
        foreach (var prefix in prefixes)
            if (fullName.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase) &&
                prefix.Length > best.Length)
                best = prefix;
        return fullName[(best.Length + 1)..];
    }
}

/// <summary>
/// 包内 JSON 读取：很多中文整合包的 JSON 带 UTF-8 BOM（记事本/Windows 工具产出），
/// System.Text.Json 会把它当非法起始值。统一用 StreamReader 去 BOM 后再解析。
/// </summary>
public static class PackJson
{
    public static string ReadText(Stream stream)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8,
            detectEncodingFromByteOrderMarks: true, bufferSize: 4096, leaveOpen: true);
        return reader.ReadToEnd().TrimStart('\uFEFF');
    }

    public static string ReadFileText(string path)
    {
        using var stream = File.OpenRead(path);
        return ReadText(stream);
    }
}

/// <summary>按内容嗅探归档属于哪种整合包格式（不看扩展名，容忍嵌套根目录）</summary>
public static class ModPackDetector
{
    /// <summary>扩展名是否可能是整合包归档</summary>
    public static bool IsArchive(string path)
    {
        var ext = Path.GetExtension(path);
        return ext.Equals(".mrpack", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".zip", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".7z", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".rar", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".tar", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".tgz", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".gz", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 按文件头魔数判断是不是归档（不管扩展名）。
    /// <para>为什么需要：下载站常给出没有扩展名、或被改成 .mcpack / .dat 的包，
    /// 按扩展名过滤会让用户拖进来毫无反应。zip = PK\x03\x04 / PK\x05\x06，
    /// 7z = 37 7A BC AF 27 1C，rar = Rar!\x1a\x07。</para>
    /// </summary>
    public static bool LooksLikeArchive(string path)
    {
        if (IsArchive(path)) return true;
        try
        {
            using var fs = File.OpenRead(path);
            Span<byte> head = stackalloc byte[8];
            var n = fs.Read(head);
            if (n >= 4 && head[0] == (byte)'P' && head[1] == (byte)'K'
                && (head[2] == 3 || head[2] == 5) && (head[3] == 4 || head[3] == 6))
                return true;
            if (n >= 6 && head[0] == 0x37 && head[1] == 0x7A && head[2] == 0xBC
                && head[3] == 0xAF && head[4] == 0x27 && head[5] == 0x1C)
                return true;
            if (n >= 7 && head[0] == (byte)'R' && head[1] == (byte)'a' && head[2] == (byte)'r'
                && head[3] == (byte)'!' && head[4] == 0x1A && head[5] == 0x07)
                return true;
            // gzip（.tar.gz / .tgz 的容器）与裸 tar（offset 257 的 ustar 在 head 外，先按 gzip 认）
            if (n >= 2 && head[0] == 0x1F && head[1] == 0x8B) return true;
            return false;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 按魔数/扩展名判断后给出可用的归档路径：扩展名不认识时补一个正确的后缀，
    /// 因为后续的容器归一化按扩展名分发（.7z/.rar/.tgz）。
    /// </summary>
    public static string? ResolveArchivePath(string path)
    {
        if (IsArchive(path)) return path;
        if (!LooksLikeArchive(path)) return null;
        try
        {
            using var fs = File.OpenRead(path);
            Span<byte> head = stackalloc byte[8];
            fs.Read(head);
            var ext = head[0] == (byte)'P' && head[1] == (byte)'K' ? ".zip"
                : head[0] == 0x1F && head[1] == 0x8B ? ".gz"
                : head[0] == 0x37 ? ".7z"
                : head[0] == (byte)'R' ? ".rar"
                : null;
            if (ext is null) return null;
            var target = path + ext;
            if (!File.Exists(target)) File.Copy(path, target, overwrite: false);
            return File.Exists(target) ? target : path;
        }
        catch
        {
            return null;
        }
    }

    public static ModPackProbe? Detect(string archivePath)
    {
        if (!File.Exists(archivePath)) return null;
        using var zip = PackZip.Open(archivePath);
        var probe = Detect(zip);
        if (probe is not null) return probe;
        return DetectNested(zip, archivePath);
    }

    /// <summary>
    /// 嵌套包：外层 zip 只是把内层 .mrpack / .zip 又包了一层（不少站点的下载就是这种形态）。
    /// 外层识别不出任何结构时，若包内恰好有唯一的内层归档（且 ≤2GB 防呆），抽出来再识别一次。
    /// </summary>
    private static ModPackProbe? DetectNested(ZipArchive outer, string outerPath)
    {
        try
        {
            var candidates = outer.Entries
                .Where(e => !e.FullName.EndsWith('/')
                            && (e.FullName.EndsWith(".mrpack", StringComparison.OrdinalIgnoreCase)
                                || e.FullName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                            && e.Length > 0 && e.Length <= 2L * 1024 * 1024 * 1024)
                .ToList();
            if (candidates.Count != 1) return null;

            var nestedPath = Path.Combine(Path.GetTempPath(), "starcloud-nested",
                Guid.NewGuid().ToString("N") + Path.GetExtension(candidates[0].FullName));
            Directory.CreateDirectory(Path.GetDirectoryName(nestedPath)!);
            try
            {
                candidates[0].ExtractToFile(nestedPath, overwrite: true);
                using var inner = PackZip.Open(nestedPath);
                var probe = Detect(inner);
                // 标记内层归档在包里的位置：安装前 FlattenIfNested 要把它抽出来拍平。
                // 这里不能只返回内层探测结果而不留标记 —— 调用方手里还是外层 zip，
                // 安装器在外层里找不到清单（实测：嵌套 .mrpack 识别成功、导入必失败）。
                return probe is null ? null : probe with { NestedEntry = candidates[0].FullName };
            }
            finally
            {
                try { File.Delete(nestedPath); } catch { }
            }
        }
        catch
        {
            // 嵌套识别只是多一次机会：失败按「识别不了」走原报错路径
            return null;
        }
    }

    /// <summary>
    /// 诊断用：把包内前 N 个条目拼成一行，导入失败时写进日志 —
    /// 一眼就能看出这个 zip 的目录结构（`Minecraft/versions/1.21/mods/…` 这类）。
    /// </summary>
    public static string DescribeLayout(string packPath, int maxEntries = 15)
    {
        try
        {
            using var zip = System.IO.Compression.ZipFile.OpenRead(packPath);
            var names = zip.Entries
                .Where(e => !e.FullName.EndsWith('/'))
                .Take(maxEntries)
                .Select(e => e.FullName)
                .ToList();
            var total = zip.Entries.Count;
            return total == 0 ? "（空包）" : $"{total} 个条目，前 {names.Count} 个：{string.Join(" | ", names)}";
        }
        catch (Exception ex)
        {
            return $"（读取失败：{ex.Message}）";
        }
    }

    public static ModPackProbe? Detect(ZipArchive zip)
    {
        // 每种格式只保留深度最浅的候选目录（外层被多套一层时取最外层）
        var best = new Dictionary<ModPackFormat, (string Root, int Depth)>();
        var candidateCount = 0;
        foreach (var entry in zip.Entries)
        {
            var name = entry.FullName.Replace('\\', '/');
            if (name.EndsWith('/')) continue;
            var slash = name.LastIndexOf('/');
            var dir = slash < 0 ? "" : name[..slash];
            var leaf = slash < 0 ? name : name[(slash + 1)..];
            var depth = slash < 0 ? 0 : dir.Count(c => c == '/') + 1;

            ModPackFormat? format = leaf.ToLowerInvariant() switch
            {
                "modrinth.index.json" => ModPackFormat.Modrinth,
                // manifest.json 有三种来源：CurseForge（minecraft 字段）、MCBBS（addons 字段）；
                // 都不像就不认（避免把随便一个同名文件当整合包）
                "manifest.json" => LooksLikeCurseForge(entry) ? ModPackFormat.CurseForge
                    : LooksLikeMcbbs(entry) ? ModPackFormat.Mcbbs : null,
                "mcbbs.packmeta" => ModPackFormat.Mcbbs,
                "mmc-pack.json" or "instance.cfg" => ModPackFormat.MultiMc,
                "pack.toml" => LooksLikePackwiz(entry) ? ModPackFormat.Packwiz : null,
                "instance.json" => LooksLikeAtLauncher(entry) ? ModPackFormat.AtLauncher : null,
                "modpack.json" => LooksLikeHmcl(entry) ? ModPackFormat.Hmcl : null,
                // Technic 的标志物是 bin/modpack.jar（leaf 只留最后一段文件名，这里只认文件名，
                // 内容根取 bin 的上一层；外层被套目录时即 <root>/bin/modpack.jar）
                "modpack.jar" when dir is "bin" || dir.EndsWith("/bin") => ModPackFormat.Technic,
                _ => null,
            };
            if (format is null)
            {
                // 名字像清单但内容嗅探不过的：Trace 记下（「为什么我的包识别不了」的第一线索）
                if (leaf.ToLowerInvariant() is "manifest.json" or "pack.toml"
                    or "instance.json" or "modpack.json")
                    LauncherLog.Trace("detect",
                        $"清单候选不匹配：{name}（内容不像任何已知格式，跳过）");
                continue;
            }
            candidateCount++;
            LauncherLog.Trace("detect",
                $"清单候选：{name} → {format}（深度 {depth}）");

            // Technic 的内容根剥掉 bin 这一层（mods / config 等在 bin 的上一级）
            if (format == ModPackFormat.Technic)
                dir = dir switch
                {
                    "bin" => "",
                    _ => dir.EndsWith("/bin") ? dir[..^4] : dir,
                };

            if (!best.TryGetValue(format.Value, out var cur) || depth < cur.Depth)
                best[format.Value] = (dir, depth);
        }
        if (candidateCount == 0)
            LauncherLog.Debug("detect", "包内没有任何已知格式清单，尝试按裸内容包处理");

        ModPackFormat[] priority =
        [
            ModPackFormat.Modrinth, ModPackFormat.CurseForge, ModPackFormat.Mcbbs,
            ModPackFormat.MultiMc,
            ModPackFormat.Packwiz, ModPackFormat.AtLauncher, ModPackFormat.Hmcl,
            ModPackFormat.Technic,
        ];
        foreach (var format in priority)
        {
            if (best.TryGetValue(format, out var hit))
                return new ModPackProbe(format, string.IsNullOrEmpty(hit.Root) ? null : hit.Root);
        }

        // 没有任何清单：再看是不是“裸内容” zip（PCL/HMCL 的拖入安装、手工压的 .minecraft）
        return DetectRaw(zip);
    }

    /// <summary>
    /// 提取 Technic 包 bin/modpack.jar 内的 version.json（Technic 的自定义版本声明：
    /// mainClass / libraries / 启动参数都在里面）。非 Technic 包返回 null。
    /// </summary>
    public static (string Json, string? InheritsFrom)? ReadTechnicVersionJson(string packPath)
    {
        try
        {
            using var pack = ZipFile.OpenRead(packPath);
            // 路径大小写不敏感 + 兼容外层套目录（<root>/bin/modpack.jar）
            var entry = pack.Entries.FirstOrDefault(e =>
                e.FullName.Replace('\\', '/').EndsWith("bin/modpack.jar", StringComparison.OrdinalIgnoreCase));
            if (entry is null) return null;
            using var inner = entry.Open();
            using var modpackJar = new ZipArchive(inner, ZipArchiveMode.Read);
            var versionEntry = modpackJar.GetEntry("version.json")
                ?? modpackJar.Entries.FirstOrDefault(e =>
                    e.FullName.Replace('\\', '/').Equals("version.json", StringComparison.OrdinalIgnoreCase));
            if (versionEntry is null) return null;
            using var reader = new StreamReader(versionEntry.Open());
            var json = reader.ReadToEnd();
            string? inherits = null;
            using (var doc = System.Text.Json.JsonDocument.Parse(json))
            {
                if (doc.RootElement.TryGetProperty("inheritsFrom", out var inh) &&
                    inh.ValueKind == System.Text.Json.JsonValueKind.String)
                    inherits = inh.GetString();
            }
            return (json, inherits);
        }
        catch
        {
            return null;   // 不是 Technic 包或 jar 损坏：调用方按未知处理
        }
    }

    /// <summary>裸内容候选根：优先 .minecraft / minecraft，其次 mods / config 等游戏目录</summary>
    private static ModPackProbe? DetectRaw(ZipArchive zip)
    {
        string? bestRoot = null;
        var bestDepth = int.MaxValue;
        var bestScore = 0;

        foreach (var entry in zip.Entries)
        {
            var name = entry.FullName.Replace('\\', '/');
            if (name.EndsWith('/')) continue;
            var lower = name.ToLowerInvariant();

            foreach (var (marker, score, includeInRoot) in RawMarkers)
            {
                var idx = lower.IndexOf("/" + marker, StringComparison.Ordinal);
                string prefix;
                if (idx >= 0)
                    prefix = name[..idx];
                else if (lower.StartsWith(marker, StringComparison.Ordinal))
                    prefix = "";
                else
                    continue;

                // .minecraft / minecraft 是内容根本身；mods、config 只是内容根下的子目录。
                // 标记表用小写匹配，但返回的根目录要保留包内实际大小写（PCL 导出是 Minecraft）
                var dir = marker.TrimEnd('/');
                var actualDir = idx >= 0
                    ? name.Substring(idx + 1, Math.Min(dir.Length, name.Length - idx - 1))
                    : name[..Math.Min(dir.Length, name.Length)];
                var root = includeInRoot
                    ? (prefix.Length == 0 ? actualDir : prefix + "/" + actualDir)
                    : prefix;
                var depth = root.Length == 0 ? 0 : root.Count(c => c == '/') + 1;
                // 先看“更像游戏根”的标记（.minecraft > minecraft > mods…），
                // 同分时取更深的那层：Outer/MyPack/.minecraft 应取后者，而不是外层包装目录
                if (bestRoot is null || score > bestScore || (score == bestScore && depth > bestDepth))
                {
                    bestRoot = root;
                    bestDepth = depth;
                    bestScore = score;
                }
                break;
            }
        }

        if (bestRoot is null)
        {
            // 包根就是一个版本文件夹：<id>/<id>.json（PCL / HMCL「只导出某个版本」常见）
            foreach (var entry in zip.Entries)
            {
                var name = entry.FullName.Replace('\\', '/');
                var slash = name.LastIndexOf('/');
                if (slash <= 0) continue;
                var dir = name[..slash];
                var leaf = name[(slash + 1)..];
                if (dir.Contains('/')) continue;
                if (!leaf.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) continue;
                if (!Path.GetFileNameWithoutExtension(leaf).Equals(dir, StringComparison.OrdinalIgnoreCase)) continue;
                bestRoot = dir;
                break;
            }
        }

        if (bestRoot is null) return null;
        return new ModPackProbe(ModPackFormat.Raw, string.IsNullOrEmpty(bestRoot) ? null : bestRoot);
    }

    private static readonly (string Marker, int Score, bool IncludeInRoot)[] RawMarkers =
    [
        (".minecraft/", 30, true),
        ("minecraft/", 20, true),          // PCL 导出常用 Minecraft 大写目录（匹配用小写名）
        ("versions/", 14, false),          // 完整游戏目录：versions/<id>/<id>.json
        ("mods/", 15, false),
        ("pcl/", 12, false),               // PCL 导出带的配置目录（PCL/Setup.ini）
        ("setup.ini", 12, false),          // PCL 的安装配置
        ("minecraftversion.txt", 12, false), // PCL 记录的版本号
        ("libraries/", 9, false),          // 完整游戏目录：libraries + assets
        ("assets/", 7, false),
        ("config/", 10, false),
        ("options.txt", 10, false),
        ("servers.dat", 10, false),
        ("saves/", 8, false),
        ("resourcepacks/", 8, false),
        ("shaderpacks/", 8, false),
        ("kubejs/", 9, false),              // 技术型整合包常只有 kubejs 脚本而无 versions/libraries
        ("defaultconfigs/", 9, false),      // 服务器包常见：默认配置随包分发
    ];

    /// <summary>packwiz 的 pack.toml 必须是 TOML（含 [index] 段或 name/version 键），排除同名杂项</summary>
    private static bool LooksLikePackwiz(ZipArchiveEntry entry)
    {
        try
        {
            using var stream = entry.Open();
            using var reader = new StreamReader(stream);
            var text = reader.ReadToEnd();
            if (text.Length == 0 || text.Length > 256 * 1024) return false;
            return text.Contains("[index]", StringComparison.OrdinalIgnoreCase)
                   || text.Contains("name =", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>HMCL 旧导出格式的 modpack.json：JSON 对象且含 version 或 modpackVersion 字段</summary>
    private static bool LooksLikeHmcl(ZipArchiveEntry entry)
    {
        try
        {
            using var stream = entry.Open();
            using var doc = JsonDocument.Parse(PackJson.ReadText(stream));
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
            return doc.RootElement.TryGetProperty("modpackVersion", out _)
                   || doc.RootElement.TryGetProperty("version", out _);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>ATLauncher 的 instance.json 是对象且含 launcher/id 之一；MultiMC 用的是 mmc-pack.json</summary>
    private static bool LooksLikeAtLauncher(ZipArchiveEntry entry)
    {
        try
        {
            using var stream = entry.Open();
            using var doc = JsonDocument.Parse(PackJson.ReadText(stream));
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
            return doc.RootElement.TryGetProperty("launcher", out _)
                   || doc.RootElement.TryGetProperty("id", out _);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>CurseForge 的 manifest.json 必须带 minecraft 字段，否则只是同名文件</summary>
    private static bool LooksLikeCurseForge(ZipArchiveEntry entry)
    {
        try
        {
            using var stream = entry.Open();
            using var doc = JsonDocument.Parse(PackJson.ReadText(stream));
            return doc.RootElement.ValueKind == JsonValueKind.Object
                   && doc.RootElement.TryGetProperty("minecraft", out _);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// MCBBS 整合包（国内主流格式）：清单里一定有 addons 数组（声明 game/forge/fabric 等组件），
    /// 这也是它和 CurseForge 同名 manifest.json 的唯一区分点。
    /// </summary>
    private static bool LooksLikeMcbbs(ZipArchiveEntry entry)
    {
        try
        {
            using var stream = entry.Open();
            using var doc = JsonDocument.Parse(PackJson.ReadText(stream));
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
            if (!doc.RootElement.TryGetProperty("addons", out var addons)) return false;
            if (addons.ValueKind != JsonValueKind.Array) return false;
            // addons 必须至少声明 game 版本，否则这个包没法装
            return addons.EnumerateArray().Any(a =>
                a.ValueKind == JsonValueKind.Object &&
                a.TryGetProperty("id", out var id) &&
                string.Equals(id.GetString(), "game", StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 读 MCBBS 清单：返回 (包名, MC 版本, 组件表)。组件表已归一成
    /// 与 Modrinth 依赖同名（fabric-loader / quilt-loader / forge / neoforge）。
    /// </summary>
    public static (string Name, string GameVersion, Dictionary<string, string> Dependencies)?
        ReadMcbbsMeta(string packPath)
    {
        try
        {
            using var zip = PackZip.Open(packPath);
            var entry = zip.Entries.FirstOrDefault(e =>
            {
                var n = e.FullName.Replace('\\', '/');
                return n.EndsWith("mcbbs.packmeta", StringComparison.OrdinalIgnoreCase)
                    || n.EndsWith("manifest.json", StringComparison.OrdinalIgnoreCase);
            });
            if (entry is null) return null;

            using var stream = entry.Open();
            using var doc = JsonDocument.Parse(PackJson.ReadText(stream));
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;

            var name = root.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? "" : "";
            var deps = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var game = "";
            if (root.TryGetProperty("addons", out var addons) &&
                addons.ValueKind == JsonValueKind.Array)
            {
                foreach (var addon in addons.EnumerateArray())
                {
                    if (addon.ValueKind != JsonValueKind.Object) continue;
                    var id = addon.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
                    var ver = addon.TryGetProperty("version", out var vEl) ? vEl.GetString() : null;
                    if (string.IsNullOrWhiteSpace(id)) continue;
                    switch (id.ToLowerInvariant())
                    {
                        case "game": game = ver ?? ""; break;
                        case "fabric": deps["fabric-loader"] = ver ?? ""; break;
                        case "quilt": deps["quilt-loader"] = ver ?? ""; break;
                        case "forge": deps["forge"] = ver ?? ""; break;
                        case "neoforge": deps["neoforge"] = ver ?? ""; break;
                        // optifine 不写进依赖表：需要专门的安装链，装了也未必匹配得上
                    }
                }
            }
            if (game.Length == 0 && !deps.ContainsKey("forge")) return null;
            return (name, game, deps);
        }
        catch
        {
            return null;
        }
    }
}

/// <summary>整合包归档预处理</summary>
public static class ModPackArchive
{
    /// <summary>
    /// 把 7z / tar.gz 整合包解开重压成 zip；zip / .mrpack 原样返回。
    /// <para>
    /// 为什么转成 zip：识别与安装全链路（嵌套拍平、overrides 解压、路径安全校验）
    /// 都建立在 ZipArchive 上；7z / tar.gz 只是入口形态不同，内容与 zip 包一致。
    /// 很多 CurseForge 服务器包、国内整合包发的是 7z —— 入口不认它们，
    /// 用户看到的就是「选不了 / 识别不了」。</para>
    /// <returns>zipPath = 归一化后的包路径（与入参相同时不复制）；workDir = 临时工作目录
    /// （调用方导入结束后连目录一起删除；zipPath 为空串表示无需处理）。</returns>
    /// </summary>
    public static async Task<(string ZipPath, string WorkDir)> NormalizeAsync(string archivePath)
    {
        var ext = Path.GetExtension(archivePath).ToLowerInvariant();
        if (ext is not (".7z" or ".rar" or ".tar" or ".tgz" or ".gz"))
        {
            LauncherLog.Debug("pack", $"容器归一化：{Path.GetFileName(archivePath)} 已是 zip，无需转换");
            return (archivePath, "");
        }

        // 7z/rar/tar.gz 的导入要「解开 → 重新压成 zip」两遍 IO，几百 MB 的包能跑几十秒：
        // 耗时、体积、临时目录都记下来，事后才知道时间花在哪。
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var sizeMb = new FileInfo(archivePath).Length / 1048576.0;
        LauncherLog.Write("pack", $"容器归一化开始：{Path.GetFileName(archivePath)}（{sizeMb:F1} MB，{ext}）→ 解开重压为 zip");

        var work = Path.Combine(Path.GetTempPath(), "starcloud-pack",
            "norm-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        var dir = Path.Combine(work, "x");
        Directory.CreateDirectory(dir);

        await Task.Run(() => ExtractAny(archivePath, dir));

        var entries = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Count();
        LauncherLog.Debug("pack",
            $"容器解包完成：{entries} 个文件，{sw.Elapsed.TotalSeconds:F1}s，工作目录 {work}");

        var zipPath = Path.Combine(work, "pack.zip");
        ZipFile.CreateFromDirectory(dir, zipPath, CompressionLevel.Optimal, false);
        sw.Stop();
        LauncherLog.Write("pack",
            $"容器归一化完成：pack.zip {new FileInfo(zipPath).Length / 1048576.0:F1} MB，"
            + $"共 {sw.Elapsed.TotalSeconds:F1}s（临时目录 {work}）");
        return (zipPath, work);
    }

    /// <summary>7z / tar / tar.gz / 单文件 gz 的解开（条目路径逐条校验，拒绝穿越）。</summary>
    private static void ExtractAny(string archivePath, string destDir)
    {
        var ext = Path.GetExtension(archivePath).ToLowerInvariant();
        switch (ext)
        {
            case ".7z":
                using (var fs = File.OpenRead(archivePath))
                using (var archive = SharpCompress.Archives.SevenZip.SevenZipArchive.Open(fs))
                    ExtractArchiveEntries(archive, destDir);
                break;

            case ".rar":
                using (var fs = File.OpenRead(archivePath))
                using (var archive = SharpCompress.Archives.Rar.RarArchive.Open(fs))
                    ExtractArchiveEntries(archive, destDir);
                break;

            case ".tar":
                using (var fs = File.OpenRead(archivePath))
                using (var archive = SharpCompress.Archives.Tar.TarArchive.Open(fs))
                    ExtractArchiveEntries(archive, destDir);
                break;

            case ".tgz":
                // TarArchive 要可 Seek 的流：GZipStream 不可 Seek，先落成 tar 临时文件再开
                var tarPath = Path.ChangeExtension(archivePath, ".tar.tmp");
                try
                {
                    using (var fs = File.OpenRead(archivePath))
                    using (var gz = new System.IO.Compression.GZipStream(fs, System.IO.Compression.CompressionMode.Decompress))
                    using (var outp = File.Create(tarPath))
                        gz.CopyTo(outp);
                    // 流要自己持有并释放：TarArchive 不负责关闭传进去的流，
                    // 漏掉会让临时 tar 文件一直占着、删不掉（实测导入后残留）。
                    using (var tarStream = File.OpenRead(tarPath))
                    using (var archive = SharpCompress.Archives.Tar.TarArchive.Open(tarStream))
                        ExtractArchiveEntries(archive, destDir);
                }
                finally
                {
                    try { File.Delete(tarPath); } catch { }
                }
                break;

            case ".gz":
            {
                // 单文件 gz：解出内容；若解出来是 tar（ustar 魔数）再解一层
                var outPath = Path.Combine(destDir, Path.GetFileNameWithoutExtension(archivePath));
                using (var fs = File.OpenRead(archivePath))
                using (var gz = new System.IO.Compression.GZipStream(fs, System.IO.Compression.CompressionMode.Decompress))
                using (var output = File.Create(outPath))
                    gz.CopyTo(output);
                if (IsTar(outPath))
                {
                    using var archive = SharpCompress.Archives.Tar.TarArchive.Open(File.OpenRead(outPath));
                    ExtractArchiveEntries(archive, destDir);
                    try { File.Delete(outPath); } catch { }
                }
                break;
            }
        }
    }

    private static void ExtractArchiveEntries(SharpCompress.Archives.IArchive archive, string destDir)
    {
        var fullDest = Path.GetFullPath(destDir);
        foreach (var entry in archive.Entries.Where(e => !e.IsDirectory))
        {
            // 条目键是作者可写的路径：resolve 后必须仍在目标目录内（防 zip-slip 的同款校验）
            var target = Path.GetFullPath(Path.Combine(destDir, entry.Key ?? ""));
            if (!target.StartsWith(fullDest, StringComparison.OrdinalIgnoreCase)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var entryStream = entry.OpenEntryStream();
            using var output = File.Create(target);
            entryStream.CopyTo(output);
        }
    }

    /// <summary>文件 offset 257 起是否为 ustar 魔数（tar 归档特征）。</summary>
    private static bool IsTar(string path)
    {
        using var fs = File.OpenRead(path);
        Span<byte> buf = stackalloc byte[262];
        var n = 0;
        while (n < buf.Length)
        {
            var read = fs.Read(buf[n..]);
            if (read == 0) break;
            n += read;
        }
        return n >= 262 && buf[257] == (byte)'u' && buf[258] == (byte)'s' && buf[259] == (byte)'t';
    }

    /// <summary>
    /// 外层多套了一层目录的包在安装前先重打成根级包——Modrinth / CurseForge 安装器只认根级入口文件。
    /// 根级包原样返回入参路径；否则返回临时包路径，由调用方负责删除。
    /// </summary>
    /// <summary>把嵌套包的内层归档抽到稳定临时目录，返回临时文件路径。</summary>
    private static string ExtractNestedEntry(string archivePath, string nestedEntry)
    {
        var dir = Path.Combine(Path.GetTempPath(), "starcloud-pack");
        Directory.CreateDirectory(dir);
        var target = Path.Combine(dir, $"{Guid.NewGuid():N}.zip");
        using var src = PackZip.Open(archivePath);
        var entry = src.Entries.FirstOrDefault(e =>
            string.Equals(e.FullName.Replace('\\', '/'), nestedEntry, StringComparison.Ordinal))
            ?? throw new FileNotFoundException("嵌套的内层归档不存在", nestedEntry);
        entry.ExtractToFile(target, overwrite: true);
        return target;
    }

    public static string FlattenIfNested(string archivePath, ModPackProbe probe)
    {
        // 外层只是壳、真包在里面的嵌套归档：先抽出内层（安装器读的是外层，找不到清单）
        if (!string.IsNullOrEmpty(probe.NestedEntry))
        {
            LauncherLog.Write("pack",
                $"嵌套归档：抽出内层 {probe.NestedEntry} 再拍平（外层 {Path.GetFileName(archivePath)}）");
            archivePath = ExtractNestedEntry(archivePath, probe.NestedEntry);
        }

        if (string.IsNullOrEmpty(probe.EntryRoot)) return archivePath;

        // 拍平 = 把 <root>/ 前缀下的条目重压成一个根级 zip：几百 MB 的包这里是第二次全量 IO，
        // 耗时/条目数/产物路径必须留痕（「导入慢」三段：归一化 / 拍平 / 解压）。
        var sw = System.Diagnostics.Stopwatch.StartNew();
        LauncherLog.Write("pack",
            $"拍平根目录开始：[{probe.EntryRoot}] → 根级包（源 {Path.GetFileName(archivePath)}）");
        var dir = Path.Combine(Path.GetTempPath(), "starcloud-pack");
        Directory.CreateDirectory(dir);
        var target = Path.Combine(dir, $"{Guid.NewGuid():N}.zip");
        var prefix = probe.EntryRoot + "/";
        var entries = 0;
        long entryBytes = 0;

        using (var src = PackZip.Open(archivePath))
        using (var file = File.Create(target))
        using (var dst = new ZipArchive(file, ZipArchiveMode.Create))
        {
            foreach (var entry in src.Entries)
            {
                var name = entry.FullName.Replace('\\', '/');
                if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                var rel = name[prefix.Length..];
                if (rel.Length == 0) continue;
                var copy = dst.CreateEntry(rel, CompressionLevel.Fastest);
                using var from = entry.Open();
                using var to = copy.Open();
                from.CopyTo(to);
                entries++;
                entryBytes += Math.Max(entry.Length, 0);
                LauncherLog.Trace("pack", $"拍平 {entries}：{rel}（{entry.Length} B）");
            }
        }
        sw.Stop();
        LauncherLog.Write("pack",
            $"拍平完成：{entries} 个条目 {entryBytes / 1048576.0:F1} MB，{sw.Elapsed.TotalSeconds:F1}s"
            + $" → {target}");
        return target;
    }
}

/// <summary>整合包内路径安全：拒绝穿越与非法段，保证落点始终在目标根目录内</summary>
public static class PackPathGuard
{
    private static readonly char[] HostInvalidFileNameChars = Path.GetInvalidFileNameChars();

    // 包内路径在所有平台遵循相同的 Windows 兼容规则，不能随解包主机变化。
    private static bool IsInvalidFileNameChar(char c) =>
        c < ' ' || "<>:\"/\\|?*".Contains(c) || Array.IndexOf(HostInvalidFileNameChars, c) >= 0;

    /// <summary>
    /// 规范化包内相对路径为 posix 形式；非法（绝对路径、盘符、含 ..）返回 null。
    /// sanitize = true 时把 Windows 非法字符替换成下划线而不是丢弃整条路径——
    /// 从 Linux 打的包经常带冒号、问号、星号，旧行为会静默少装文件。
    /// </summary>
    public static string? Normalize(string? relative, bool sanitize = false)
    {
        if (string.IsNullOrWhiteSpace(relative)) return null;
        var s = relative.Replace('\\', '/').Trim();
        if (s.Length == 0) return null;
        if (s.StartsWith('/')) return null;             // 绝对路径
        if (s.Length >= 2 && s[1] == ':') return null;  // 盘符

        var parts = new List<string>();
        foreach (var raw in s.Split('/'))
        {
            var seg = raw.Trim();
            if (seg.Length == 0 || seg == ".") continue;
            if (seg == "..") return null;
            if (!sanitize)
            {
                if (seg.Any(IsInvalidFileNameChar)) return null;
                parts.Add(seg);
                continue;
            }
            // 清洗模式：非法字符换成下划线，保留文件而不是整条跳过
            var cleaned = new System.Text.StringBuilder(seg.Length);
            foreach (var c in seg)
                cleaned.Append(IsInvalidFileNameChar(c) ? '_' : c);
            var name = cleaned.ToString().Trim().TrimEnd('.');
            if (name.Length == 0 || name == "." || name == "..") continue;
            parts.Add(name);
        }
        return parts.Count == 0 ? null : string.Join('/', parts);
    }

    /// <summary>把包内相对路径解析为根目录下的绝对路径；越界或非法返回 null</summary>
    public static string? Resolve(string root, string? relative, bool sanitize = false)
    {
        var norm = Normalize(relative, sanitize);
        if (norm is null) return null;
        var rootFull = Path.GetFullPath(root);
        var full = Path.GetFullPath(Path.Combine(rootFull, norm.Replace('/', Path.DirectorySeparatorChar)));
        var prefix = rootFull.EndsWith(Path.DirectorySeparatorChar)
            ? rootFull
            : rootFull + Path.DirectorySeparatorChar;
        return full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? full : null;
    }

    /// <summary>把任意名称压成安全的单段文件名；无有效字符时回退 fallback</summary>
    public static string SafeFileName(string? name, string fallback = "pack")
    {
        if (string.IsNullOrWhiteSpace(name)) return fallback;

        // 只取最后一段：远程接口或用户给的名字可能带路径，压成单段才不会越界
        var parts = name.Replace('\\', '/').Split('/');
        string? last = null;
        for (var i = parts.Length - 1; i >= 0; i--)
        {
            if (parts[i].Trim().Length == 0) continue;
            last = parts[i];
            break;
        }
        if (last is null) return fallback;

        var sb = new StringBuilder(last.Length);
        foreach (var c in last.Trim())
        {
            if (IsInvalidFileNameChar(c)) continue;
            sb.Append(c);
        }
        var s = sb.ToString().Trim().TrimEnd('.');
        return s.Length == 0 ? fallback : s;
    }
}
