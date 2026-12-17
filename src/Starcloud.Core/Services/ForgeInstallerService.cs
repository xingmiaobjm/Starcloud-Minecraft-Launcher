// Forge / NeoForge 支持：构建列表查询 + 官方安装器静默运行。
// 安装器分两代：新版（1.12.2 新构建 / 1.13+）跑 --installClient；
// 旧版（1.7.10 等老构建，GTNH 整合包全部命中）不认识 CLI 参数（issue #11），
// 读 install_profile.json 判格式后解包手工安装（InstallLegacyForge）。

using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using Starcloud.Core.Models;

namespace Starcloud.Core.Services;

/// <summary>加载器构建（Version 为原始构建号，Note 为推荐标记如 "推荐"/"最新稳定版"）</summary>
public sealed record LoaderBuild(string Version, string? Note = null, bool Stable = true);

public sealed class ForgeInstallerService
{
    private readonly DownloadService _downloader;
    private readonly JavaService _java;

    public ForgeInstallerService(DownloadService downloader, JavaService java)
    {
        _downloader = downloader;
        _java = java;
    }

    // ── 构建列表 ──

    /// <summary>Forge 构建列表：maven-metadata 全量构建（新→旧），promotions 提供"推荐/最新"标记</summary>
    public async Task<List<LoaderBuild>> ListForgeBuildsAsync(string mcVersion, CancellationToken ct = default)
    {
        var meta = await _downloader.GetStringAsync(
            "https://maven.minecraftforge.net/net/minecraftforge/forge/maven-metadata.xml", ct);
        var promosJson = await _downloader.GetStringAsync(
            "https://files.minecraftforge.net/net/minecraftforge/forge/promotions_slim.json", ct);

        var prefix = $"{mcVersion}-";
        var builds = new List<string>();
        foreach (var tag in SplitVersions(meta))
        {
            if (tag.StartsWith(prefix, StringComparison.Ordinal) && IsForgeBuildSuffix(tag[prefix.Length..]))
                builds.Add(tag);
        }
        // maven-metadata 顺序不保证按时间，按构建号数字排序（新→旧）
        builds.Sort((a, b) => CompareForgeBuilds(b[prefix.Length..], a[prefix.Length..]));

        string? recommended = null, latest = null;
        using (var doc = JsonDocument.Parse(promosJson))
        {
            var promos = doc.RootElement.GetProperty("promos");
            if (promos.TryGetProperty($"{mcVersion}-recommended", out var rec))
                recommended = rec.GetString();
            if (promos.TryGetProperty($"{mcVersion}-latest", out var lat))
                latest = lat.GetString();
        }

        return builds
            .Select(v => new LoaderBuild(v[prefix.Length..],
                v == $"{prefix}{recommended}" ? "推荐"
                : v == $"{prefix}{latest}" ? "最新" : null))
            .ToList();
    }

    /// <summary>
    /// Forge 构建号判定：现代形如 "47.4.5"（含点号），旧版形如 "10.13.4.1614-1.7.10" / "10.13.3.1401-1710ls"（带后缀）。
    /// 原先用 int.TryParse 判定，现代构建号必然解析失败，导致列表恒为空。
    /// </summary>
    private static bool IsForgeBuildSuffix(string s)
    {
        if (s.Length == 0 || !char.IsAsciiDigit(s[0])) return false;
        foreach (var c in s)
            if (!char.IsAsciiDigit(c) && !char.IsAsciiLetter(c) && c != '.' && c != '-') return false;
        return true;
    }

    /// <summary>Forge 构建号比较：忽略 "-" 后缀，逐段按数字比较，段数多者视为更新</summary>
    private static int CompareForgeBuilds(string x, string y)
    {
        static int[] Key(string v) =>
            v.Split('-')[0].Split('.').Select(p => int.TryParse(p, out var n) ? n : 0).ToArray();
        var xs = Key(x);
        var ys = Key(y);
        for (var i = 0; i < Math.Min(xs.Length, ys.Length); i++)
            if (xs[i] != ys[i]) return xs[i].CompareTo(ys[i]);
        return xs.Length.CompareTo(ys.Length);
    }

    /// <summary>从 maven-metadata.xml 提取 &lt;version&gt; 标签内容</summary>
    private static IEnumerable<string> SplitVersions(string xml)
    {
        const string open = "<version>", close = "</version>";
        var i = 0;
        while ((i = xml.IndexOf(open, i, StringComparison.Ordinal)) >= 0)
        {
            var start = i + open.Length;
            var end = xml.IndexOf(close, start, StringComparison.Ordinal);
            if (end < 0) yield break;
            yield return xml[start..end].Trim();
            i = end;
        }
    }

