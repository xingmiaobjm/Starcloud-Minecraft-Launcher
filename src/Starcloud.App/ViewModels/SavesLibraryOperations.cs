using System.IO.Compression;
using Starcloud.Core.Services;

namespace Starcloud.App.ViewModels;

/// <summary>Page-local guards around the preserved Core save APIs. No launcher settings are written here.</summary>
public sealed class SavesLibraryOperations(ManifestService manifest)
{
    private readonly SaveService _saves = new();

    public SavesLibrarySnapshot Scan(LauncherSettings settings)
    {
        var root = Path.GetFullPath(settings.DotMinecraft);
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException($"游戏目录不存在：{root}");
        var library = new SaveLibraryService(manifest, _saves);
        var saves = library.ListAll(root, settings)
            .OrderByDescending(s => s.LastPlayed ?? DateTime.MinValue).ToArray();
        return new(root, saves, library.ListVersionIds(root));
    }

    public static string WorldDirectory(LauncherSettings settings, SaveInfo save)
    {
        var root = Path.GetFullPath(settings.DotMinecraft);
        if (!IsLeaf(save.FolderName)) throw new InvalidOperationException("存档文件夹名称无效。");
        if (save.Isolated && !InstanceLayout.IsValidVersionId(save.VersionId))
            throw new InvalidOperationException("存档所属版本无效。");
        var expected = save.Isolated ? InstanceLayout.GameRoot(root, save.VersionId, true) : root;
        if (!PlatformInfo.PathComparer.Equals(Path.GetFullPath(expected), Path.GetFullPath(save.GameRoot)))
            throw new InvalidOperationException("游戏目录已变化，请刷新存档列表后重试。");
        if (save.Isolated && !InstanceLayout.IsIsolated(new InstanceSettingsStore(root).Get(save.VersionId), settings))
            throw new InvalidOperationException("此版本的隔离设置已变化，请刷新存档列表后重试。");
        var world = Path.GetFullPath(Path.Combine(expected, "saves", save.FolderName));
        RejectLinkedAncestors(root, world);
        if (!Directory.Exists(world) || !File.Exists(Path.Combine(world, "level.dat")))
            throw new DirectoryNotFoundException($"存档已不存在：{world}");
        return world;
    }

    public static string SharedDirectory(LauncherSettings settings)
    {
        var root = Path.GetFullPath(settings.DotMinecraft);
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException($"游戏目录不存在：{root}");
        var saves = Path.Combine(root, "saves");
        RejectLinkedAncestors(root, saves);
        Directory.CreateDirectory(saves);
        return saves;
    }

    public string Backup(LauncherSettings settings, SaveInfo save)
    {
        PrepareReadOrDelete(settings, save);
        var backups = Path.Combine(save.GameRoot, "backups");
        RejectLinkedAncestors(Path.GetFullPath(settings.DotMinecraft), Path.GetFullPath(backups));
        return _saves.Backup(save.GameRoot, backups, save.FolderName);
    }

