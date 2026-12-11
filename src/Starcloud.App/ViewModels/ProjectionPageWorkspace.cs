using System.Text.Json;
using Starcloud.Core.Services;
using Starcloud.Core.Services.Projection;

namespace Starcloud.App.ViewModels;

public sealed record ProjectionPageEntry(string FilePath, string Name, long SizeBytes, DateTime ModifiedUtc, string? VersionId)
{
    public string LocationText => VersionId ?? "全局";
    public string SizeText => SizeBytes >= 1048576 ? $"{SizeBytes / 1048576d:F1} MB" : $"{Math.Max(1, SizeBytes / 1024)} KB";
    public string Subtitle => $"{SizeText} · {ModifiedUtc.ToLocalTime():MM-dd HH:mm} · {(VersionId is null ? "全局目录" : "版本 " + VersionId)}";
    public string WorkshopLabel => $"{Path.GetFileNameWithoutExtension(Name)}　·　{SizeText}　·　{ModifiedUtc.ToLocalTime():MM-dd HH:mm}";
}

public sealed record ProjectionPageTarget(string? VersionId, string Directory, bool Isolated)
{
    public override string ToString() => VersionId is null ? "全局（共享目录）" : VersionId + (Isolated ? "（隔离）" : "（共享目录）");
}

public sealed record ProjectionPageScan(IReadOnlyList<ProjectionPageEntry> Entries, IReadOnlyList<ProjectionPageTarget> Targets, IReadOnlyList<string> Warnings);

/// <summary>Page-owned adapter: resolves per-instance isolation before invoking Core's file library.</summary>
public sealed class ProjectionPageWorkspace
{
    private readonly LauncherSettings _settings;
    private static readonly SemaphoreSlim FileGate = new(1, 1);
    public string Root { get; }
    public string GlobalDirectory => Path.Combine(Root, "schematics");
    public ProjectionPageWorkspace(LauncherSettings settings)
    {
        // This object never modifies AppServices' live settings or persists a second settings file.
        Root = Path.GetFullPath(settings.DotMinecraft);
        _settings = new LauncherSettings { DotMinecraft = Root, VersionIsolated = settings.VersionIsolated };
    }

