using System.Security.Cryptography;
using System.Text.Json;
using Starcloud.App.Services;
using Starcloud.App.Services.Contracts;
using Starcloud.Stellaria.Kernel.Contracts;
using Starcloud.Core.Services;

namespace Starcloud.App.ViewModels;

/// <summary>Content-dialog operations over the preserved Core services. No UI or synthetic completion.</summary>
public sealed class ContentDownloadDialogSession : IContentDownloadSession
{
    // ContentLibraryService holds its index in memory; share one instance across dialog sessions.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<AppServices, ContentLibraryService> Libraries = new();
    private static readonly SemaphoreSlim LibraryWrites = new(1, 1);
    private readonly AppServices _services;
    private readonly string _root;
    public ModrinthService Mods { get; }
    public CurseForgeService Curse { get; }
    public ContentLibraryService Library { get; }

    private string _source = ContentSourceIds.Modrinth;

    /// <summary>资源来源：切换后搜索/文件列表路由到对应服务（窗口切换来源时改写）。</summary>
    public string Source
    {
        get => _source;
        set
        {
            if (value is not (ContentSourceIds.Modrinth or ContentSourceIds.CurseForge))
                throw new ArgumentException($"未知的资源来源：{value}", nameof(value));
            _source = value;
        }
    }

    public string Kind { get; }
    public string VersionId { get; }
    public string? MinecraftVersion { get; }
    public string? Loader { get; }
    public List<string> InstalledPaths { get; } = [];

    public ContentDownloadDialogSession(AppServices services, string kind, string versionId, string? loader, string? mcVersion)
    {
        if (kind is not ("mod" or "resourcepack" or "shader" or "datapack" or "modpack"))
            throw new ArgumentException("Unknown content kind.", nameof(kind));
        _services = services;
        _root = Path.GetFullPath(services.Settings.DotMinecraft);
        Kind = kind;
        VersionId = versionId;
        if (!string.IsNullOrWhiteSpace(versionId) && !InstanceLayout.IsValidVersionId(versionId))
            throw new ArgumentException("Invalid target version id.", nameof(versionId));
        var detected = string.IsNullOrWhiteSpace(versionId)
            ? new LoaderInfo(LoaderKinds.Vanilla)
            : _services.Kernel.Get<ILoaderDetector>().Detect(_root, versionId);
        Loader = kind == "mod" ? NormalizeLoader(loader ?? detected.Kind) : null;
        MinecraftVersion = GameVersionFilter.OrNull(mcVersion) ?? GameVersionFilter.OrNull(detected.McVersion);
        Mods = new ModrinthService(services.Download, services.ResourceCache);
        Curse = new CurseForgeService(services.Download, () => services.Settings, services.ResourceCache);
        Library = Libraries.GetValue(services, s => new ContentLibraryService(s.Download, Mods, s.Manifest, () => s.Settings));
    }

    // List<string> 不满足接口的只读属性签名；显式实现避免把可变集合暴露给窗口。
    IReadOnlyList<string> IContentDownloadSession.InstalledPaths => InstalledPaths;

    private bool IsCurse => Source == ContentSourceIds.CurseForge;

    public bool TryReadCachedSearch(out ModrinthSearchResult? result) => IsCurse
        ? Curse.TryReadCachedSearch(Kind, Loader, MinecraftVersion, out result)
        : Mods.TryReadCachedSearch(Kind, Loader, MinecraftVersion, out result);

    public async Task<ModrinthSearchResult> SearchAsync(string query, bool forceRefresh, int offset, int limit, CancellationToken ct)
    {
        // 中文搜索词先翻成英文（与下载页共用同一翻译服务；内存缓存，翻页不重复联网）。
        var effective = (await _services.SearchTranslation.TranslateAsync(query, ct)).Effective;
        return IsCurse
            ? await Curse.SearchAsync(effective, Kind, Loader, MinecraftVersion, offset, limit, ct: ct, forceRefresh: forceRefresh)
            : await Mods.SearchAsync(effective, Kind, Loader, MinecraftVersion, offset, limit, ct: ct, forceRefresh: forceRefresh);
    }