    public string Export(LauncherSettings settings, SaveInfo save, string destination, bool overwrite = false)
    {
        var world = PrepareReadOrDelete(settings, save);
        destination = Path.GetFullPath(destination);
        if (IsInside(world, destination)) throw new InvalidOperationException("请将分享包保存到此世界文件夹以外的位置。");
        if (File.Exists(destination) && !overwrite) throw new IOException("目标文件已存在，请确认覆盖后重试。");
        var parent = Path.GetDirectoryName(destination)!;
        Directory.CreateDirectory(parent);
        var temporary = Path.Combine(parent, ".starcloud-world-export-" + Guid.NewGuid().ToString("N") + ".zip");
        try
        {
            _saves.ExportForShare(save.GameRoot, save.FolderName, temporary);
            File.Move(temporary, destination, overwrite);
            return destination;
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    public string Import(LauncherSettings settings, string archivePath)
    {
        ValidateArchive(archivePath);
        var saves = SharedDirectory(settings);
        var staging = Path.Combine(Path.GetFullPath(settings.DotMinecraft), ".starcloud-save-import-" + Guid.NewGuid().ToString("N"));
        try
        {
            // Core extracts only into a private staging root; publication never overwrites a world.
            var imported = _saves.ImportShared(archivePath, staging);
            var source = Path.Combine(staging, "saves", imported);
            if (!File.Exists(Path.Combine(source, "level.dat"))) throw new InvalidDataException("分享包缺少 level.dat。");
            var folder = imported;
            for (var suffix = 2; Directory.Exists(Path.Combine(saves, folder)) || File.Exists(Path.Combine(saves, folder)); suffix++)
                folder = $"{imported}-{suffix}";
            Directory.Move(source, Path.Combine(saves, folder));
            return Path.Combine(saves, folder);
        }
        finally
        {
            if (Directory.Exists(staging))
            {
                // The staging path is an immediate child of the verified game root.
                RejectLinkedAncestors(Path.GetFullPath(settings.DotMinecraft), staging);
                RejectLinkedTree(staging);
                Directory.Delete(staging, true);
            }
        }
    }

    /// <summary>Call only after the page's original Delete / Cancel confirmation returns Primary.</summary>
    public void DeleteConfirmed(LauncherSettings settings, SaveInfo save)
    {
        PrepareReadOrDelete(settings, save);
        _saves.Delete(save.GameRoot, save.FolderName);
    }

    private static string PrepareReadOrDelete(LauncherSettings settings, SaveInfo save)
    {
        var world = WorldDirectory(settings, save);
        var root = Path.GetFullPath(settings.DotMinecraft);
        if (save.Isolated ? GameSessionGuard.IsVersionAlive(root, save.VersionId) : GameSessionGuard.IsAnyGameAlive(root))
            throw new InvalidOperationException("此存档所属的游戏仍在运行，请关闭游戏后再操作。");
        // A game launched outside this launcher may hold Minecraft's world lock.
        var sessionLock = Path.Combine(world, "session.lock");
        if (File.Exists(sessionLock))
        {
            using var probe = new FileStream(sessionLock, FileMode.Open, FileAccess.Read, FileShare.None);
        }
        RejectLinkedTree(world);
        return world;
    }

    private static void ValidateArchive(string archivePath)
    {
        using var archive = ZipFile.OpenRead(archivePath);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in archive.Entries)
        {
            var name = entry.FullName.Replace('\\', '/');
            var parts = name.TrimEnd('/').Split('/');
            if (name.StartsWith('/') || parts.Any(p => !IsLeaf(p)) || !names.Add(name.TrimEnd('/'))
                || ((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000)
                throw new InvalidDataException("分享包含有无效路径、重复文件或符号链接，未导入。");
        }
        if (!archive.Entries.Any(e => e.FullName == "level.dat"))
            throw new InvalidDataException("这不是有效的世界分享包：ZIP 根目录需要包含 level.dat。");
    }

    private static bool IsLeaf(string name) => !string.IsNullOrWhiteSpace(name) && name is not ("." or "..")
        && name.IndexOfAny(['/', '\\', ':']) < 0 && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

    private static bool IsInside(string root, string path) => path.StartsWith(Path.TrimEndingDirectorySeparator(root)
        + Path.DirectorySeparatorChar, PlatformInfo.IsWindows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static void RejectLinkedAncestors(string root, string target)
    {
        if (!PlatformInfo.PathComparer.Equals(root, target) && !IsInside(root, target))
            throw new InvalidOperationException("存档路径超出当前游戏目录。");
        for (var current = target; ; current = Path.GetDirectoryName(current)!)
        {
            RejectLink(current);
            if (PlatformInfo.PathComparer.Equals(current, root)) break;
        }
    }

    private static void RejectLink(string path)
    {
        if ((File.Exists(path) || Directory.Exists(path)) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidOperationException($"存档路径包含符号链接，请在文件管理器中处理：{path}");
    }

    private static void RejectLinkedTree(string root)
    {
        RejectLink(root);
        foreach (var entry in Directory.EnumerateFileSystemEntries(root))
        {
            RejectLink(entry);
            if (Directory.Exists(entry)) RejectLinkedTree(entry);
        }
    }
}

public sealed record SavesLibrarySnapshot(string Root, IReadOnlyList<SaveInfo> Saves, IReadOnlyList<string> VersionIds);
