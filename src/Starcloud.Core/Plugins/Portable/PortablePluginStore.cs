// 跨端声明式插件（.scplug）安装/枚举/卸载/状态：docs/plugin-spec.md。
//
// 安全边界：zip 条目路径穿越、符号链接、条目数/单文件/总解压量上限；清单校验
// 不通过直接拒绝安装。平台/版本不兼容的包允许安装（方便一份包拷来拷去），
// 但 Validation.Runnable=false，界面标记不可运行。

using System.IO.Compression;
using System.Text.Json;
using Starcloud.Core.Services;

namespace Starcloud.Core.Plugins.Portable;

public sealed record PortableInstalledPlugin(
    PortablePluginManifest Manifest,
    string Directory,
    PortablePluginValidation Validation,
    bool Enabled);

public sealed class PortablePluginStore
{
    private const long MaxEntryBytes = 16L * 1024 * 1024;
    private const long MaxTotalBytes = 64L * 1024 * 1024;
    private const int MaxEntries = 2000;
    private const int MaxManifestBytes = 256 * 1024;

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private readonly object _gate = new();

    public PortablePluginStore(PortableHostPlatform host, Version launcherVersion,
        string? pluginsRoot = null, string? dataRoot = null)
    {
        Host = host;
        LauncherVersion = launcherVersion;
        PluginsRoot = pluginsRoot ?? LauncherPaths.PluginPortableDir;
        DataRoot = dataRoot ?? LauncherPaths.PluginDataDir;
    }

    public PortableHostPlatform Host { get; }
    public Version LauncherVersion { get; }
    public string PluginsRoot { get; }
    public string DataRoot { get; }

    private string StateFilePath => Path.Combine(PluginsRoot, "portable-state.json");

    // ── 查询 ────────────────────────────────────────────────────────────

    public IReadOnlyList<PortableInstalledPlugin> List()
    {
        lock (_gate)
        {
            if (!Directory.Exists(PluginsRoot)) return [];
            var enabled = LoadEnabled();
            var list = new List<PortableInstalledPlugin>();
            foreach (var dir in Directory.EnumerateDirectories(PluginsRoot))
            {
                var name = Path.GetFileName(dir);
                if (name.StartsWith('.')) continue;
                var manifestPath = Path.Combine(dir, "manifest.json");
                if (!File.Exists(manifestPath)) continue;
                try
                {
                    var manifest = PortablePluginManifest.Parse(File.ReadAllText(manifestPath));
                    var validation = manifest.Validate(Host, LauncherVersion);
                    list.Add(new PortableInstalledPlugin(manifest, dir, validation,
                        enabled.TryGetValue(manifest.Id, out var on) ? on : true));
                }
                catch
                {
                    // 坏包跳过；插件页只展示可解析的条目（安装入口会给出错误信息）
                }
            }
            return list.OrderBy(p => p.Manifest.Name, StringComparer.CurrentCulture).ToArray();
        }
    }

    public PortableInstalledPlugin? Get(string id)
    {
        if (!PortablePluginSpec.IdPattern().IsMatch(id)) return null;
        lock (_gate)
        {
            var dir = Path.Combine(PluginsRoot, id);
            var manifestPath = Path.Combine(dir, "manifest.json");
            if (!File.Exists(manifestPath)) return null;
            var manifest = PortablePluginManifest.Parse(File.ReadAllText(manifestPath));
            var validation = manifest.Validate(Host, LauncherVersion);
            var enabled = LoadEnabled();
            return new PortableInstalledPlugin(manifest, dir, validation,
                enabled.TryGetValue(id, out var on) ? on : true);
        }
    }

    // ── 安装 / 卸载 ─────────────────────────────────────────────────────

    public PortableInstalledPlugin InstallFromFile(string packagePath)
    {
        using var stream = File.OpenRead(packagePath);
        return Install(stream, Path.GetFileName(packagePath));
    }