    /// <summary>
    /// NeoForge 构建列表（按 MC 版本前缀过滤，新→旧；不适配的版本返回空）。
    /// 1.20.1 的产物发布在 legacy 的 forge 构件下（版本号形如 1.20.1-47.1.106），其余在 neoforge 构件下。
    /// </summary>
    public async Task<List<LoaderBuild>> ListNeoForgeBuildsAsync(string mcVersion, CancellationToken ct = default)
    {
        var prefix = NeoForgePrefix(mcVersion);
        if (prefix is null) return [];

        var legacy = mcVersion == "1.20.1";
        var artifact = legacy ? "forge" : "neoforge";
        var json = await _downloader.GetStringAsync(
            $"https://maven.neoforged.net/api/maven/versions/releases/net/neoforged/{artifact}", ct);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        // API 返回格式兼容：字符串数组，或含 "versions" 数组的对象
        var items = root.ValueKind == JsonValueKind.Array
            ? root.EnumerateArray()
            : root.TryGetProperty("versions", out var arr) && arr.ValueKind == JsonValueKind.Array
                ? arr.EnumerateArray()
                : default;

        if (items.Equals(default)) return [];
        // 1.20.1 的构件版本号是 "1.20.1-47.1.106"，去掉 MC 前缀后才是安装器要的 47.1.106；
        // 其余版本（20.4.237 / 21.1.80 / 26.2.0.88）必须保留完整版本号，
        // 否则 NeoForgeInstallerUrl 会拼成 neoforge/80/... 这种 404 地址。
        var skip = legacy ? mcVersion.Length + 1 : 0;
        var all = items
            .Select(i => i.ValueKind == JsonValueKind.String ? i.GetString() : null)
            .OfType<string>()
            .Where(v => v.StartsWith(prefix, StringComparison.Ordinal))
            .Select(v => v[skip..])
            .OrderByDescending(NeoForgeOrderKey)
            .ToList();
        bool stableLabeled = false;
        return all
            .Select((v, i) =>
            {
                var isBeta = v.EndsWith("-beta", StringComparison.Ordinal);
                string? label;
                if (isBeta) label = "Beta";
                else if (!stableLabeled) { label = "最新稳定版"; stableLabeled = true; }
                else label = null;
                return new LoaderBuild(v, i == 0 && !isBeta ? "最新稳定版" : label);
            })
            .ToList();
    }

    /// <summary>
    /// NeoForge 版本号前缀：1.20.1 → "1.20.1-47.1."（legacy forge 构件）；
    /// 1.x[.y] → "x.y."（如 1.20.4 → "20.4."、1.21 → "21.0."）；
    /// 新命名（如 26.2）→ "26.2."（NeoForge 2026 起直接以 MC 版本为构件版本前缀，形如 26.2.0.57）。
    /// </summary>
    private static string? NeoForgePrefix(string mcVersion)
    {
        if (mcVersion == "1.20.1") return "1.20.1-47.1.";
        var seg = mcVersion.StartsWith("1.", StringComparison.Ordinal) ? mcVersion[2..] : mcVersion;

        var parts = seg.Split('.');
        if (parts.Length is < 2 or > 3) return null;
        if (!int.TryParse(parts[0], out _) || !int.TryParse(parts[1], out _)) return null;
        if (parts.Length == 3 && !int.TryParse(parts[2], out _)) return null;
        return $"{seg}.";
    }

    private static (long Major, long Minor, long Patch) NeoForgeOrderKey(string v)
    {
        var parts = v.Split('.');
        static long P(string[] a, int i) => i < a.Length && long.TryParse(a[i], out var n) ? n : 0;
        // 支持四段号（26.2.0.57）：第 3、4 段折叠进 patch 位参与排序
        return (P(parts, 0), P(parts, 1), P(parts, 2) * 1_000_000 + P(parts, 3));
    }

    // ── 安装器直链 ──

    /// <summary>
    /// Forge 安装器直链。build 可能是纯版本号（14.23.5.2860），也可能已经带了 MC 前缀
    /// （1.7.10-10.13.4.1614 —— 整合包/手填最常见的形式）。不剥离就会拼成
    /// .../{mc}-{mc}-{build}/... 直接 404（GTNH / lwjgl3ify 实例实测踩过，见 issue #6）。
    /// </summary>
    public static string ForgeInstallerUrl(string mcVersion, string build)
    {
        var ver = build.StartsWith($"{mcVersion}-", StringComparison.Ordinal)
            ? build[(mcVersion.Length + 1)..] : build;
        return $"https://maven.minecraftforge.net/net/minecraftforge/forge/{mcVersion}-{ver}/forge-{mcVersion}-{ver}-installer.jar";
    }

    /// <summary>
    /// NeoForge 安装器直链。1.20.1 产物在 legacy 的 forge 构件下（版本号形如 1.20.1-47.1.106），
    /// 其余在 neoforge 构件下；build 若带 MC 前缀会自动剥离。
    /// </summary>
    public static string NeoForgeInstallerUrl(string mcVersion, string build)
    {
        var ver = build.StartsWith($"{mcVersion}-", StringComparison.Ordinal)
            ? build[(mcVersion.Length + 1)..] : build;
        return mcVersion == "1.20.1"
            ? $"https://maven.neoforged.net/releases/net/neoforged/forge/{mcVersion}-{ver}/forge-{mcVersion}-{ver}-installer.jar"
            : $"https://maven.neoforged.net/releases/net/neoforged/neoforge/{ver}/neoforge-{ver}-installer.jar";
    }

    /// <summary>
    /// Cleanroom 安装器直链（GTO 等整合包用的特殊启动链，1.12.2 上的 Forge 替代）。
    /// Cleanroom 也提供 Forge 风格的 installer.jar，可用 --installClient 静默安装；
    /// 版本号形如 0.4.1-alpha，全部版本见其 maven 的 maven-metadata.xml。
    /// </summary>
    public static string CleanroomInstallerUrl(string cleanroomVersion) =>
        "https://repo.cleanroommc.com/releases/com/cleanroommc/cleanroom/"
        + $"{cleanroomVersion}/cleanroom-{cleanroomVersion}-installer.jar";

    // ── 静默安装 ──

