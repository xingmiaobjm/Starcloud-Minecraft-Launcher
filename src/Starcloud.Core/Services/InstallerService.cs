// 安装器：原版（客户端 jar + 库 + 资源）与 Fabric（loader profile 合并）

using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Starcloud.Core.Models;

namespace Starcloud.Core.Services;

public sealed class InstallerService
{
    private readonly DownloadService _downloader;

    public InstallerService(DownloadService downloader) => _downloader = downloader;

    public string VersionDir(string dotMinecraft, string id) =>
        Path.Combine(dotMinecraft, "versions", id);

    public string VersionJsonPath(string dotMinecraft, string id) =>
        Path.Combine(VersionDir(dotMinecraft, id), $"{id}.json");

    public string VersionJarPath(string dotMinecraft, string id) =>
        Path.Combine(VersionDir(dotMinecraft, id), $"{id}.jar");

    public bool IsInstalled(string dotMinecraft, string id) =>
        File.Exists(VersionJsonPath(dotMinecraft, id));

    /// <summary>
    /// 生成不冲突的版本 id：已存在时追加 -2、-3…，允许本地并存多个相同版本。
    /// </summary>
    public string UniqueVersionId(string dotMinecraft, string id)
    {
        if (!IsInstalled(dotMinecraft, id)) return id;
        for (var i = 2; ; i++)
            if (!IsInstalled(dotMinecraft, $"{id}-{i}")) return $"{id}-{i}";
    }