    public PortableInstalledPlugin Install(Stream stream, string sourceName)
    {
        lock (_gate)
        {
            Directory.CreateDirectory(PluginsRoot);
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
            var entries = ValidateEntries(zip);

            var manifestEntry = FindManifest(zip, entries);
            using (var reader = new StreamReader(manifestEntry.Open()))
            {
                var json = reader.ReadToEnd();
                if (json.Length > MaxManifestBytes)
                    throw new InvalidDataException("manifest.json 超过 256 KB");
                var manifest = PortablePluginManifest.Parse(json);
                var validation = manifest.Validate(Host, LauncherVersion);
                if (!validation.Ok)
                    throw new InvalidDataException("插件清单无效：" + string.Join("；", validation.Errors));

                var staging = Path.Combine(PluginsRoot, ".install-" + Guid.NewGuid().ToString("N"));
                var target = Path.Combine(PluginsRoot, manifest.Id);
                Directory.CreateDirectory(staging);
                try
                {
                    Extract(zip, entries, manifestEntry, staging);
                    Directory.CreateDirectory(Path.Combine(DataRoot, manifest.Id));
                    var old = Path.Combine(PluginsRoot, ".old-" + Guid.NewGuid().ToString("N"));
                    if (Directory.Exists(target))
                    {
                        Directory.Move(target, old);
                    }
                    Directory.Move(staging, target);
                    if (Directory.Exists(old))
                    {
                        try { Directory.Delete(old, true); } catch { }
                    }
                    SetEnabledInternal(manifest.Id, true);
                    var enabled = LoadEnabled();
                    return new PortableInstalledPlugin(manifest, target, validation,
                        enabled.TryGetValue(manifest.Id, out var on) ? on : true);
                }
                catch
                {
                    try { if (Directory.Exists(staging)) Directory.Delete(staging, true); } catch { }
                    throw;
                }
            }
        }
    }

    public void Uninstall(string id)
    {
        if (!PortablePluginSpec.IdPattern().IsMatch(id)) return;
        lock (_gate)
        {
            var target = Path.Combine(PluginsRoot, id);
            var data = Path.Combine(DataRoot, id);
            if (Directory.Exists(target)) Directory.Delete(target, true);
            if (Directory.Exists(data)) Directory.Delete(data, true);
            var enabled = LoadEnabled();
            if (enabled.Remove(id)) SaveEnabled(enabled);
        }
    }

    public void SetEnabled(string id, bool enabled)
    {
        lock (_gate)
        {
            SetEnabledInternal(id, enabled);
        }
    }

    private void SetEnabledInternal(string id, bool enabled)
    {
        var map = LoadEnabled();
        map[id] = enabled;
        SaveEnabled(map);
    }

    // ── 插件自身状态 ────────────────────────────────────────────────────

    public bool GetState(string id, string key, bool fallback)
    {
        if (!PortablePluginSpec.IdPattern().IsMatch(id)) return fallback;
        lock (_gate)
        {
            var state = LoadState(id);
            return state.TryGetValue(key, out var v) ? v : fallback;
        }
    }

    public void SetState(string id, string key, bool value)
    {
        if (!PortablePluginSpec.IdPattern().IsMatch(id)) return;
        lock (_gate)
        {
            var dir = Path.Combine(DataRoot, id);
            Directory.CreateDirectory(dir);
            var state = LoadState(id);
            state[key] = value;
            File.WriteAllText(Path.Combine(dir, "state.json"), JsonSerializer.Serialize(state, Json));
        }
    }

    private Dictionary<string, bool> LoadState(string id)
    {
        var file = Path.Combine(DataRoot, id, "state.json");
        if (File.Exists(file))
        {
            try
            {
                return JsonSerializer.Deserialize<Dictionary<string, bool>>(File.ReadAllText(file), Json) ?? [];
            }
            catch
            {
                return [];
            }
        }
        // 旧版鸿蒙包把 state.json 放在插件目录内：迁移读取一次。
        var legacy = Path.Combine(PluginsRoot, id, "state.json");
        if (File.Exists(legacy))
        {
            try
            {
                return JsonSerializer.Deserialize<Dictionary<string, bool>>(File.ReadAllText(legacy), Json) ?? [];
            }
            catch
            {
                return [];
            }
        }
        return [];
    }