    /// <summary>
    /// Forge 安装器的候选坐标：先用常规两段式，再用旧版的三段式（末尾重复 MC 版本）。
    /// <para>Forge 的 maven 坐标在不同年代有两种命名，且**同一大版本内也不统一**
    /// （实测 1.8.9 只认三段、1.8 只认两段、1.7.10 只认三段）——猜不可靠，必须按序探测。</para>
    /// <para>传入的 url 若已是 NeoForge 或非 forge 构件的地址，原样返回不追加候选。</para>
    /// </summary>
    public static List<string> ForgeInstallerUrlCandidates(string installerUrl, string mcVersion)
    {
        var result = new List<string> { installerUrl };
        // 只在 forge 构件路径上追加三段式候选（NeoForge 有自己的命名规则）
        const string marker = "/net/minecraftforge/forge/";
        var at = installerUrl.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (at < 0) return result;

        var head = installerUrl[..(at + marker.Length)];
        var tail = installerUrl[(at + marker.Length)..];       // {coord}/forge-{coord}-installer.jar
        var slash = tail.IndexOf('/');
        if (slash <= 0) return result;
        var coord = tail[..slash];
        if (coord.EndsWith($"-{mcVersion}", StringComparison.OrdinalIgnoreCase)) return result;  // 已是三段

        var legacyCoord = $"{coord}-{mcVersion}";
        result.Add($"{head}{legacyCoord}/forge-{legacyCoord}-installer.jar");
        return result;
    }