    public async Task<IReadOnlyList<ModrinthVersion>> ListProjectVersionsAsync(string projectId, CancellationToken ct) => IsCurse
        ? await Curse.ListVersionsAsync(projectId, Kind == "mod" ? Loader : null, null, ct)
        : await Mods.ListVersionsAsync(projectId, Kind == "mod" ? Loader : null, null, ct);

    public async Task<IReadOnlyList<ModrinthProject>> GetProjectsAsync(IReadOnlyCollection<string> ids, CancellationToken ct)
    {
        if (!IsCurse) return await Mods.GetProjectsAsync(ids, ct);
        // CurseForge 只有标题接口：依赖卡片用标题 + 占位简介渲染，足够识别前置项目。
        var titles = await Curse.GetProjectTitlesAsync(ids, ct);
        return ids.Select(id => new ModrinthProject
        {
            Id = id,
            Title = titles.GetValueOrDefault(id, id),
            Description = "CurseForge 项目",
        }).ToList();
    }

    public async Task<IReadOnlyList<SaveInfo>> ListSavesAsync(CancellationToken ct)
    {
        var savesDir = TargetDirectory();
        var gameRoot = Path.GetDirectoryName(savesDir)!;
        var profile = new InstanceSettingsStore(_root).Get(VersionId);
        return await Task.Run(() => new SaveService().ListSaves(gameRoot, VersionId,
            InstanceLayout.IsIsolated(profile, _services.Settings)), ct);
    }

    public string ContentDirectoryFor(string kind) => Library.DirFor(kind);

    public bool HasShaderLoaderForTarget() => Library.HasShaderLoader(VersionId);