    private Dictionary<string, bool> LoadEnabled()
    {
        try
        {
            return File.Exists(StateFilePath)
                ? JsonSerializer.Deserialize<Dictionary<string, bool>>(File.ReadAllText(StateFilePath), Json) ?? []
                : [];
        }
        catch
        {
            return [];
        }
    }

    private void SaveEnabled(Dictionary<string, bool> map)
    {
        Directory.CreateDirectory(PluginsRoot);
        File.WriteAllText(StateFilePath, JsonSerializer.Serialize(map, Json));
    }

    // ── zip 安全 ────────────────────────────────────────────────────────

    private static List<ZipArchiveEntry> ValidateEntries(ZipArchive zip)
    {
        var entries = new List<ZipArchiveEntry>();
        long total = 0;
        foreach (var entry in zip.Entries)
        {
            var name = Normalize(entry.FullName);
            if (name.Length == 0) continue;
            if (name.StartsWith('/') || name.Contains(':'))
                throw new InvalidDataException($"插件包含非法路径：{entry.FullName}");
            var parts = name.Split('/');
            if (parts.Any(p => p == ".."))
                throw new InvalidDataException($"插件包含路径穿越：{entry.FullName}");
            if (entries.Count >= MaxEntries)
                throw new InvalidDataException("插件条目数超过 2000");
            if ((entry.ExternalAttributes >> 16 & 0xF000) == 0xA000)
                throw new InvalidDataException($"插件包含符号链接：{entry.FullName}");
            if (entry.Length > MaxEntryBytes)
                throw new InvalidDataException($"插件包含超大文件：{entry.FullName}");
            total += entry.Length;
            if (total > MaxTotalBytes)
                throw new InvalidDataException("插件解压总量超过 64 MB");
            entries.Add(entry);
        }
        return entries;
    }

    private static ZipArchiveEntry FindManifest(ZipArchive zip, List<ZipArchiveEntry> entries)
    {
        ZipArchiveEntry? root = null;
        foreach (var e in entries)
        {
            if (Normalize(e.FullName) == "manifest.json") root = e;
        }
        if (root is not null) return root;
        // 兼容“唯一顶层目录”布局：所有条目都在同一个目录下，且其中有 manifest.json
        var top = entries.Select(e => Normalize(e.FullName).Split('/')[0]).Distinct().ToArray();
        if (top.Length == 1)
        {
            var nested = $"{top[0]}/manifest.json";
            foreach (var e in entries)
            {
                if (Normalize(e.FullName) == nested) return e;
            }
        }
        throw new InvalidDataException("不是有效的跨端插件包（根下缺少 manifest.json）");
    }

    private static void Extract(ZipArchive zip, List<ZipArchiveEntry> entries,
        ZipArchiveEntry manifestEntry, string target)
    {
        var baseName = Normalize(manifestEntry.FullName);
        var prefix = baseName == "manifest.json" ? "" : baseName[..^"manifest.json".Length];
        foreach (var entry in entries)
        {
            var name = Normalize(entry.FullName);
            if (!name.StartsWith(prefix, StringComparison.Ordinal)) continue;
            var rel = name[prefix.Length..];
            if (rel.Length == 0 || rel.EndsWith('/')) continue;
            var dest = Path.GetFullPath(Path.Combine(target, rel));
            if (!dest.StartsWith(Path.GetFullPath(target) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"插件条目越界：{entry.FullName}");
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            using var input = entry.Open();
            using var output = File.Create(dest);
            input.CopyTo(output);
        }
    }

    private static string Normalize(string name) => name.Replace('\\', '/').TrimStart('/');
}