    /// <summary>
    /// 下载官方安装器并以 --installClient 静默安装。
    /// 前置：原版版本 JSON 已存在于游戏目录；requiredJavaMajor 来自版本 JSON 的 javaVersion。
    /// </summary>
    /// <summary>
    /// 下载官方安装器并以 --installClient 静默安装；返回安装出的版本目录名（推断不出时 null）。
    /// <para>前置：原版版本 JSON 已存在于游戏目录；requiredJavaMajor 来自版本 JSON 的 javaVersion。</para>
    /// <para>返回值很关键：Cleanroom 这类安装器的版本目录命名无法从 URL 推断，
    /// 只能靠"安装前后对比 versions 目录"确定，调用方要用它接后续的启动/骨架写入。</para>
    /// </summary>
    public async Task<string?> InstallViaInstallerAsync(
        string installerUrl, string mcVersion, int requiredJavaMajor,
        LauncherSettings settings, IProgress<BatchProgress>? progress, CancellationToken ct = default)
    {
        // 安装前的版本目录快照：装完对比出新增的那个，就能拿到真实 id
        var versionsDir = Path.Combine(settings.DotMinecraft, "versions");
        var before = SnapshotVersions(versionsDir);

        // 2. 下载安装器。旧版 Forge 的 maven 坐标有两种写法（两段 / 三段且末尾重复 MC 版本），
        // 具体用哪种取决于该构建发布时的命名，没有可靠规律可循（实测 1.8.9 要三段、1.8 要两段），
        // 所以按候选顺序试，第一个能下到的就用。
        var tempDir = Path.Combine(Path.GetTempPath(), "starcloud-installer");
        Directory.CreateDirectory(tempDir);
        var name = Path.GetFileName(new Uri(installerUrl).LocalPath);
        var installerPath = Path.Combine(tempDir, name);
        var reporter = progress as ITaskStepReporter;
        var loaderLabel = installerUrl.Contains("neoforge", StringComparison.OrdinalIgnoreCase) ? "NeoForge" : "Forge";
        var downloadStage = $"下载 {loaderLabel} 安装器";
        reporter?.StartStep(downloadStage);
        Report(progress, $"下载 {name}…");

        var candidates = ForgeInstallerUrlCandidates(installerUrl, mcVersion);
        Exception? lastDownloadError = null;
        var downloaded = false;
        foreach (var url in candidates)
        {
            try
            {
                await _downloader.DownloadFileAsync(url, installerPath, null,
                    settings.DownloadMaxRetries, ct);
                downloaded = true;
                if (!string.Equals(url, installerUrl, StringComparison.OrdinalIgnoreCase))
                    LauncherLog.Write("forge", $"安装器改用备选坐标下载成功：{url}");
                break;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                lastDownloadError = ex;
                LauncherLog.Write("forge", $"安装器下载失败（换下一种坐标）：{url} → {ex.Message}");
                try { if (File.Exists(installerPath)) File.Delete(installerPath); } catch { }
            }
        }
        if (!downloaded)
            throw new InvalidOperationException(
                $"下载 Forge 安装器失败：{lastDownloadError?.Message ?? "所有候选地址都不可用"}"
                + $"（已尝试 {candidates.Count} 种坐标）", lastDownloadError);
        reporter?.CompleteStep(downloadStage);

        // 2.5 分格式：新版安装器（1.12.2 新构建 / 1.13+）认识 --installClient；
        // 旧版安装器（1.7.10 这类 2016 年产物，GTNH 整合包全部命中）只有 install+versionInfo
        // 两个字段，跑 --installClient 直接抛 joptsimple.UnrecognizedOptionException
        //（issue #11）。旧版走解包手工安装，HMCL 的 LegacyForgeInstallTask 同思路。
        var analyzeStage = $"分析 {loaderLabel} 安装包";
        reporter?.StartStep(analyzeStage);
        var legacy = TryReadLegacyForgeProfile(installerPath);
        if (legacy is { } profile)
        {
            reporter?.CompleteStep(analyzeStage);
            return InstallLegacyForge(installerPath, profile, settings, progress);
        }

        // 1.12.2 的 spec:0 安装器：没有 processors，version.json + 内嵌 maven 目录，
        // 直接解包即可，不需要 Java，也不依赖官方安装器的 --installClient 行为。
        var spec0 = TryReadSpec0ForgeProfile(installerPath);
        reporter?.CompleteStep(analyzeStage);
        if (spec0 is not null)
            return await InstallSpec0ForgeAsync(installerPath, spec0, settings, progress, ct);

        // 1. 确定可用的 Java（不满足则自动下载 Adoptium 运行时）——旧版手工安装不需要 Java
        var javaStage = $"准备 Java {requiredJavaMajor} 运行时";
        reporter?.StartStep(javaStage);
        var javaExe = await EnsureJavaAsync(requiredJavaMajor, progress, ct);
        reporter?.CompleteStep(javaStage);

        // Forge 官方安装器会先读游戏目录里的 launcher_profiles.json，缺了就直接报
        // “There is no minecraft launcher profile...” 并退出码 1。PCL/HMCL 都在跑安装器前
        // 自动补这个文件；这里保持一致（只缺时才建，不覆盖用户已有的配置）。
        EnsureLauncherProfiles(settings.DotMinecraft);

        // 3. 运行官方安装器（--installClient 会写入 versions/<id>-forge-<build> 并补齐库文件）
        var installerStage = $"运行 {loaderLabel} 官方安装器";
        reporter?.StartStep(installerStage);
        Report(progress, "正在运行官方安装器（可能需要数分钟）…");
        var psi = new ProcessStartInfo
        {
            FileName = javaExe,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = tempDir,
        };
        psi.ArgumentList.Add("-jar");
        psi.ArgumentList.Add(installerPath);
        psi.ArgumentList.Add("--installClient");
        psi.ArgumentList.Add(settings.DotMinecraft);

        // 安装失败时要清掉的版本目录：官方安装器半途失败会留下残缺的 versions/<id>，
        // 留着会变成一个「装了但启动就崩」的坏版本（PCL 的 McInstallFailedClearFolder 同思路）。
        var targetVersionId = GuessForgeVersionId(mcVersion, installerUrl);
        var targetVersionDir = string.IsNullOrEmpty(targetVersionId)
            ? null
            : Path.Combine(settings.DotMinecraft, "versions", targetVersionId);

        using var p = Process.Start(psi) ?? throw new InvalidOperationException("无法启动 Java 进程");
        var stdErrTask = p.StandardError.ReadToEndAsync(ct);
        string? lastLine = null;
        // 安装器最后几行里会打印 "true" 表示成功（PCL 靠这个判定而不是 exit code：
        // 官方安装器在部分路径下 exit code 不可靠）
        var successMarker = false;
        var outputReportedSuccess = false;
        var recentLines = new Queue<string>();
        var logTask = Task.Run(async () =>
        {
            while (await p.StandardOutput.ReadLineAsync(ct) is { } line)
            {
                if (line.Length == 0) continue;
                lastLine = line;
                recentLines.Enqueue(line);
                while (recentLines.Count > 8) recentLines.Dequeue();
                var trimmed = line.Trim();
                if (trimmed.Equals("true", StringComparison.OrdinalIgnoreCase)) successMarker = true;
                if (trimmed.Contains("You can delete this installer file now", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.Contains("Successfully installed", StringComparison.OrdinalIgnoreCase))
                    outputReportedSuccess = true;
                var stage = DescribeInstallStage(line);
                Report(progress, stage);
                if (TryParsePercent(stage, out var percent))
                    reporter?.UpdateStepProgress(percent / 100.0);
            }
        }, ct);
        await p.WaitForExitAsync(ct);
        try { await logTask; } catch (OperationCanceledException) { }

        // 以"安装后新增的版本目录"为准；推断值只作为兜底
        var after = SnapshotVersions(versionsDir);
        var created = after.FirstOrDefault(id => !before.Contains(id));
        var targetJson = targetVersionDir is not null && targetVersionId is not null
            ? Path.Combine(targetVersionDir, targetVersionId + ".json")
            : null;
        var versionWritten = !string.IsNullOrEmpty(created) || (targetJson is not null && File.Exists(targetJson));
        if (!IsInstallerSuccess(p.ExitCode, successMarker, versionWritten, outputReportedSuccess))
        {
            var err = await stdErrTask;
            // 失败清理：把半成品的版本目录删掉，别留一个坏版本在列表里
            if (targetVersionDir is not null && Directory.Exists(targetVersionDir))
            {
                try { Directory.Delete(targetVersionDir, recursive: true); } catch { /* 清理失败不影响报错 */ }
            }
            var detail = err.Length > 0 ? err : lastLine;
            throw new InvalidOperationException(
                $"安装器执行失败（exit {p.ExitCode}）：{detail}");
        }
        Report(progress, $"安装器执行完成（{mcVersion}）");
        reporter?.CompleteStep(installerStage);
        // 原版只在列表里隐藏、不删文件：Forge 版本启动仍可能引用它的 JSON 与 client jar。
        // 列表里只留 Forge 版本，用户不会再误选原版。
        VersionVisibility.MarkDependency(settings.DotMinecraft, mcVersion);

        if (!string.IsNullOrEmpty(created))
        {
            LauncherLog.Write("forge", $"安装器生成了版本目录：{created}");
            return created;
        }
        return string.IsNullOrEmpty(targetVersionId) ? null : targetVersionId;
    }

    /// <summary>
    /// 官方安装器是否成功：明确打印 true 视为成功（部分路径 exit code 不可靠）；
    /// exit 0 时，只要写出了版本目录/JSON 或输出报告成功也算成功。
    /// </summary>
    internal static bool IsInstallerSuccess(int exitCode, bool successMarker, bool versionWritten, bool outputReportedSuccess)
        => successMarker || (exitCode == 0 && (versionWritten || outputReportedSuccess));

    private static HashSet<string> SnapshotVersions(string versionsDir)
    {
        try
        {
            return Directory.Exists(versionsDir)
                ? Directory.EnumerateDirectories(versionsDir)
                    .Select(Path.GetFileName)
                    .Where(n => !string.IsNullOrEmpty(n))
                    .Select(n => n!)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase)
                : [];
        }
        catch
        {
            return [];
        }
    }