    public ProjectionPageScan Scan()
    {
        var targets = Targets();
        var entries = new Dictionary<string, ProjectionPageEntry>(PlatformInfo.PathComparer);
        var warnings = new List<string>();
        void Add(string directory, string? version)
        {
            try
            {
                EnsureContained(directory);
                if (!System.IO.Directory.Exists(directory)) return;
                foreach (var path in System.IO.Directory.EnumerateFiles(directory))
                {
                    if (!Supported(path)) continue;
                    EnsureContained(path);
                    var file = new FileInfo(path);
                    entries[file.FullName] = new(file.FullName, file.Name, file.Length, file.LastWriteTimeUtc, version);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { warnings.Add($"{directory}：{ex.Message}"); }
        }
        Add(GlobalDirectory, null);
        Add(Path.Combine(Root, "config", "litematica"), null);
        // Also retain files left in an instance when its current mode was changed to shared.
        foreach (var target in targets.Where(t => t.VersionId is not null))
        {
            Add(Path.Combine(Root, "versions", target.VersionId!, "schematics"), target.VersionId);
            Add(Path.Combine(Root, "versions", target.VersionId!, "config", "litematica"), target.VersionId);
        }
        return new(entries.Values.OrderByDescending(e => e.ModifiedUtc).ThenBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ToArray(), targets, warnings);
    }

    public IReadOnlyList<ProjectionPageTarget> Targets()
    {
        ValidateProfiles();
        var profiles = new InstanceSettingsStore(Root);
        var versions = new ProjectionLibrary(() => _settings).ListVersions();
        var targets = new List<ProjectionPageTarget> { new(null, GlobalDirectory, false) };
        foreach (var id in versions)
        {
            if (!InstanceLayout.IsValidVersionId(id)) continue;
            var isolated = InstanceLayout.IsIsolated(profiles.Get(id), _settings);
            var directory = Path.Combine(InstanceLayout.GameRoot(Root, id, isolated), "schematics");
            EnsureContained(directory);
            targets.Add(new(id, directory, isolated));
        }
        return targets;
    }

    public static IEnumerable<ProjectionPageEntry> Filter(IEnumerable<ProjectionPageEntry> entries, string? search, string? location, string? extension)
    {
        var query = search?.Trim() ?? "";
        return entries.Where(e => (query.Length == 0 || e.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase) || e.FilePath.Contains(query, StringComparison.CurrentCultureIgnoreCase))
            && (location is null || location == "global" && e.VersionId is null || location == "instances" && e.VersionId is not null || location == "version:" + e.VersionId)
            && (string.IsNullOrEmpty(extension) || string.Equals(Path.GetExtension(e.Name), extension, StringComparison.OrdinalIgnoreCase)));
    }

    public async Task<string> TransferAsync(ProjectionPageEntry source, ProjectionPageTarget target, bool move)
    {
        await FileGate.WaitAsync().ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                ValidateSource(source);
                var actual = Targets().FirstOrDefault(t => t.VersionId == target.VersionId)
                    ?? throw new InvalidOperationException("目标实例已经移除，请刷新列表。");
                if (!PlatformInfo.PathComparer.Equals(actual.Directory, target.Directory) || actual.Isolated != target.Isolated)
                    throw new InvalidOperationException("目标实例的隔离设置已改变，请重新选择目标。");
                EnsureContained(actual.Directory);
                if (move && PlatformInfo.PathComparer.Equals(Path.GetDirectoryName(source.FilePath), actual.Directory))
                    throw new InvalidOperationException("投影已经位于目标目录，无需移动。");
                var operationSettings = new LauncherSettings { DotMinecraft = Root, VersionIsolated = actual.Isolated };
                var library = new ProjectionLibrary(() => operationSettings);
                // Core chooses a new suffix on collisions; existing player files are never overwritten.
                return move ? library.MoveTo(source.FilePath, actual.VersionId) : library.CopyTo(source.FilePath, actual.VersionId);
            }).ConfigureAwait(false);
        }
        finally { FileGate.Release(); }
    }

    public async Task DeleteAsync(ProjectionPageEntry source)
    {
        await FileGate.WaitAsync().ConfigureAwait(false);
        try { await Task.Run(() => { ValidateSource(source); new ProjectionLibrary(() => _settings).Delete(source.FilePath); }).ConfigureAwait(false); }
        finally { FileGate.Release(); }
    }

    private void ValidateSource(ProjectionPageEntry source)
    {
        EnsureContained(source.FilePath);
        if (!Scan().Entries.Any(e => PlatformInfo.PathComparer.Equals(e.FilePath, source.FilePath)))
            throw new InvalidOperationException("源投影不再属于当前投影库，请刷新列表。");
        VerifyUnchanged(source.FilePath, source.SizeBytes, source.ModifiedUtc);
    }
    public static void VerifyUnchanged(string path, long length, DateTime modifiedUtc)
    {
        var file = new FileInfo(path);
        if (!file.Exists) throw new FileNotFoundException("投影文件已不存在。", path);
        if ((file.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("不能修改符号链接投影，请在文件管理器中处理。");
        if (file.Length != length || file.LastWriteTimeUtc != modifiedUtc) throw new IOException("投影自选中后已被其他程序修改，请刷新并重新确认。");
    }
    private void EnsureContained(string path)
    {
        var full = Path.GetFullPath(path);
        var relative = Path.GetRelativePath(Root, full);
        if (Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new IOException("投影路径超出当前游戏目录。");
        for (var part = full; !PlatformInfo.PathComparer.Equals(part, Root); part = Path.GetDirectoryName(part)!)
        {
            if ((File.Exists(part) || System.IO.Directory.Exists(part)) && (File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("投影路径包含符号链接，请在文件管理器中处理。");
        }
    }
    private void ValidateProfiles()
    {
        var file = Path.Combine(Root, "starcloud", "version-settings.json");
        if (!File.Exists(file)) return;
        using var json = JsonDocument.Parse(File.ReadAllText(file));
        if (json.RootElement.ValueKind != JsonValueKind.Object) throw new InvalidDataException("实例档案格式错误，无法可靠确定投影目标。");
        if (!json.RootElement.TryGetProperty("profiles", out var profiles)) return;
        if (profiles.ValueKind != JsonValueKind.Object) throw new InvalidDataException("实例 profiles 必须为对象。");
        foreach (var item in profiles.EnumerateObject())
            if (item.Value.ValueKind != JsonValueKind.Null) _ = item.Value.Deserialize<VersionProfile>();
    }
    public static bool Supported(string path) => Path.GetExtension(path).ToLowerInvariant() is ".litematic" or ".nbt" or ".schematic" or ".schem";
    public static void Reveal(string path)
    {
        PlatformShell.RevealFile(path);
    }

    public static void SaveMetadata(ProjectionInfo source, string name, string author, string description)
    {
        var path = Path.GetFullPath(source.FilePath);
        var stamp = new FileInfo(path);
        var length = stamp.Length;
        var modified = stamp.LastWriteTimeUtc;
        if (length != source.FileSizeBytes || stamp.LastWriteTime != source.ModifiedAt)
            throw new IOException("投影内容已改变，请重新选择文件。");
        VerifyUnchanged(path, length, modified);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.Copy(path, temporary, false);
            new ProjectionService(() => new LauncherSettings()).UpdateMetadata(temporary, name, author, description);
            VerifyUnchanged(path, length, modified);
            File.Move(temporary, path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    public static void Export(ProjectionInfo source, string destination, bool toLitematic, bool overwrite) =>
        Export(source, destination, toLitematic ? ProjectionFormat.Litematic : ProjectionFormat.StructureNbt, overwrite);

    public static void Export(ProjectionInfo source, string destination, ProjectionFormat target, bool overwrite)
    {
        if (!ProjectionService.CanConvert(target))
            throw new InvalidOperationException("目标格式不支持转换");
        var sourceFile = new FileInfo(source.FilePath);
        if (!sourceFile.Exists || sourceFile.Length != source.FileSizeBytes || sourceFile.LastWriteTime != source.ModifiedAt)
            throw new IOException("源投影自选中后已改变，请重新选择文件。");
        if (!ProjectionService.CanConvert(source.Format))
            throw new InvalidOperationException("源格式只读，不能转换");
        var path = Path.GetFullPath(destination);
        if (PlatformInfo.PathComparer.Equals(path, Path.GetFullPath(source.FilePath))) throw new IOException("转换结果不能覆盖源投影。");
        if (File.Exists(path) && !overwrite) throw new IOException("目标文件已经存在，请选择新名称或确认覆盖。");
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var service = new ProjectionService(() => new LauncherSettings());
            switch (target)
            {
                case ProjectionFormat.Litematic: service.ConvertToLitematic(source.FilePath, temporary); break;
                case ProjectionFormat.StructureNbt: service.ConvertToStructureNbt(source.FilePath, temporary); break;
                case ProjectionFormat.SpongeSchem: service.ConvertToSpongeSchem(source.FilePath, temporary); break;
                default: throw new InvalidOperationException("目标格式不支持转换");
            }
            File.Move(temporary, path, overwrite);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
