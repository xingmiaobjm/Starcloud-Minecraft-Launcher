using System.Text.Json;
using Starcloud.App.ViewModels;
using Starcloud.Core.Services;

namespace Starcloud.App.Services;

/// <summary>The exact source displayed by the confirmation, never a replacement version model.</summary>
public sealed record LocalVersionOperationSource(string Root, string Id, bool Isolated,
    DateTime CreatedUtc, string Definition, string? Profiles)
{
    public string Directory => Path.Combine(Root, "versions", Id);
}

/// <summary>Preconditions and result checks for the retained Core instance operations.</summary>
public static class LocalVersionOperations
{
    public static LocalVersionOperationSource Capture(LocalVersionItem item, LauncherSettings settings)
        => Capture(item.RootDirectory, item.Id, item.Isolated, settings);

    private static LocalVersionOperationSource Capture(string rootDirectory, string id, bool isolated, LauncherSettings settings)
    {
        ValidateName(id);
        var root = Path.GetFullPath(rootDirectory);
        if (!PlatformInfo.PathComparer.Equals(root, Path.GetFullPath(settings.DotMinecraft)))
            throw new InvalidOperationException("游戏目录已改变，请刷新版本列表。");
        var directory = Path.Combine(root, "versions", id);
        RejectLinkedAncestors(directory, root);
        RejectLinkedTree(directory);
        RejectLinkedAncestors(Path.Combine(root, "starcloud"), root);
        var profilePath = Path.Combine(root, "starcloud", "version-settings.json");
        RejectLinkIfPresent(profilePath);
        // Core.Save uses this fixed temporary name. Never truncate somebody else's file/link.
        RequireAbsent(profilePath + ".tmp");
        var profiles = File.Exists(profilePath) ? File.ReadAllText(profilePath) : null;
        ValidateProfiles(profiles);
        var store = new InstanceSettingsStore(root);
        if (InstanceLayout.IsIsolated(store.Get(id), settings) != isolated)
            throw new InvalidOperationException("隔离设置已改变，请刷新版本列表。");
        var jsonPath = Path.Combine(directory, id + ".json");
        var definition = File.ReadAllText(jsonPath);
        using var json = ReadDefinition(definition, id);
        if ((File.GetAttributes(jsonPath) & FileAttributes.ReadOnly) != 0)
            throw new IOException("版本 JSON 为只读，无法安全更新版本 ID。");
        // The Core guard is intentionally tolerant. Corrupt/unreadable session files must not
        // become permission to rename a potentially running instance.
        var stateDirectory = Path.Combine(root, "starcloud");
        if (System.IO.Directory.Exists(stateDirectory))
            foreach (var path in System.IO.Directory.EnumerateFiles(stateDirectory, "game-session-*.json"))
            {
                RejectLinkIfPresent(path);
                if (JsonSerializer.Deserialize<GameSessionLock>(File.ReadAllText(path)) is not { Pid: > 0 } session ||
                    string.IsNullOrWhiteSpace(session.VersionId))
                    throw new InvalidDataException("游戏运行记录无效，无法确认游戏已停止。");
            }
        if (GameSessionGuard.IsAnyGameAlive(root))
            throw new InvalidOperationException("此游戏目录有正在运行的游戏，请全部关闭后再操作版本。");
        return new(root, id, isolated, System.IO.Directory.GetCreationTimeUtc(directory), definition, profiles);
    }