    // ── 旧版安装器（issue #11：1.7.10 等老构建不认识 --installClient） ──

    /// <summary>旧版 install_profile.json 的关键字段（top keys 只有 install + versionInfo）。</summary>
    internal sealed record LegacyForgeProfile(
        string FilePath,      // 内嵌 universal jar 在安装器里的名字（install.filePath）
        string MavenCoord,    // maven 坐标（install.path，决定 universal 落到 libraries 的哪一格）
        string Minecraft,     // install.minecraft（父版本）
        string VersionId);    // versionInfo.id（版本目录名）

    /// <summary>
    /// 读取安装器里的 install_profile.json，判断是不是旧版格式。
    /// <para>新版（1.12.2 新构建 / 1.13+）带 <c>processors</c>，versionInfo 是 jar 内的 json 路径；
    /// 旧版的 versionInfo 是**内嵌对象**，且没有 processors —— 这是两种格式最稳的分界。
    /// 读不出来（文件损坏 / 不是 forge 安装器）返回 null，按新版走。</para>
    /// </summary>
    internal static LegacyForgeProfile? TryReadLegacyForgeProfile(string installerPath)
    {
        try
        {
            using var zip = ZipFile.OpenRead(installerPath);
            var entry = zip.Entries.FirstOrDefault(e =>
                e.FullName.Replace('\\', '/').Equals("install_profile.json", StringComparison.OrdinalIgnoreCase));
            if (entry is null) return null;
            using var stream = entry.Open();
            using var doc = JsonDocument.Parse(stream);
            var root = doc.RootElement;
            if (!root.TryGetProperty("versionInfo", out var versionInfo) ||
                versionInfo.ValueKind != JsonValueKind.Object) return null;   // 新版是字符串路径
            if (root.TryGetProperty("processors", out _)) return null;        // 新版有处理器清单

            var install = root.GetProperty("install");
            var versionId = versionInfo.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
            var filePath = install.TryGetProperty("filePath", out var fpEl) ? fpEl.GetString() : null;
            var coord = install.TryGetProperty("path", out var pathEl) ? pathEl.GetString() : null;
            if (string.IsNullOrEmpty(versionId) || string.IsNullOrEmpty(filePath) || string.IsNullOrEmpty(coord))
            {
                LauncherLog.Write("forge", "install_profile.json 缺少 install.filePath / install.path / versionInfo.id，按新版安装器处理");
                return null;
            }
            var mc = install.TryGetProperty("minecraft", out var mcEl) ? mcEl.GetString() : null;
            return new LegacyForgeProfile(filePath!, coord!, mc ?? "", versionId!);
        }
        catch (Exception ex)
        {
            // 读不出 profile：不拦，按新版安装器走（跑一次 --installClient 自然给出真实错误）
            LauncherLog.Write("forge", $"读取 install_profile.json 失败（按新版安装器处理）：{ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// 旧版安装器手工安装（HMCL LegacyForgeInstallTask 同思路）：
    /// ① 内嵌 universal jar 按 maven 坐标落进 libraries；
    /// ② versionInfo 原样写成 versions/&lt;id&gt;/&lt;id&gt;.json（缺 inheritsFrom 时补上，
    ///    本启动器的多层合并靠它指向原版）。
    /// 不需要 Java、不需要 launcher_profiles.json；库文件的补齐交给启动前置（LaunchPreflightService）。
    /// </summary>
    private string InstallLegacyForge(
        string installerPath, LegacyForgeProfile profile,
        LauncherSettings settings, IProgress<BatchProgress>? progress)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var versionId = profile.VersionId;
        var versionDir = Path.Combine(settings.DotMinecraft, "versions", versionId);
        var reporter = progress as ITaskStepReporter;
        const string legacyStage = "解包安装 Forge";
        reporter?.StartStep(legacyStage);
        Report(progress, "旧版 Forge 安装器：解包安装（无需运行安装程序）…");
        LauncherLog.Write("forge",
            $"旧版安装器（install_profile 无 processors）：解包安装 {versionId}"
            + $"（universal {profile.FilePath} → {profile.MavenCoord}）");

        try
        {
            Directory.CreateDirectory(versionDir);

            // ① universal jar → libraries/&lt;group 路径&gt;/&lt;artifact&gt;/&lt;version&gt;/&lt;filePath&gt;
            var libPath = MavenArtifactPath(settings.DotMinecraft, profile.MavenCoord, profile.FilePath);
            using (var zip = ZipFile.OpenRead(installerPath))
            {
                var entry = zip.Entries.FirstOrDefault(e =>
                                e.FullName.Replace('\\', '/').Equals(profile.FilePath, StringComparison.OrdinalIgnoreCase))
                            ?? zip.Entries.FirstOrDefault(e =>
                                e.FullName.Replace('\\', '/').EndsWith("/" + profile.FilePath, StringComparison.OrdinalIgnoreCase))
                            ?? throw new InvalidOperationException($"旧版安装器里找不到 {profile.FilePath}");
                Directory.CreateDirectory(Path.GetDirectoryName(libPath)!);
                entry.ExtractToFile(libPath, overwrite: true);
            }
            LauncherLog.Write("forge", $"universal jar 已落库：{libPath}");

            // ② versionInfo → 版本 JSON。原样保留字段（minecraftArguments / libraries 都在里面），
            //    只在缺 inheritsFrom 时补一层（1.6 以前的 profile 没有这个字段）。
            using (var zip = ZipFile.OpenRead(installerPath))
            {
                var entry = zip.Entries.FirstOrDefault(e =>
                    e.FullName.Replace('\\', '/').Equals("install_profile.json", StringComparison.OrdinalIgnoreCase))!;
                using var stream = entry.Open();
                using var rawDoc = JsonDocument.Parse(stream);
                var node = System.Text.Json.Nodes.JsonNode.Parse(rawDoc.RootElement.GetRawText())!;
                var versionInfo = node["versionInfo"]!;
                if (versionInfo["inheritsFrom"] is null && profile.Minecraft.Length > 0)
                    versionInfo["inheritsFrom"] = profile.Minecraft;
                if (versionInfo["id"] is null)
                    versionInfo["id"] = versionId;
                var jsonPath = Path.Combine(versionDir, $"{versionId}.json");
                File.WriteAllText(jsonPath, versionInfo.ToJsonString(
                    new System.Text.Json.JsonSerializerOptions
                    {
                        WriteIndented = true,
                        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
                    }));
                LauncherLog.Write("forge", $"版本 JSON 已写入：{jsonPath}");
            }
        }
        catch (Exception ex)
        {
            // 半成品清理：版本目录里有 json 有 jar 才会被列表扫到，残缺的留着就是坏版本
            try { if (Directory.Exists(versionDir)) Directory.Delete(versionDir, recursive: true); } catch { }
            throw new InvalidOperationException($"旧版 Forge 安装器解包安装失败：{ex.Message}", ex);
        }

        sw.Stop();
        reporter?.CompleteStep(legacyStage);
        Report(progress, $"Forge {versionId} 安装完成");
        LauncherLog.Write("forge", $"旧版 Forge 安装完成：{versionId}，共 {sw.Elapsed.TotalSeconds:F1}s");
        // 原版只在列表里隐藏、不删文件（同新版路径的收尾）
        if (profile.Minecraft.Length > 0)
            VersionVisibility.MarkDependency(settings.DotMinecraft, profile.Minecraft);
        return versionId;
    }

    // ── 1.12.2 spec:0 安装器（version.json + 内嵌 maven，无 processors） ──

    internal sealed record Spec0ForgeProfile(
        string VersionId, string Minecraft, string VersionJsonPath, IReadOnlyList<Library> Libraries);

    /// <summary>
    /// 读取 spec:0 安装器：有 json 字符串路径、有 version/minecraft、没有 processors/versionInfo。
    /// </summary>
    internal static Spec0ForgeProfile? TryReadSpec0ForgeProfile(string installerPath)
    {
        try
        {
            using var zip = ZipFile.OpenRead(installerPath);
            var entry = zip.Entries.FirstOrDefault(e =>
                e.FullName.Replace('\\', '/').Equals("install_profile.json", StringComparison.OrdinalIgnoreCase));
            if (entry is null) return null;

            JsonDocument doc;
            using (var stream = entry.Open())
                doc = JsonDocument.Parse(stream);
            using (doc)
            {
                var root = doc.RootElement;
                if (root.TryGetProperty("versionInfo", out _)) return null;
                if (root.TryGetProperty("processors", out var processors) &&
                    processors.ValueKind == JsonValueKind.Array && processors.GetArrayLength() > 0)
                    return null;
                if (root.TryGetProperty("spec", out var spec) &&
                    spec.ValueKind == JsonValueKind.Number && spec.GetInt32() != 0)
                    return null;

                var jsonPath = root.TryGetProperty("json", out var jsonEl) && jsonEl.ValueKind == JsonValueKind.String
                    ? NormalizeInstallerPath(jsonEl.GetString()) : null;
                if (jsonPath is null) return null;

                var versionJsonEntry = zip.Entries.FirstOrDefault(e =>
                    NormalizeInstallerPath(e.FullName).Equals(jsonPath, StringComparison.OrdinalIgnoreCase));
                if (versionJsonEntry is null) return null;

                MinecraftVersion? version;
                using (var stream = versionJsonEntry.Open())
                    version = JsonSerializer.Deserialize<MinecraftVersion>(stream, SettingsJson.Options);
                if (version is null) return null;

                var versionId = root.TryGetProperty("version", out var versionEl) && versionEl.ValueKind == JsonValueKind.String
                    ? versionEl.GetString() : version.Id;
                var minecraft = root.TryGetProperty("minecraft", out var mcEl) && mcEl.ValueKind == JsonValueKind.String
                    ? mcEl.GetString() : version.InheritsFrom;
                if (string.IsNullOrWhiteSpace(versionId) || string.IsNullOrWhiteSpace(minecraft)) return null;

                var libraries = root.TryGetProperty("libraries", out var libs) && libs.ValueKind == JsonValueKind.Array
                    ? libs.Deserialize<List<Library>>(SettingsJson.Options) ?? []
                    : [];
                return new Spec0ForgeProfile(versionId!, minecraft!, jsonPath, libraries);
            }
        }
        catch (Exception ex)
        {
            LauncherLog.Write("forge", $"读取 spec:0 install_profile 失败：{ex.Message}");
            return null;
        }
    }

    private async Task<string> InstallSpec0ForgeAsync(
        string installerPath, Spec0ForgeProfile profile,
        LauncherSettings settings, IProgress<BatchProgress>? progress, CancellationToken ct)
    {
        var dotMc = settings.DotMinecraft;
        var versionDir = Path.Combine(dotMc, "versions", profile.VersionId);
        var jsonTarget = Path.Combine(versionDir, profile.VersionId + ".json");
        var librariesRoot = Path.Combine(dotMc, "libraries");
        Directory.CreateDirectory(versionDir);
        var reporter = progress as ITaskStepReporter;
        const string unpackStage = "解包 Forge 版本与支持库";
        const string depsStage = "下载 Forge 依赖库";
        reporter?.StartStep(unpackStage);
        Report(progress, "Forge 1.12.2 安装器：解包版本 JSON 与内嵌库…");

        try
        {
            using var zip = ZipFile.OpenRead(installerPath);
            var versionJsonEntry = zip.Entries.FirstOrDefault(e =>
                NormalizeInstallerPath(e.FullName).Equals(profile.VersionJsonPath, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException($"安装器里找不到 {profile.VersionJsonPath}");
            versionJsonEntry.ExtractToFile(jsonTarget, overwrite: true);

            // installer 里的 maven/ 就是需要落到 libraries/ 的完整仓库路径。
            foreach (var entry in zip.Entries)
            {
                var normalized = NormalizeInstallerPath(entry.FullName);
                if (!normalized.StartsWith("maven/", StringComparison.OrdinalIgnoreCase)) continue;
                if (normalized.EndsWith('/')) continue;
                var relative = normalized["maven/".Length..];
                var destination = Path.GetFullPath(Path.Combine(librariesRoot,
                    relative.Replace('/', Path.DirectorySeparatorChar)));
                var rootWithSep = Path.GetFullPath(librariesRoot).TrimEnd(Path.DirectorySeparatorChar)
                    + Path.DirectorySeparatorChar;
                if (!destination.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                entry.ExtractToFile(destination, overwrite: true);
            }

            var versionJson = await File.ReadAllTextAsync(jsonTarget, ct);
            var version = JsonSerializer.Deserialize<MinecraftVersion>(versionJson, SettingsJson.Options)
                          ?? throw new InvalidOperationException($"版本 JSON 解析失败：{jsonTarget}");

            // profile 里的 mcp_config + version.json 里有 URL 的库；Forge universal 的 URL 为空，
            // 已经由上面的 maven/ 复制落库。
            var libraries = profile.Libraries.Concat(version.Libraries);
            var files = new List<(string Url, string Dest, string? Sha1, long Size)>();
            foreach (var lib in libraries)
            {
                var artifact = MavenArtifacts.Resolve(lib);
                if (artifact is not { Url.Length: > 0 } ||
                    string.IsNullOrWhiteSpace(artifact.Path)) continue;
                var dest = Path.Combine(librariesRoot,
                    artifact.Path.Replace('/', Path.DirectorySeparatorChar));
                files.Add((artifact.Url, dest, artifact.Sha1, artifact.Size));
            }

            files = files.DistinctBy(f => f.Dest, PlatformInfo.PathComparer).ToList();
            reporter?.CompleteStep(unpackStage);
            if (files.Count > 0)
            {
                reporter?.StartStep(depsStage);
                Report(progress, "下载 Forge 依赖库…");
                await _downloader.DownloadBatchAsync(files, depsStage,
                    settings.DownloadConcurrency, settings.DownloadMaxRetries, progress, ct);
                reporter?.CompleteStep(depsStage);
            }

            Report(progress, $"Forge {profile.VersionId} 安装完成");
            LauncherLog.Write("forge",
                $"spec:0 安装器解包完成：{profile.VersionId}（{files.Count} 个额外库）");
            if (profile.Minecraft.Length > 0)
                VersionVisibility.MarkDependency(dotMc, profile.Minecraft);
            return profile.VersionId;
        }
        catch (Exception ex)
        {
            try { if (Directory.Exists(versionDir)) Directory.Delete(versionDir, recursive: true); } catch { }
            throw new InvalidOperationException($"Forge 1.12.2 解包安装失败：{ex.Message}", ex);
        }
    }

    private static string NormalizeInstallerPath(string? path) =>
        (path ?? "").Replace('\\', '/').TrimStart('/');

    /// <summary>maven 坐标 → 游戏目录 libraries 下的实际路径（group 点分层级）。</summary>
    internal static string MavenArtifactPath(string dotMinecraft, string coord, string fileName)
    {
        var parts = coord.Split(':');
        if (parts.Length < 3)
            throw new InvalidOperationException($"maven 坐标不合法：{coord}");
        var group = parts[0].Replace('.', Path.DirectorySeparatorChar);
        return Path.Combine(dotMinecraft, "libraries", group, parts[1], parts[2], fileName);
    }

    /// <summary>
    /// 把安装器的原始输出翻译成阶段提示 + 百分比。
    /// <para>参照 PCL 的 ForgelikeInjectorLine：官方安装器输出的是
    /// 「Extracting json」「Building Processors」「Remapping jar... 50%」这类英文行，
    /// 直接甩给用户看等于没有进度。这里映射成「正在合并映射（50%）」这种。</para>
    /// </summary>
    internal static string DescribeInstallStage(string line)
    {
        var text = line.Trim();
        // 已经是百分比行（Remapping jar... 50%）：保留原样但换个说法
        if (text.StartsWith("Remapping jar", StringComparison.OrdinalIgnoreCase))
            return $"正在重映射最终 jar（{ExtractPercent(text)}）";
        if (text.Contains("Extracting json", StringComparison.OrdinalIgnoreCase))
            return "正在解压版本信息…";
        if (text.Contains("Downloading libraries", StringComparison.OrdinalIgnoreCase))
            return "正在下载依赖库…";
        if (text.Contains("Building Processors", StringComparison.OrdinalIgnoreCase))
            return "正在构建处理器…";
        if (text.Contains("DOWNLOAD_MOJMAPS", StringComparison.OrdinalIgnoreCase))
            return "正在下载官方映射…";
        if (text.Contains("MERGE_MAPPING", StringComparison.OrdinalIgnoreCase))
            return "正在合并映射…";
        if (text.Contains("Splitting:", StringComparison.OrdinalIgnoreCase))
            return "正在拆分映射…";
        if (text.Contains("Parameter Annotations", StringComparison.OrdinalIgnoreCase))
            return "正在处理参数注解…";
        if (text.Contains("Processing Complete", StringComparison.OrdinalIgnoreCase))
            return "处理完成，正在收尾…";
        if (text.Contains("Sorting", StringComparison.OrdinalIgnoreCase))
            return "正在排序库文件…";
        if (text.Contains("Injecting profile", StringComparison.OrdinalIgnoreCase))
            return "正在写入版本配置…";
        if (text.Contains("File exists", StringComparison.OrdinalIgnoreCase))
            return "校验已有文件…";
        // 其它行原样透传（错误信息等）
        return text;
    }

    /// <summary>从「Remapping jar... 50%」这类行里取出百分比。</summary>
    private static string ExtractPercent(string text)
    {
        var idx = text.LastIndexOf('%');
        if (idx <= 0) return "";
        var start = idx;
        while (start > 0 && char.IsDigit(text[start - 1])) start--;
        return text[start..(idx + 1)];
    }

    /// <summary>从阶段文本里解析百分比数值（0~100）；解析不到返回 false。</summary>
    internal static bool TryParsePercent(string text, out double percent)
    {
        percent = 0;
        var raw = ExtractPercent(text);
        if (raw.Length < 2) return false;
        return double.TryParse(raw[..^1], out percent) && percent is >= 0 and <= 100;
    }

    /// <summary>
    /// 猜安装器会写入的版本目录名（如 1.20.1-forge-47.2.0）。
    /// 猜不到就返回空（失败时不清理，但不影响主流程）。
    /// </summary>
    private static string GuessForgeVersionId(string mcVersion, string installerUrl)
    {
        // 安装器文件名通常是 forge-1.20.1-47.2.0-installer.jar / neoforge-…-installer.jar
        var file = Path.GetFileNameWithoutExtension(new Uri(installerUrl).LocalPath);
        foreach (var marker in new[] { "-installer", "installer" })
        {
            var i = file.LastIndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (i <= 0) continue;
            var stem = file[..i].Trim('-', '_');
            // Cleanroom：cleanroom-0.4.1-alpha → 版本目录名与 Forge 不同（不含 MC 版本前缀），
            // 交给安装后扫目录确定，这里不猜，避免猜错导致误删别人的版本目录
            if (stem.StartsWith("cleanroom-", StringComparison.OrdinalIgnoreCase)) return "";
            // stem 形如 forge-1.20.1-47.2.0 → 去掉 loader 前缀
            foreach (var prefix in new[] { "forge-", "neoforge-", "quilt-", "fabric-" })
            {
                if (stem.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    stem = stem[prefix.Length..];
                    break;
                }
            }
            if (stem.Length > 0) return $"{mcVersion}-{stem}";
        }
        return "";
    }

    /// <summary>
    /// 确保游戏目录里有官方启动器格式的 launcher_profiles.json（Forge/NeoForge 安装器的前置条件）。
    /// 已存在时不动；返回是否新建。内容用最小合法结构，官方启动器读得懂、空 profiles 也不影响启动。
    /// </summary>
    public static bool EnsureLauncherProfiles(string dotMinecraft)
    {
        var path = Path.Combine(dotMinecraft, "launcher_profiles.json");
        if (File.Exists(path)) return false;
        Directory.CreateDirectory(dotMinecraft);
        const string json = """
            {
              "profiles": {},
              "settings": {
                "enableSnapshots": false,
                "keepLauncherOpen": false,
                "showGameLog": false,
                "soundOn": false
              },
              "version": 3
            }
            """;
        // Forge 用 Gson 解析：带 BOM 会解析失败，必须 UTF-8 无 BOM
        File.WriteAllText(path, json, new System.Text.UTF8Encoding(false));
        LauncherLog.Write("install", "已创建 launcher_profiles.json（Forge 安装器前置条件）");
        return true;
    }

    private async Task<string> EnsureJavaAsync(int requiredMajor,
        IProgress<BatchProgress>? progress, CancellationToken ct)
    {
        var runtimes = await _java.ListRuntimesAsync(ct);
        // 先精确匹配：Forge/NeoForge 对 Java 大版本敏感——拿 25 跑要求 21 的 Forge，
        // 会在启动早期（Mixin 初始化后）无声卡死。规则是「主版本必须一致」，没有就下载。
        var exact = runtimes.Where(r => r.MajorVersion == requiredMajor)
            .OrderByDescending(r => r.Is64Bit).FirstOrDefault();
        if (exact is not null) return exact.Executable;

        Report(progress, $"未找到 Java {requiredMajor}，正在自动下载运行时…");
        return await _java.DownloadRuntimeAsync(requiredMajor, progress, ct);
    }

    private static void Report(IProgress<BatchProgress>? progress, string stage) =>
        progress?.Report(new BatchProgress(stage, 0, 0, 0, 0, 0, null));
}
