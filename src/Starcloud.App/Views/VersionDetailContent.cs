using Starcloud.App.ViewModels;
using Starcloud.Core.Services;

namespace Starcloud.App.Views;

public sealed record VersionDetailContentEntry(string Path, string Name, string Detail, bool Disabled, bool CanToggle, long Size, DateTime Modified);

/// <summary>Local content operations for one resolved instance, with no dependency on the global service graph.</summary>
public static class VersionDetailContent
{
    private static readonly string[] Directories = ["mods", "resourcepacks", "shaderpacks", "saves"];
    /// <summary>数据包分类：每个存档目录下的 datapacks 子目录，没有单一的实例级目录。</summary>
    public const int Datapacks = 4;
    public static string DirectoryFor(string gameRoot, int category) =>
        category == Datapacks
            ? Path.Combine(gameRoot, "saves")
            : Path.Combine(gameRoot, Directories[Math.Clamp(category, 0, 3)]);

    /// <summary>「打开目录」的落点：数据包优先进入第一个世界的 datapacks，否则退回存档根目录。</summary>
    public static string OpenDirectoryFor(string gameRoot, int category)
    {
        if (category != Datapacks) return DirectoryFor(gameRoot, category);
        var saves = Path.Combine(gameRoot, "saves");
        if (Directory.Exists(saves))
            foreach (var world in Directory.EnumerateDirectories(saves))
            {
                var directory = Path.Combine(world, "datapacks");
                if (Directory.Exists(directory)) return directory;
            }
        return saves;
    }

    public static IReadOnlyList<VersionDetailContentEntry> Read(string gameRoot, int category, CancellationToken ct = default)
    {
        if (category == Datapacks) return ReadDatapacks(gameRoot, ct);
        var directory = DirectoryFor(gameRoot, category);
        if (!Directory.Exists(directory)) return [];
        var result = new List<VersionDetailContentEntry>();
        foreach (var path in category == 3 ? Directory.EnumerateDirectories(directory) : Directory.EnumerateFiles(directory))
        {
            ct.ThrowIfCancellationRequested();
            var disabled = path.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase);
            var enabledPath = disabled ? path[..^9] : path;
            if (category != 3 && !enabledPath.EndsWith(category == 0 ? ".jar" : ".zip", StringComparison.OrdinalIgnoreCase)) continue;
            if (category == 3)
            {
                result.Add(new(path, Path.GetFileName(path), "存档文件夹", false, false, 0, Directory.GetLastWriteTimeUtc(path)));
                continue;
            }
            var file = new FileInfo(path);
            var meta = category == 0 ? ModConflictService.Read(path) : null;
            var title = string.IsNullOrWhiteSpace(meta?.ModName) ? file.Name : meta.ModName;
            var details = meta is null ? file.Name : $"{file.Name} · {meta.ModVersion ?? "版本未知"} · {meta.Loader}";
            if (meta?.Error is { } error) details += $" · 无法解析：{error}";
            result.Add(new(path, title!, details + (disabled ? " · 已停用" : ""), disabled, true, file.Length, file.LastWriteTimeUtc));
        }
        return result.OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    /// <summary>汇总所有存档的 datapacks：数据包是每个世界独立的，界面里用「世界名 · 文件名」区分。</summary>
    private static IReadOnlyList<VersionDetailContentEntry> ReadDatapacks(string gameRoot, CancellationToken ct)
    {
        var saves = Path.Combine(gameRoot, "saves");
        if (!Directory.Exists(saves)) return [];
        var result = new List<VersionDetailContentEntry>();
        foreach (var world in Directory.EnumerateDirectories(saves))
        {
            ct.ThrowIfCancellationRequested();
            var directory = Path.Combine(world, "datapacks");
            if (!Directory.Exists(directory)) continue;
            foreach (var path in Directory.EnumerateFiles(directory))
            {
                ct.ThrowIfCancellationRequested();
                var disabled = path.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase);
                var enabledPath = disabled ? path[..^9] : path;
                if (!enabledPath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) continue;
                var file = new FileInfo(path);
                var worldName = Path.GetFileName(world);
                result.Add(new(path, file.Name,
                    $"世界 {worldName}" + (disabled ? " · 已停用" : ""),
                    disabled, true, file.Length, file.LastWriteTimeUtc));
            }
        }
        return result.OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    /// <summary>在文件系统修改前复核实例目录仍与界面一致（隔离设置未变）。</summary>
    public static void EnsureRootUnchanged(LocalVersionItem item, LauncherSettings settings, string expectedGameRoot)
    {
        var profile = new InstanceSettingsStore(item.RootDirectory).Get(item.Id);
        var currentRoot = InstanceLayout.GameRoot(item.RootDirectory, item.Id, InstanceLayout.IsIsolated(profile, settings), profile);
        if (!PlatformInfo.PathComparer.Equals(Path.GetFullPath(currentRoot), Path.GetFullPath(expectedGameRoot)))
            throw new InvalidOperationException("隔离设置已改变，请刷新内容列表。");
    }