    private static string? NormalizeLoader(string? value)
    {
        var loader = value?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(loader) || loader == LoaderKinds.Vanilla) return null;
        // Modrinth/CurseForge 只认 fabric/quilt/forge/neoforge；分支加载器按兼容面归类。
        return loader switch
        {
            LoaderKinds.LegacyFabric or LoaderKinds.Ornithe or LoaderKinds.Babric => LoaderKinds.Fabric,
            LoaderKinds.Cleanroom => LoaderKinds.Forge,
            LoaderKinds.LiteLoader or LoaderKinds.OptiFine or LoaderKinds.Rift => null,
            _ => loader,
        };
    }

    public string TargetDirectory()
    {
        ValidateTarget();
        var profile = new InstanceSettingsStore(_root).Get(VersionId);
        var gameRoot = InstanceLayout.GameRoot(_root, VersionId, InstanceLayout.IsIsolated(profile, _services.Settings));
        return Path.Combine(gameRoot, Kind == "datapack" ? "saves" : InstanceLayout.ContentDirFor(Kind));
    }

    public void ValidateTarget()
    {
        if (!PlatformInfo.PathComparer.Equals(_root, Path.GetFullPath(_services.Settings.DotMinecraft)))
            throw new InvalidOperationException("游戏目录已改变，请重新打开下载窗口。");
        if (string.IsNullOrWhiteSpace(VersionId) || !InstanceLayout.IsValidVersionId(VersionId)
            || !File.Exists(Path.Combine(_root, "versions", VersionId, VersionId + ".json")))
            throw new InvalidOperationException("未选择有效的安装目标：请先在首页选择已安装的游戏版本。");
        if (GameSessionGuard.IsVersionAlive(_root, VersionId))
            throw new InvalidOperationException("该版本仍在运行，请关闭游戏后再安装内容。");
    }

    public string? CompatibilityWarning(ModrinthVersion version)
    {
        var issues = new List<string>();
        if (MinecraftVersion is { } mc && version.GameVersions.Count > 0 && !version.GameVersions.Contains(mc, StringComparer.OrdinalIgnoreCase))
            issues.Add($"游戏版本为 {mc}，文件支持 {string.Join(", ", version.GameVersions)}");
        if (Kind == "mod" && Loader is { } loader && version.Loaders.Count > 0 && !version.Loaders.Contains(loader, StringComparer.OrdinalIgnoreCase))
            issues.Add($"加载器为 {loader}，文件支持 {string.Join(", ", version.Loaders)}");
        if (Kind == "mod" && Loader is null) issues.Add("目标版本未检测到模组加载器");
        return issues.Count == 0 ? null : string.Join("；", issues);
    }

    /// <summary>Read the real version endpoint for pinned dependency ids and the API's nested file hashes.</summary>
    public async Task<ModrinthVersion> ReadVersionAsync(string projectId, string id, CancellationToken ct)
    {
        if (IsCurse)
        {
            // CurseForge 版本 id 是 fileId，必须配 projectId 才能取回；映射器已带 SHA1 与 CDN 直链。
            return await Curse.GetFileAsync(projectId, id, ct)
                ?? throw new InvalidDataException("版本元数据为空。");
        }
        var json = await _services.Download.GetStringAsync($"https://api.modrinth.com/v2/version/{Uri.EscapeDataString(id)}", ct);
        var version = JsonSerializer.Deserialize<ModrinthVersion>(json) ?? throw new InvalidDataException("版本元数据为空。");
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.TryGetProperty("files", out var files))
            foreach (var item in files.EnumerateArray())
            {
                var name = item.GetProperty("filename").GetString();
                if (item.TryGetProperty("hashes", out var hashes) && hashes.TryGetProperty("sha1", out var hash))
                    foreach (var file in version.Files.Where(f => f.Filename == name)) file.Sha1 = hash.GetString();
            }
        ct.ThrowIfCancellationRequested();
        return version;
    }

    public static ModrinthVersion? SelectDependencyVersion(IEnumerable<ModrinthVersion> versions, string? pinnedId, string? mc, string? loader) =>
        versions.Where(v => v.PrimaryFile is not null)
            .Where(v => string.IsNullOrEmpty(pinnedId) || v.Id == pinnedId)
            .Where(v => mc is not null && v.GameVersions.Contains(mc, StringComparer.OrdinalIgnoreCase))
            .Where(v => loader is not null && v.Loaders.Contains(loader, StringComparer.OrdinalIgnoreCase))
            .OrderByDescending(v => v.VersionType == "release")
            .ThenByDescending(v => v.DatePublished ?? DateTimeOffset.MinValue).FirstOrDefault();

    public async Task<DependencyReport> CheckDependenciesAsync(ModrinthVersion version, IReadOnlyCollection<string>? extra, CancellationToken ct)
    {
        ValidateTarget();
        var report = await Library.CheckDependenciesAsync(version, VersionId, ct, extra);
        ct.ThrowIfCancellationRequested();
        // Core counts .jar.disabled and any version of a pinned project as installed. For this dialog
        // verify enabled jars and exact pinned versions before offering automatic installation.
        var dir = TargetDirectory();
        var files = Directory.Exists(dir) ? Directory.GetFiles(dir, "*.jar") : [];
        var hashes = await Task.Run(() => files.Select(f =>
        {
            ct.ThrowIfCancellationRequested();
            using var stream = File.OpenRead(f);
            return Convert.ToHexString(SHA1.HashData(stream));
        }).ToArray(), ct);
        var identities = await Library.ResolveIdentitiesAsync(hashes, ct);
        var active = identities.Values.ToList();
        var required = new List<MissingDependency>();
        var dependencies = version.Dependencies.Where(d => d.DependencyType == "required").ToList();
        foreach (var id in extra ?? [])
            if (id != version.ProjectId && !dependencies.Any(d => d.ProjectId == id))
                dependencies.Add(new ModrinthDependency { ProjectId = id, DependencyType = "required" });
        foreach (var dep in dependencies)
        {
            ct.ThrowIfCancellationRequested();
            var satisfied = dep.ProjectId is { Length: > 0 } project
                ? active.Any(i => i.ProjectId == project && (string.IsNullOrEmpty(dep.VersionId) || dep.VersionId == i.VersionId))
                : !string.IsNullOrWhiteSpace(dep.FileName) && files.Any(f => Path.GetFileName(f) == dep.FileName);
            if (satisfied) continue;
            var title = report.Required.FirstOrDefault(d => d.ProjectId == dep.ProjectId)?.Title;
            title ??= dep.ProjectId is { } pid ? await Mods.GetProjectTitleAsync(pid, ct) : dep.FileName;
            required.Add(new MissingDependency(dep.ProjectId ?? "", dep.VersionId, title ?? dep.VersionId ?? "未知依赖", dep.FileName));
        }
        var incompatible = new List<string>();
        foreach (var dep in version.Dependencies.Where(d => d.DependencyType == "incompatible"))
            if (active.Any(i => i.ProjectId == dep.ProjectId && (dep.VersionId is null || dep.VersionId == i.VersionId)))
                incompatible.Add(await Mods.GetProjectTitleAsync(dep.ProjectId!, ct) ?? dep.ProjectId!);
        ct.ThrowIfCancellationRequested();
        return new DependencyReport(required, report.Optional, incompatible);
    }

    public async Task<ContentDownloadDependencyPlan> PlanDependenciesAsync(ModrinthVersion root, IReadOnlyList<MissingDependency> missing, CancellationToken ct)
    {
        var downloads = new List<ContentDownloadDependency>();
        var errors = new List<string>();
        var visited = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [root.ProjectId] = root.Id };
        async Task Visit(MissingDependency dependency)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(dependency.ProjectId) && string.IsNullOrWhiteSpace(dependency.VersionId))
            {
                errors.Add($"{dependency.Title}：没有可下载的项目或版本标识，请手动安装。");
                return;
            }
            if (visited.Count > 64) throw new InvalidOperationException("前置依赖超过 64 个，请检查项目的依赖声明。");
            try
            {
                ModrinthVersion? version;
                if (!string.IsNullOrWhiteSpace(dependency.VersionId))
                {
                    var exact = await ReadVersionAsync(dependency.ProjectId ?? root.ProjectId, dependency.VersionId, ct);
                    version = SelectDependencyVersion([exact], dependency.VersionId, MinecraftVersion, Loader);
                }
                else
                {
                    var versions = await Mods.ListVersionsAsync(dependency.ProjectId, Loader, MinecraftVersion, ct);
                    version = SelectDependencyVersion(versions, null, MinecraftVersion, Loader);
                }
                if (version is null) { errors.Add($"{dependency.Title}：没有匹配的前置版本（{MinecraftVersion ?? "未知 MC 版本"} / {Loader ?? "未知加载器"}）。"); return; }
                if (!string.IsNullOrEmpty(dependency.ProjectId) && version.ProjectId != dependency.ProjectId)
                    throw new InvalidDataException("前置版本与项目不匹配。");
                if (visited.TryGetValue(version.ProjectId, out var existing))
                {
                    if (!string.IsNullOrEmpty(dependency.VersionId) && existing != version.Id) errors.Add($"{dependency.Title}：依赖要求了互相冲突的版本。");
                    return;
                }
                visited.Add(version.ProjectId, version.Id);
                var report = await CheckDependenciesAsync(version, null, ct);
                foreach (var title in report.IncompatiblePresent) errors.Add($"{dependency.Title} 与已安装的 {title} 不兼容。");
                foreach (var child in report.Required) await Visit(child);
                downloads.Add(new ContentDownloadDependency(version, dependency.Title));
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { errors.Add($"{dependency.Title}：{ex.Message}"); }
        }
        foreach (var item in missing) await Visit(item);
        return new ContentDownloadDependencyPlan(downloads, errors);
    }

    public async Task<LibraryEntry> DownloadAsync(ModrinthHit hit, ModrinthVersion version, ModrinthFile file, string kind, CancellationToken ct)
    {
        ValidateFile(file);
        // The preserved DTO reads a top-level sha1, whereas Modrinth sends hashes.sha1.
        // Re-read before downloading so integrity verification is not silently disabled.
        if (string.IsNullOrWhiteSpace(file.Sha1))
        {
            var metadata = await ReadVersionAsync(version.ProjectId, version.Id, ct);
            var verified = metadata.Files.FirstOrDefault(f => f.Filename == file.Filename && f.Url == file.Url)
                ?? throw new InvalidDataException("文件已从版本中移除，请刷新后重试。");
            file = verified;
        }
        if (string.IsNullOrWhiteSpace(file.Sha1)) throw new InvalidDataException("下载元数据缺少 SHA1 校验值。");
        var info = new LibraryAdoptInfo(hit.Title, hit.IconUrl, hit.Author, hit.ProjectId, version.Id,
            version.VersionNumber, version.GameVersions, version.Loaders, file.Url);
        await LibraryWrites.WaitAsync(ct);
        try { return await Library.DownloadAndAdoptAsync(kind, file.Url, file.Filename, file.Sha1, info, ct); }
        finally { LibraryWrites.Release(); }
    }

    public async Task<string> InstallAsync(LibraryEntry entry, string? save, CancellationToken ct)
    {
        ValidateTarget();
        ct.ThrowIfCancellationRequested();
        var dir = TargetDirectory();
        if (entry.Kind == "datapack")
        {
            if (string.IsNullOrWhiteSpace(save) || Path.GetFileName(save) != save || save is "." or ".." || save.Contains('\\') || save.Contains('/'))
                throw new InvalidOperationException("请选择有效的目标存档。");
            dir = Path.Combine(dir, save, "datapacks");
            if (!Directory.Exists(Path.GetDirectoryName(dir))) throw new DirectoryNotFoundException("目标存档已不存在。");
        }
        if (File.Exists(Path.Combine(dir, entry.FileName))) throw new IOException($"同名文件已存在，未覆盖：{entry.FileName}");
        if (entry.Kind == "mod") EnsureNoDuplicateMod(Path.Combine(Library.DirFor("mod"), entry.FileName), dir);
        var path = entry.Kind == "datapack"
            ? await Library.InstallToSaveAsync(entry, VersionId, save!, ct)
            : await Library.InstallToVersionAsync(entry, VersionId, ct);
        // Core's copy may finish after cancellation is requested. Record the actual write before observing cancellation.
        InstalledPaths.Add(path);
        ct.ThrowIfCancellationRequested();
        return path;
    }

    public static void EnsureNoDuplicateMod(string incomingPath, string directory)
    {
        if (!Directory.Exists(directory)) return;
        var incoming = ModConflictService.Read(incomingPath);
        if (string.IsNullOrWhiteSpace(incoming.ModId)) return;
        foreach (var path in Directory.EnumerateFiles(directory, "*.jar"))
            if (string.Equals(ModConflictService.Read(path).ModId, incoming.ModId, StringComparison.OrdinalIgnoreCase))
                throw new IOException($"此 Mod 已安装（{Path.GetFileName(path)}），请先在内容管理中移除旧版本。");
    }

    public static void ValidateFile(ModrinthFile file)
    {
        if (string.IsNullOrWhiteSpace(file.Filename) || file.Filename is "." or ".." || Path.GetFileName(file.Filename) != file.Filename
            || file.Filename.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || file.Filename.Contains('\\') || file.Filename.Contains('/'))
            throw new InvalidDataException("项目提供了无效文件名。");
        if (!Uri.TryCreate(file.Url, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http"))
            throw new InvalidDataException("项目提供了无效下载链接。");
    }
}