    /// <summary>
    /// 同一版本已安装了几份（<c>id</c> 本身，加上 <c>id-2</c>、<c>id-3</c>… 这些副本）。
    /// 只认纯数字后缀，<c>26.3-rc-3</c> 这种不算副本。
    /// </summary>
    public int CountInstalledCopies(string dotMinecraft, string id)
    {
        var dir = Path.Combine(dotMinecraft, "versions");
        if (!Directory.Exists(dir)) return 0;
        var count = 0;
        foreach (var sub in Directory.EnumerateDirectories(dir))
        {
            var name = Path.GetFileName(sub);
            if (!File.Exists(Path.Combine(sub, name + ".json"))) continue;
            if (string.Equals(name, id, StringComparison.OrdinalIgnoreCase))
            {
                count++;
                continue;
            }
            if (name.Length > id.Length + 1 &&
                name.StartsWith(id + "-", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(name[(id.Length + 1)..], out _))
                count++;
        }
        return count;
    }

    /// <summary>加载版本 JSON（含 inheritsFrom 链式合并，如 Fabric ← 原版）</summary>
    public async Task<MinecraftVersion> LoadVersionAsync(string dotMinecraft, string id,
        CancellationToken ct = default)
        => await LoadVersionAsync(dotMinecraft, id, [], ct);

    /// <param name="chain">已走过的版本 id：自引用（A→A）与循环（A→B→A）在这里拦下，
    /// 否则递归到栈溢出（进程直接崩，看不出是版本 JSON 的问题）。</param>
    private async Task<MinecraftVersion> LoadVersionAsync(string dotMinecraft, string id,
        HashSet<string> chain, CancellationToken ct)
    {
        if (!chain.Add(id))
            throw new InvalidOperationException(
                $"版本 {id} 的继承关系出现循环（{string.Join(" → ", chain)} → {id}）");

        var json = await File.ReadAllTextAsync(VersionJsonPath(dotMinecraft, id), ct);
        var version = JsonSerializer.Deserialize<MinecraftVersion>(json)
                      ?? throw new InvalidOperationException($"版本 {id} 解析失败");
        // 自引用（inheritsFrom 写成了自己）：JObject.Merge 那套会静默忽略，
        // 但循环检查已经在上面拦住了 A→A，这里再兜一次是为了给出更贴切的文案
        if (!string.IsNullOrEmpty(version.InheritsFrom) &&
            !string.Equals(version.InheritsFrom, id, StringComparison.OrdinalIgnoreCase))
        {
            // 链太深说明有人在拼奇怪的东西（比如整包导出时把父链也串进来），
            // 8 层足够覆盖 GTNH 那种 lwjgl3ify → forge → vanilla 的真实结构
            if (chain.Count >= 8)
                throw new InvalidOperationException(
                    $"版本 {id} 的继承链过深（{string.Join(" → ", chain)}），疑似版本 JSON 异常");
            var parent = await LoadVersionAsync(dotMinecraft, version.InheritsFrom, chain, ct);
            return MergeVersions(parent, version);
        }
        return version;
    }

    /// <summary>子版本（如 Fabric）合并到父版本：库/参数追加，mainClass 覆盖</summary>
    public static MinecraftVersion MergeVersions(MinecraftVersion parent, MinecraftVersion child)
    {
        // 合并后 parent.Id 会被子层覆盖；先记住父层 id，供客户端 jar 回退查找。
        var parentId = parent.Id;
        // 实例 id 以子层为准：加载器 JSON 会带自己的 id，${version_name} 与日志应看到它。
        if (!string.IsNullOrEmpty(child.Id)) parent.Id = child.Id;
        // 壳版本的 mainClass 可能被写成原版 Main，但它 inheritsFrom 的是加载器版本；
        // 直接覆盖会把 Forge/NeoForge 的启动类降级成原版，表现为「加载器装了却不生效」。
        if (!string.IsNullOrEmpty(child.MainClass) &&
            !(IsVanillaMain(child.MainClass) && IsLoaderMain(parent.MainClass)))
            parent.MainClass = child.MainClass;

        // **子版本的库排在父版本前面**：Java 8 及更早版本按 -cp 顺序取第一个同名类，
        // 加载器（Forge / OptiFine / Cleanroom / lwjgl3ify）正是靠"自己的 jar 覆盖原版类"
        // 生效的 —— 反过来排会让游戏加载到原版类，表现为找不到主类或 tweak 不生效。
        parent.Libraries.InsertRange(0, child.Libraries);

        // 旧版加载器（Forge ≤1.12.2、LiteLoader、OptiFine）只写 minecraftArguments；
        // 不合并子层就会丢掉 --tweakClass，表现为「装了 Forge 却进原版」。
        // 但壳版本可能写一份纯原版参数再 inheritsFrom 加载器版本，此时不能让子层覆盖掉 tweak。
        if (!string.IsNullOrEmpty(child.MinecraftArguments) &&
            (HasLoaderArgs(child.MinecraftArguments) || !HasLoaderArgs(parent.MinecraftArguments)))
            parent.MinecraftArguments = child.MinecraftArguments;

        // Forge 1.13+ 生成的 legacyClassPath 是整条 classpath；子层优先，父层缺失才继承。
        if (!string.IsNullOrEmpty(child.LegacyClassPath))
        {
            parent.LegacyClassPath = string.IsNullOrEmpty(parent.LegacyClassPath)
                ? child.LegacyClassPath
                : parent.LegacyClassPath + PlatformInfo.ClasspathSeparator + child.LegacyClassPath;
        }

        // Java 要求以子版本声明为准：lwjgl3ify / Cleanroom 这类特殊启动链在子层声明 Java 21+，
        // 不合并的话会沿用父版本（老原版无声明→默认 8），直接起不来
        if (child.JavaVersion is not null) parent.JavaVersion = child.JavaVersion;
        if (child.Arguments is not null)
        {
            parent.Arguments ??= new VersionArguments();
            parent.Arguments.Game.AddRange(child.Arguments.Game);
            parent.Arguments.Jvm.InsertRange(0, child.Arguments.Jvm);
        }

        // 这些字段子层有值时必须覆盖父层，否则资源、日志、类型都会沿用原版。
        if (child.AssetIndex is not null) parent.AssetIndex = child.AssetIndex;
        if (!string.IsNullOrEmpty(child.Assets)) parent.Assets = child.Assets;
        if (child.Downloads is not null)
        {
            parent.Downloads ??= new VersionDownloads();
            if (child.Downloads.Client is not null) parent.Downloads.Client = child.Downloads.Client;
            if (child.Downloads.ClientMappings is not null) parent.Downloads.ClientMappings = child.Downloads.ClientMappings;
        }
        if (child.Logging is not null) parent.Logging = child.Logging;
        if (!string.IsNullOrEmpty(child.Type)) parent.Type = child.Type;
        if (!string.IsNullOrEmpty(child.ReleaseTime)) parent.ReleaseTime = child.ReleaseTime;
        if (!string.IsNullOrEmpty(child.Jar)) parent.Jar = child.Jar;
        else if (string.IsNullOrEmpty(parent.Jar) && !string.IsNullOrEmpty(parentId)) parent.Jar = parentId;
        if (!string.IsNullOrEmpty(child.ClientVersion)) parent.ClientVersion = child.ClientVersion;

        parent.InheritsFrom = null;
        return parent;
    }

    /// <summary>安装原版：client json + jar + 库 + 资源</summary>
    public async Task InstallVanillaAsync(
        string versionId, string versionUrl, LauncherSettings settings,
        IProgress<BatchProgress>? progress, CancellationToken ct = default)
    {
        var dotMc = settings.DotMinecraft;
        Directory.CreateDirectory(VersionDir(dotMc, versionId));

        // 1. 版本 JSON
        var reporter = progress as ITaskStepReporter;
        const string jsonStage = "下载原版 json 文件";
        reporter?.StartStep(jsonStage);
        var versionJson = await _downloader.GetStringAsync(versionUrl, ct);
        var version = JsonSerializer.Deserialize<MinecraftVersion>(versionJson)
                      ?? throw new InvalidOperationException($"版本 {versionId} 解析失败");
        var jsonPath = VersionJsonPath(dotMc, versionId);
        await File.WriteAllTextAsync(jsonPath, versionJson, ct);

        // 同名版本的第二份起，目录名是 1.20.1-2，下载到的 JSON 里 id 还写着 1.20.1。
        // 不同步的话这份副本在详情页/启动器眼里仍是原版，等于"装了多份但只有一份有名字"。
        if (!string.Equals(version.Id, versionId, StringComparison.Ordinal))
            InstanceLayout.PatchJsonId(jsonPath, versionId);
        reporter?.CompleteStep(jsonStage);

        // 2. 安装内容（jar + 库 + 资源）
        await InstallVersionContentAsync(version, versionId, settings, progress, ct);
    }

    /// <summary>安装 Fabric：拉 loader profile 合并保存，再装全量内容</summary>
    public Task InstallFabricAsync(string mcVersion, string loaderVersion,
        LauncherSettings settings, IProgress<BatchProgress>? progress, CancellationToken ct = default,
        string? targetId = null) =>
        InstallLoaderProfileAsync(mcVersion, loaderVersion, settings, progress, ct,
            "meta.fabricmc.net", "v2", targetId);

    /// <summary>安装 Quilt：meta v3 profile 与 Fabric v2 同构，复用同一合并管线</summary>
    public Task InstallQuiltAsync(string mcVersion, string loaderVersion,
        LauncherSettings settings, IProgress<BatchProgress>? progress, CancellationToken ct = default,
        string? targetId = null) =>
        InstallLoaderProfileAsync(mcVersion, loaderVersion, settings, progress, ct,
            "meta.quiltmc.org", "v3", targetId);

    /// <summary>安装 Legacy Fabric：meta v2 与 Fabric 同构，profile 里带 net.legacyfabric 中间层</summary>
    public Task InstallLegacyFabricAsync(string mcVersion, string loaderVersion,
        LauncherSettings settings, IProgress<BatchProgress>? progress, CancellationToken ct = default,
        string? targetId = null) =>
        InstallLoaderProfileAsync(mcVersion, loaderVersion, settings, progress, ct,
            "meta.legacyfabric.net", "v2", targetId);

    /// <summary>
    /// 安装 Fabric；旧版 MC（官方 meta 没有该版本）自动回退 Legacy Fabric。
    /// 只对“官方 meta 找不到版本”类错误回退，网络/磁盘错误不掩盖。
    /// </summary>
    public async Task InstallFabricCompatibleAsync(string mcVersion, string loaderVersion,
        LauncherSettings settings, IProgress<BatchProgress>? progress, CancellationToken ct = default,
        string? targetId = null)
    {
        try
        {
            await InstallFabricAsync(mcVersion, loaderVersion, settings, progress, ct, targetId);
        }
        catch (HttpRequestException)
        {
            await InstallLegacyFabricAsync(mcVersion, loaderVersion, settings, progress, ct, targetId);
        }
    }

    private async Task InstallLoaderProfileAsync(string mcVersion, string loaderVersion,
        LauncherSettings settings, IProgress<BatchProgress>? progress, CancellationToken ct,
        string metaHost, string metaApi, string? targetId = null)
    {
        var reporter = progress as ITaskStepReporter;
        var loaderName = metaHost switch
        {
            "meta.quiltmc.org" => "Quilt",
            "meta.legacyfabric.net" => "Legacy Fabric",
            _ => "Fabric",
        };
        var configStage = $"下载 {loaderName} 配置";
        reporter?.StartStep(configStage);

        var profileUrl = $"https://{metaHost}/{metaApi}/versions/loader/{mcVersion}/{loaderVersion}/profile/json";
        var profileJson = await _downloader.GetStringAsync(profileUrl, headers: null, ct: ct, trackSourceHealth: false);
        var profile = JsonSerializer.Deserialize<FabricProfile>(profileJson)
                      ?? throw new InvalidOperationException("Fabric profile 解析失败");

        var dotMc = settings.DotMinecraft;
        // 同名版本并存：id 冲突时自动追加 -2、-3…（merged 元数据沿用新 id）
        // 补全/重装已有实例时沿用原目录名覆盖，不再生成 -2 副本
        var id = targetId ?? UniqueVersionId(dotMc, profile.Id);
        Directory.CreateDirectory(VersionDir(dotMc, id));

        // 读取原版/父版本并走完整 inheritsFrom 合并，而不是只解析单层 JSON：
        // 在已有 Forge/NeoForge 实例上再叠 Fabric/Quilt 时，父链的库、资源、args 都要保留。
        // 副本安装（targetId ≠ mcVersion）时原版 JSON 理应还在；万一被清理过，
        // 回落到目标实例自己的 JSON（刚装好的那份原版副本），别在这里直接抛错。
        var baseId = File.Exists(VersionJsonPath(dotMc, mcVersion)) ? mcVersion : targetId;
        if (string.IsNullOrWhiteSpace(baseId))
            throw new InvalidOperationException($"找不到 {mcVersion} 的版本 JSON，无法安装 {profile.Id}");
        var baseVersion = await LoadVersionAsync(dotMc, baseId, ct);
        var merged = MergeVersions(baseVersion, profile.ToVersion(id));

        await File.WriteAllTextAsync(
            VersionJsonPath(dotMc, id),
            JsonSerializer.Serialize(merged, SettingsJson.Options), ct);
        reporter?.CompleteStep(configStage);

        await InstallVersionContentAsync(merged, id, settings, progress, ct,
            libraryStage: $"下载 {loaderName} 支持库文件",
            resourceStage: "检查游戏资源文件",
            nativeStage: "下载游戏本地库文件");
    }

    private async Task InstallVersionContentAsync(MinecraftVersion version, string id,
        LauncherSettings settings, IProgress<BatchProgress>? progress, CancellationToken ct,
        string libraryStage = "下载原版支持库文件",
        string resourceStage = "下载原版资源文件",
        string nativeStage = "下载本地库文件")
    {
        var dotMc = settings.DotMinecraft;
        var reporter = progress as ITaskStepReporter;

        // client jar
        var client = version.Downloads?.Client
                     ?? throw new InvalidOperationException("版本缺少 client 下载信息");
        var files = new List<(string Url, string Dest, string? Sha1, long Size)>
        {
            (client.Url, VersionJarPath(dotMc, id), client.Sha1, client.Size),
        };
        var assetFiles = new List<(string Url, string Dest, string? Sha1, long Size)>();

        // 库（含规则过滤 + 当前平台 natives）
        var versionDir = VersionDir(dotMc, id);
        var nativesDir = Path.Combine(versionDir, "natives");
        var nativesJobs = new List<(DownloadableFile File, string Dest, ExtractSpec? Extract)>();
        foreach (var lib in version.Libraries.Where(l => RulesAllow(l.Rules)))
        {
            var dl = lib.Downloads;
            // Mojang 库带 downloads.artifact；Fabric/Quilt 只有 Maven 坐标（name + url），
            // 两种情况都要落到 libraries 下并加入下载队列，否则启动时 classpath 缺 loader。
            if (MavenArtifacts.Resolve(lib) is { } artifact)
            {
                files.Add((artifact.Url, Path.Combine(dotMc, "libraries", (artifact.Path ?? "").Replace('/', Path.DirectorySeparatorChar)),
                    artifact.Sha1, artifact.Size));
            }
            if (NativesOf(dl) is { } native)
            {
                nativesJobs.Add((native,
                    Path.Combine(dotMc, "libraries", native.Path ?? ""), lib.Extract));
            }
            else if (dl?.Artifact is { Url: not "" } modernNative && IsModernNative(lib.Name))
            {
                // 1.19+ 把 natives 拆成独立库条目（name 以 :natives-linux 等结尾），
                // 不再是 downloads.classifiers。artifact 已在上面入下载队列，
                // 这里补一条解压任务，否则 java.library.path 指向空目录。
                nativesJobs.Add((modernNative,
                    Path.Combine(dotMc, "libraries", modernNative.Path ?? ""), lib.Extract));
            }
        }

        // 官方日志配置（logging.client.file）：启动参数里的 ${path} 指向 assets/log_configs/<id>，
        // 不下载的话 log4j 找不到配置文件，1.20+ 会直接不写日志。
        if (TryGetLoggingClientFile(version.Logging, out var logId, out var logUrl, out var logSha1, out var logSize))
        {
            var logDir = Path.Combine(dotMc, "assets", "log_configs");
            Directory.CreateDirectory(logDir);
            files.Add((logUrl, Path.Combine(logDir, logId), logSha1, logSize));
        }

        // 资源索引
        AssetIndexFile? assetIndex = null;
        string? assetIndexId = null;
        if (version.AssetIndex is { } index)
        {
            var indexDir = Path.Combine(dotMc, "assets", "indexes");
            Directory.CreateDirectory(indexDir);
            var indexPath = Path.Combine(indexDir, $"{index.Id}.json");
            if (!File.Exists(indexPath))
                await _downloader.DownloadFileAsync(index.Url, indexPath, index.Sha1,
                    settings.DownloadMaxRetries, ct);

            var indexJson = await File.ReadAllTextAsync(indexPath, ct);
            assetIndex = JsonSerializer.Deserialize<AssetIndexFile>(indexJson);
            assetIndexId = index.Id;
            if (assetIndex is not null)
            {
                var objectsDir = Path.Combine(dotMc, "assets", "objects");
                foreach (var (_, obj) in assetIndex.Objects)
                {
                    var hashPrefix = obj.Hash[..2];
                    assetFiles.Add((
                        $"https://resources.download.minecraft.net/{hashPrefix}/{obj.Hash}",
                        Path.Combine(objectsDir, hashPrefix, obj.Hash),
                        obj.Hash, obj.Size));
                }
            }
        }

        // 磁盘空间预检：下载到一半才报「磁盘已满」是最难受的失败方式（用户已经等了很久）。
        // 资源对象动辄几千个，这里按总量一次性判断。
        var expectedBytes = files.Sum(f => Math.Max(f.Size, 0))
                            + assetFiles.Sum(f => Math.Max(f.Size, 0));
        if (!DiskSpaceGuard.Check(dotMc, expectedBytes, out _, out var spaceMsg))
            throw new InvalidOperationException(spaceMsg);

        // 支持库（客户端 jar + 库 + 日志配置）批量下载
        reporter?.StartStep(libraryStage);
        if (files.Count > 0)
        {
            await _downloader.DownloadBatchAsync(files, libraryStage,
                settings.DownloadConcurrency, settings.DownloadMaxRetries, progress, ct);
        }
        reporter?.CompleteStep(libraryStage);

        // 资源文件批量下载（真实分开的批次，任务中心可显示「下载原版资源文件」步骤与剩余文件数）
        reporter?.StartStep(resourceStage);
        if (assetFiles.Count > 0)
        {
            await _downloader.DownloadBatchAsync(assetFiles, resourceStage,
                settings.DownloadConcurrency, settings.DownloadMaxRetries, progress, ct);
        }

        // 旧版资源：index 里声明 virtual / map_to_resources 时，objects 只是哈希池，
        // 游戏按原文件名找资源；必须复制到对应目录，否则 1.5/1.6 及部分 1.7.10 包会缺贴图/声音。
        if (assetIndex is not null &&
            (assetIndex.Virtual || assetIndex.MapToResources) &&
            assetIndexId is { Length: > 0 })
        {
            var objectsDir = Path.Combine(dotMc, "assets", "objects");
            if (assetIndex.Virtual)
                await Task.Run(() => MaterializeLegacyAssets(
                    assetIndex.Objects, objectsDir,
                    Path.Combine(dotMc, "assets", "virtual", assetIndexId)), ct);
            if (assetIndex.MapToResources)
                await Task.Run(() => MaterializeLegacyAssets(
                    assetIndex.Objects, objectsDir,
                    Path.Combine(dotMc, "resources")), ct);
        }
        reporter?.CompleteStep(resourceStage);

        // natives 下载 + 解压
        if (nativesJobs.Count > 0)
        {
            Directory.CreateDirectory(nativesDir);
            reporter?.StartStep(nativeStage);
            var nativeFiles = nativesJobs
                .Select(j => (j.File.Url, j.Dest, (string?)j.File.Sha1, j.File.Size)).ToList();
            await _downloader.DownloadBatchAsync(nativeFiles.Select(f => (f.Item1, f.Item2, f.Item3, f.Item4)).ToList(),
                nativeStage, settings.DownloadConcurrency, settings.DownloadMaxRetries, progress, ct);
            foreach (var job in nativesJobs)
            {
                ExtractNatives(job.Dest, nativesDir, job.Extract);
            }
            reporter?.CompleteStep(nativeStage);
        }
    }

    /// <summary>
    /// 把 assets/objects 的哈希文件按资源名复制到旧版目录（virtual 或 resources）。
    /// 已存在且大小一致时跳过；单个资源失败不阻断整个安装。
    /// </summary>
    internal static void MaterializeLegacyAssets(
        IReadOnlyDictionary<string, AssetObject> objects, string objectsDir,
        string destinationRoot)
    {
        var root = Path.GetFullPath(destinationRoot);
        Directory.CreateDirectory(root);
        var rootWithSep = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

        foreach (var (name, obj) in objects)
        {
            if (string.IsNullOrWhiteSpace(name) || obj.Hash.Length < 2) continue;
            var source = Path.Combine(objectsDir, obj.Hash[..2], obj.Hash);
            if (!File.Exists(source)) continue;

            var relative = name.Replace('/', Path.DirectorySeparatorChar);
            var destination = Path.GetFullPath(Path.Combine(root, relative));
            // 防止 index 里的 ../ 越界；官方 index 不会有，但不能信任外部文件。
            if (!destination.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                var directory = Path.GetDirectoryName(destination);
                if (directory is not null) Directory.CreateDirectory(directory);
                if (File.Exists(destination) && new FileInfo(destination).Length == obj.Size) continue;
                File.Copy(source, destination, overwrite: true);
            }
            catch (IOException ex)
            {
                LauncherLog.Write("install", $"旧版资源复制失败：{name} → {ex.Message}");
            }
            catch (UnauthorizedAccessException ex)
            {
                LauncherLog.Write("install", $"旧版资源复制失败：{name} → {ex.Message}");
            }
        }
    }

    /// <summary>解析 version json 的 logging.client.file（日志配置文件 id / url / sha1 / size）</summary>
    internal static bool TryGetLoggingClientFile(JsonElement? logging,
        out string id, out string url, out string? sha1, out long size)
    {
        id = "";
        url = "";
        sha1 = null;
        size = 0;
        if (logging is not { ValueKind: JsonValueKind.Object } log
            || !log.TryGetProperty("client", out var client)
            || client.ValueKind != JsonValueKind.Object
            || !client.TryGetProperty("file", out var file)
            || file.ValueKind != JsonValueKind.Object)
            return false;
        if (!file.TryGetProperty("id", out var idEl) || idEl.GetString() is not { Length: > 0 } rawId
            || !file.TryGetProperty("url", out var urlEl) || urlEl.GetString() is not { Length: > 0 } rawUrl)
            return false;
        id = Path.GetFileName(rawId);
        url = rawUrl;
        if (file.TryGetProperty("sha1", out var shaEl)) sha1 = shaEl.GetString();
        if (file.TryGetProperty("size", out var sizeEl) && sizeEl.TryGetInt64(out var parsed)) size = parsed;
        return id.Length > 0;
    }

    /// <summary>解压 natives jar 中的本机库（.dll/.so/.dylib）到 natives 目录（受 extract.exclude 过滤）</summary>
    public static void ExtractNatives(string nativesJarPath, string nativesDir, ExtractSpec? extract)
    {
        using var zip = System.IO.Compression.ZipFile.OpenRead(nativesJarPath);
        foreach (var entry in zip.Entries)
        {
            if (!PlatformInfo.IsNativeArtifact(entry.FullName)) continue;
            if (extract?.Exclude?.Any(e => entry.FullName.Contains(e)) == true) continue;
            var target = Path.Combine(nativesDir, Path.GetFileName(entry.FullName));
            entry.ExtractToFile(target, overwrite: true);
        }
    }

    /// <summary>新版清单的 natives 库条目：name 以 `:natives-&lt;当前平台 classifier&gt;` 结尾</summary>
    private static bool IsModernNative(string name)
    {
        foreach (var candidate in PlatformInfo.NativesClassifierCandidates)
        {
            if (name.EndsWith(":" + candidate, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    /// <summary>从 classifiers 里取当前平台的 natives（按候选键顺序回退）；无对应平台键时返回 null</summary>
    public static DownloadableFile? NativesOf(LibraryDownloads? downloads,
        IReadOnlyList<string>? candidates = null)
    {
        if (downloads?.Classifiers is not { } classifiers) return null;
        foreach (var key in candidates ?? PlatformInfo.NativesClassifierCandidates)
            if (classifiers.TryGetValue(key, out var file)) return file;
        return null;
    }

    /// <summary>
    /// Minecraft 规则判定（默认按当前平台；osName/features 显式传入便于跨平台单测）。
    /// <para>规则语义：有 rules 且最终没有匹配项 → 不允许；按顺序最后一条匹配规则决定结果。</para>
    /// </summary>
    public static bool RulesAllow(List<OsRule>? rules, string? osName = null,
        IReadOnlyDictionary<string, bool>? features = null, string? osVersion = null,
        string? osArch = null)
    {
        osName ??= PlatformInfo.MojangOsName;
        osVersion ??= Environment.OSVersion.Version.ToString();
        osArch ??= PlatformInfo.IsArm64Process ? "arm64" : Environment.Is64BitProcess ? "x86_64" : "x86";

        if (rules is null || rules.Count == 0) return true;
        var allowed = false;
        foreach (var rule in rules)
        {
            if (rule.Os is { } os)
            {
                if (os.Name is { Length: > 0 } name &&
                    !name.Equals(osName, StringComparison.OrdinalIgnoreCase)) continue;
                if (os.Arch is { Length: > 0 } arch && !ArchMatches(arch, osArch)) continue;
                if (os.Version is { Length: > 0 } version)
                {
                    try
                    {
                        if (!Regex.IsMatch(osVersion, version, RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100)))
                            continue;
                    }
                    catch (ArgumentException)
                    {
                        // 清单里的正则坏了：不要把整条规则判成匹配
                        continue;
                    }
                }
            }

            if (rule.Features is { Count: > 0 } wanted)
            {
                var matches = true;
                foreach (var (key, value) in wanted)
                {
                    var expected = ReadFeature(value);
                    var actual = features is not null && features.TryGetValue(key, out var flag) && flag;
                    if (actual != expected)
                    {
                        matches = false;
                        break;
                    }
                }
                if (!matches) continue;
            }

            allowed = string.Equals(rule.Action, "allow", StringComparison.OrdinalIgnoreCase);
        }
        return allowed;
    }

    private static bool IsVanillaMain(string mainClass) =>
        string.Equals(mainClass, "net.minecraft.client.main.Main", StringComparison.Ordinal);

    private static bool HasLoaderArgs(string? arguments) =>
        !string.IsNullOrEmpty(arguments) &&
        (arguments.Contains("--tweakClass", StringComparison.OrdinalIgnoreCase) ||
         arguments.Contains("--launchTarget", StringComparison.OrdinalIgnoreCase));

    private static bool IsLoaderMain(string? mainClass)
    {
        if (string.IsNullOrEmpty(mainClass)) return false;
        return mainClass.Contains("launchwrapper", StringComparison.OrdinalIgnoreCase) ||
               mainClass.Contains("modlauncher", StringComparison.OrdinalIgnoreCase) ||
               mainClass.Contains("bootstraplauncher", StringComparison.OrdinalIgnoreCase) ||
               mainClass.Contains("knotclient", StringComparison.OrdinalIgnoreCase) ||
               mainClass.Contains("quilt", StringComparison.OrdinalIgnoreCase) ||
               mainClass.Contains("neoforge", StringComparison.OrdinalIgnoreCase) ||
               mainClass.Contains("cleanroom", StringComparison.OrdinalIgnoreCase) ||
               mainClass.Contains("riftloader", StringComparison.OrdinalIgnoreCase);
    }

    private static bool ArchMatches(string wanted, string actual) => wanted.ToLowerInvariant() switch
    {
        "x86" => actual is "x86" or "i386" or "i686",
        "x86_64" or "amd64" or "x64" => actual is "x86_64" or "amd64" or "x64",
        "arm64" or "aarch64" => actual is "arm64" or "aarch64",
        _ => wanted.Equals(actual, StringComparison.OrdinalIgnoreCase),
    };

    private static bool ReadFeature(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.String => bool.TryParse(value.GetString(), out var flag) && flag,
        _ => false,
    };
}

internal static class FabricProfileExtensions
{
    public static MinecraftVersion ToVersion(this FabricProfile p, string id) => new()
    {
        Id = id,
        MainClass = p.MainClass,
        Arguments = p.Arguments,
        Libraries = p.Libraries,
        Type = p.Type,
        ReleaseTime = p.ReleaseTime ?? p.Time,
    };
}