    public static void ValidateName(string name)
    {
        if (!InstanceLayout.IsValidVersionId(name) || name != name.Trim() || name.EndsWith('.') ||
            name.Length > 200 || name.Any(char.IsControl))
            throw new ArgumentException("版本名不能为空，不能含路径符号、控制字符、首尾空格或结尾句点（最长 200 字符）。");
        var stem = name.Split('.')[0].TrimEnd(' ');
        if (new[] { "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$" }.Contains(stem, StringComparer.OrdinalIgnoreCase) ||
            (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.OrdinalIgnoreCase) ||
                stem.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)) && "123456789¹²³".Contains(stem[3])))
            throw new ArgumentException("版本名不能使用 Windows 保留设备名。");
    }

    public static void Apply(LocalVersionOperationSource source, LauncherSettings settings, string newId,
        bool copy, bool copyContent, bool confirmed)
    {
        if (!confirmed) throw new InvalidOperationException("版本文件操作必须明确确认。");
        ValidateName(newId);
        if (string.Equals(source.Id, newId, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("新版本名必须与原名不同（也不支持仅修改大小写）。");
        if (copyContent && (!copy || !source.Isolated))
            throw new InvalidOperationException("只有复制隔离实例时才能复制隔离内容。");

        // Re-read everything after confirmation, including isolation, links, metadata and liveness.
        var current = Capture(source.Root, source.Id, source.Isolated, settings);
        if (current != source) throw new IOException("源版本或版本档案已改变，请刷新后重新确认。");
        var versions = Path.Combine(source.Root, "versions");
        var target = Path.Combine(versions, newId);
        RequireAbsent(target);
        if (System.IO.Directory.EnumerateFileSystemEntries(versions)
            .Any(p => string.Equals(Path.GetFileName(p), newId, StringComparison.OrdinalIgnoreCase)))
            throw new IOException("目标名称已被文件或版本占用。");
        if (source.Profiles is { } profiles)
        {
            using var parsed = JsonDocument.Parse(profiles);
            if (parsed.RootElement.GetProperty("profiles").EnumerateObject()
                .Any(p => string.Equals(p.Name, newId, StringComparison.OrdinalIgnoreCase)))
                throw new IOException("目标名称已被实例档案占用，请先处理原档案。");
        }
        if (!copy)
        {
            // These files would collide *inside* the moved source even though target is absent.
            RequireAbsent(Path.Combine(source.Directory, newId + ".json"));
            RequireAbsent(Path.Combine(source.Directory, newId + ".jar"));
            RejectDependents(source);
        }
        var store = new InstanceSettingsStore(source.Root);
        var profile = JsonSerializer.Deserialize<VersionProfile>(JsonSerializer.Serialize(store.Get(source.Id)))!;
        if (copy)
        {
            // Original InstanceActions semantics: independent profile, last-play/icon reset.
            profile.LastPlayedAt = null;
            profile.IconPath = null;
        }
        try
        {
            if (!copy) DetachDefinitionForRename(source);
            if (copy) InstanceLayout.CopyInstance(source.Root, source.Id, newId, copyContent);
            else InstanceLayout.RenameInstance(source.Root, source.Id, newId);

            // Core.PatchJsonId catches write errors. Do not report a silent failure as success.
            using var result = ReadDefinition(File.ReadAllText(Path.Combine(target, newId + ".json")), newId);
            if (copy)
            {
                store.Set(newId, profile);
                store.Save();
            }
            else store.RenameKey(source.Id, newId);
        }
        catch (Exception error)
        {
            // Core has no transaction/rollback contract. Never delete a partially written directory
            // or attempt a reverse rename that could touch a concurrently created version.
            throw new IOException($"操作未完整完成，部分文件可能已改变。请检查源目录 {source.Directory}、目标目录 {target} 和实例档案；不要直接重试。{error.Message}", error);
        }
    }

    private static void DetachDefinitionForRename(LocalVersionOperationSource source)
    {
        // A regular file can be a hard link: reparse-point checks alone cannot protect its other
        // names from Core.PatchJsonId's in-place write. Atomically replace only this directory
        // entry with a private file before asking Core to rename/patch it.
        var path = Path.Combine(source.Directory, source.Id + ".json");
        var temporary = Path.Combine(source.Directory, ".starcloud-rename-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream)) writer.Write(source.Definition);
            File.Move(temporary, path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static JsonDocument ReadDefinition(string text, string id)
    {
        var doc = JsonDocument.Parse(text);
        try
        {
            var obj = doc.RootElement;
            if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty("id", out var value) ||
                value.ValueKind != JsonValueKind.String || value.GetString() != id)
                throw new InvalidDataException("版本 JSON 的 ID 与目录不符，已取消操作。");
            if (obj.EnumerateObject().GroupBy(p => p.Name).Any(g => g.Count() != 1))
                throw new InvalidDataException("版本 JSON 含重复字段，已取消操作。");
            foreach (var key in new[] { "inheritsFrom", "jar", "starcloudBaseVersion" })
                if (obj.TryGetProperty(key, out value) && value.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
                    throw new InvalidDataException($"版本 JSON 的 {key} 字段无效。");
            return doc;
        }
        catch { doc.Dispose(); throw; }
    }

    private static void ValidateProfiles(string? text)
    {
        if (text is null) return;
        using var doc = JsonDocument.Parse(text);
        var obj = doc.RootElement;
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty("profiles", out var profiles) || profiles.ValueKind != JsonValueKind.Object ||
            (obj.TryGetProperty("version", out var version) && (!version.TryGetInt32(out var number) || number != 1)))
            throw new InvalidDataException("实例档案结构无效或格式较新，已保留原文件。");
        if (obj.EnumerateObject().GroupBy(p => p.Name).Any(g => g.Count() != 1) ||
            profiles.EnumerateObject().GroupBy(p => p.Name).Any(g => g.Count() != 1))
            throw new InvalidDataException("实例档案含重复键，已取消操作。");
        var known = JsonSerializer.SerializeToElement(new VersionProfile()).EnumerateObject().Select(p => p.Name).ToHashSet();
        foreach (var entry in profiles.EnumerateObject())
        {
            if (entry.Value.ValueKind == JsonValueKind.Null) continue;
            if (entry.Value.ValueKind != JsonValueKind.Object || entry.Value.EnumerateObject().Any(p => !known.Contains(p.Name)))
                throw new InvalidDataException("实例档案含未识别字段，当前 Core 保存会丢失这些数据，已取消操作。");
            if (entry.Value.EnumerateObject().GroupBy(p => p.Name).Any(g => g.Count() != 1))
                throw new InvalidDataException("实例档案含重复字段，已取消操作。");
            _ = entry.Value.Deserialize<VersionProfile>(); // Core.Load otherwise silently resets corrupt profiles.
        }
        if (obj.EnumerateObject().Any(p => p.Name is not ("version" or "profiles")))
            throw new InvalidDataException("实例档案含未识别数据，已取消操作。");
    }

    private static void RejectDependents(LocalVersionOperationSource source)
    {
        foreach (var directory in System.IO.Directory.EnumerateDirectories(Path.Combine(source.Root, "versions")))
        {
            RejectLinkIfPresent(directory);
            var id = Path.GetFileName(directory);
            var path = Path.Combine(directory, id + ".json");
            RejectLinkIfPresent(path);
            if (!File.Exists(path)) continue;
            using var doc = ReadDefinition(File.ReadAllText(path), id);
            foreach (var key in new[] { "inheritsFrom", "jar" })
                if (doc.RootElement.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String &&
                    string.Equals(value.GetString(), source.Id, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"版本 {id} 的 {key} 引用此版本。当前 Core 不会迁移引用，已取消重命名。");
        }
    }

    private static void RejectLinkedTree(string directory)
    {
        foreach (var path in System.IO.Directory.EnumerateFileSystemEntries(directory))
        {
            var attrs = File.GetAttributes(path);
            if ((attrs & FileAttributes.ReparsePoint) != 0) throw new IOException($"版本含链接，请在文件管理器中处理：{path}");
            if ((attrs & FileAttributes.Directory) != 0) RejectLinkedTree(path);
        }
    }

    private static void RejectLinkedAncestors(string path, string root)
    {
        // 只检查到游戏目录为止：macOS 上 /var、/tmp 等系统目录本身是符号链接，
        // 继续向上会误伤所有位于临时目录/符号链接路径下的合法游戏目录。
        var stop = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        for (var directory = new DirectoryInfo(path); directory is not null; directory = directory.Parent)
        {
            RejectLinkIfPresent(directory.FullName);
            var current = directory.FullName.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (PlatformInfo.PathComparer.Equals(current, stop)) break;
        }
    }

    private static void RejectLinkIfPresent(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException($"不能操作链接路径：{path}");
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
    }

    private static void RequireAbsent(string path)
    {
        try { _ = File.GetAttributes(path); }
        catch (FileNotFoundException) { return; }
        catch (DirectoryNotFoundException) { return; }
        throw new IOException($"目标已存在（包括文件或链接）：{path}");
    }
}