    public static string Toggle(LocalVersionItem item, LauncherSettings settings, string expectedGameRoot, int category, VersionDetailContentEntry entry)
    {
        if (category is < 0 or > Datapacks || !entry.CanToggle) throw new InvalidOperationException("此内容不支持启停。");
        var path = ValidateMutation(item, settings, expectedGameRoot, category, entry);
        var target = entry.Disabled ? path[..^9] : path + ".disabled";
        File.Move(path, target); // Never overwrite a colliding enabled/disabled copy.
        return target;
    }

    public static void Delete(LocalVersionItem item, LauncherSettings settings, string expectedGameRoot, int category, VersionDetailContentEntry entry, bool confirmed)
    {
        if (!confirmed) throw new InvalidOperationException("删除内容文件必须明确确认。");
        if (category is < 0 or > Datapacks || !entry.CanToggle) throw new InvalidOperationException("此内容不支持删除。");
        var path = ValidateMutation(item, settings, expectedGameRoot, category, entry);
        File.Delete(path); // Only the selected file, including its exact .disabled suffix.
    }

    private static string ValidateMutation(LocalVersionItem item, LauncherSettings settings, string expectedGameRoot, int category, VersionDetailContentEntry entry)
    {
        // Re-read isolation and liveness immediately before the filesystem mutation.
        var profile = new InstanceSettingsStore(item.RootDirectory).Get(item.Id);
        var currentRoot = InstanceLayout.GameRoot(item.RootDirectory, item.Id, InstanceLayout.IsIsolated(profile, settings), profile);
        if (!PlatformInfo.PathComparer.Equals(Path.GetFullPath(currentRoot), Path.GetFullPath(expectedGameRoot)))
            throw new InvalidOperationException("隔离设置已改变，请刷新内容列表。");
        if (GameSessionGuard.IsAnyGameAlive(item.RootDirectory)) throw new InvalidOperationException("游戏正在运行，请关闭游戏后再修改内容。");
        var directory = Path.GetFullPath(category == Datapacks
            ? DatapackDirectoryOf(currentRoot, entry.Path)
            : DirectoryFor(currentRoot, category));
        var path = Path.GetFullPath(entry.Path);
        if (!PlatformInfo.PathComparer.Equals(Path.GetDirectoryName(path), directory))
            throw new InvalidOperationException("内容路径超出当前分类目录。");
        // 只检查到游戏目录为止：macOS 上 /var、/tmp 等系统目录本身是符号链接，
        // 继续向上会误伤所有位于临时目录/符号链接路径下的合法游戏目录。
        var rootFull = Path.GetFullPath(currentRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        for (var ancestor = new DirectoryInfo(directory); ancestor is not null; ancestor = ancestor.Parent)
        {
            if ((ancestor.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("链接目录中的内容请在文件管理器中处理。");
            var full = ancestor.FullName.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (PlatformInfo.PathComparer.Equals(full, rootFull)) break;
        }
        var info = new FileInfo(path);
        if (!info.Exists || info.Length != entry.Size || info.LastWriteTimeUtc != entry.Modified || (info.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("文件已改变或为链接，请刷新后重试。");
        var disabled = path.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase);
        var enabledPath = disabled ? path[..^9] : path;
        if (disabled != entry.Disabled || !enabledPath.EndsWith(category == 0 ? ".jar" : ".zip", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("文件类型或启停状态无效。");
        return path;
    }

    /// <summary>数据包必须位于 saves/&lt;world&gt;/datapacks 下，世界目录也必须直接挂在 saves 下。</summary>
    private static string DatapackDirectoryOf(string gameRoot, string path)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (directory is null || !string.Equals(Path.GetFileName(directory), "datapacks", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("数据包路径不在世界的 datapacks 目录内。");
        var world = Path.GetDirectoryName(directory);
        var saves = Path.GetFullPath(Path.Combine(gameRoot, "saves"));
        if (world is null || !PlatformInfo.PathComparer.Equals(Path.GetFullPath(Path.GetDirectoryName(world) ?? ""), saves))
            throw new InvalidOperationException("数据包路径不在存档目录内。");
        return directory;
    }
}
