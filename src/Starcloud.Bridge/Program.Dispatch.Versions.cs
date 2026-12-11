using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Starcloud.Core;
using Starcloud.Core.Models;
using Starcloud.Core.Plugins;
using Starcloud.Stellaria.Kernel;
using Starcloud.Core.Services;
using Starcloud.Core.Services.Lab;
using Starcloud.Core.Services.Multiplayer;
using Starcloud.Core.Services.Projection;

namespace Starcloud.Bridge;

public static partial class Program
{
    private static async Task<object?> DispatchVersionsAsync(TextWriter stdout, string method, JsonElement p)
    {
        switch (method)
        {
            case "versions.delete":
            {
                var versionId = p.GetProperty("versionId").GetString()!;
                if (!InstanceLayout.IsValidVersionId(versionId))
                    throw new Exception("非法版本 id");
                if (_installTask is { IsCompleted: false })
                    throw new Exception("安装进行中，暂不能删除版本");
                if (Sessions.Values.Any(s => s.VersionId == versionId && !s.HasExited))
                    throw new Exception("该版本正在运行，请先关闭游戏");

                var versionsRoot = Path.Combine(_settings.DotMinecraft, "versions");
                var dir = Path.Combine(versionsRoot, versionId);
                if (!Directory.Exists(dir))
                    throw new Exception($"版本目录不存在：{versionId}");

                // 被其它版本的 inheritsFrom 依赖 → 拒绝：删掉父版本会让加载器实例无法启动。
                foreach (var sub in Directory.EnumerateDirectories(versionsRoot))
                {
                    var otherId = Path.GetFileName(sub);
                    if (otherId == versionId) continue;
                    var json = Path.Combine(sub, otherId + ".json");
                    try
                    {
                        using var doc = JsonDocument.Parse(File.ReadAllText(json));
                        if (doc.RootElement.TryGetProperty("inheritsFrom", out var inh) &&
                            inh.ValueKind == JsonValueKind.String &&
                            inh.GetString() == versionId)
                            throw new Exception($"版本 {otherId} 依赖该版本（inheritsFrom），不能删除");
                    }
                    catch (JsonException) { /* 坏 JSON 不阻塞删除 */ }
                    catch (IOException) { /* 读不到就跳过 */ }
                }

                long freed = 0;
                try
                {
                    freed = new DirectoryInfo(dir)
                        .EnumerateFiles("*", SearchOption.AllDirectories)
                        .Sum(f => f.Length);
                }
                catch { /* 统计失败不影响删除 */ }

                Directory.Delete(dir, recursive: true);
                var wasDefault = _settings.LastVersion == versionId;
                if (wasDefault)
                {
                    _settings.LastVersion = null;
                    _settings.Save();
                }
                return new { deleted = true, freedBytes = freed, wasDefault };
            }

            case "versions.openFolder":
            {
                var versionId = p.GetProperty("versionId").GetString()!;
                if (!InstanceLayout.IsValidVersionId(versionId))
                    throw new Exception("非法版本 id");
                // 文件夹入口跟随实例根（Win 同款）：隔离实例各自持有一份，共享实例落在 .minecraft 下
                var kind = p.TryGetProperty("kind", out var ofKind) && ofKind.ValueKind == JsonValueKind.String
                    ? ofKind.GetString()
                    : null;
                string dir;
                if (kind is "saves" or "mods")
                {
                    var store = new InstanceSettingsStore(_settings.DotMinecraft);
                    var isolated = InstanceLayout.IsIsolated(store.Get(versionId), _settings);
                    var root = InstanceLayout.GameRoot(_settings.DotMinecraft, versionId, isolated);
                    dir = Path.Combine(root, kind);
                }
                else
                {
                    dir = Path.Combine(_settings.DotMinecraft, "versions", versionId);
                }
                Directory.CreateDirectory(dir);
                OpenFolder(dir);
                return new { ok = true, path = dir };
            }

            case "versions.setDefault":
            {
                var versionId = p.TryGetProperty("versionId", out var v) &&
                                v.ValueKind == JsonValueKind.String
                    ? v.GetString()
                    : null;
                if (!string.IsNullOrEmpty(versionId) &&
                    !Directory.Exists(Path.Combine(_settings.DotMinecraft, "versions", versionId)))
                    throw new Exception($"版本目录不存在：{versionId}");
                _settings.LastVersion = string.IsNullOrEmpty(versionId) ? null : versionId;
                _settings.Save();
                return new { ok = true, lastVersion = _settings.LastVersion };
            }

            case "versions.setMarks":
            {
                // 置顶 / 收藏标记（Win 端主页版本卡的标记口径一致：存实例档案）。
                // 两个开关都可选：传了才改，没传保持原值。
                var versionId = p.GetProperty("versionId").GetString()!;
                if (!Directory.Exists(Path.Combine(_settings.DotMinecraft, "versions", versionId)))
                    throw new Exception($"版本目录不存在：{versionId}");
                var store = new InstanceSettingsStore(_settings.DotMinecraft);
                var profile = store.Get(versionId);
                if (p.TryGetProperty("pinned", out var pin) && IsBool(pin))
                    profile.Pinned = pin.GetBoolean();
                if (p.TryGetProperty("favorite", out var fav) && IsBool(fav))
                    profile.Favorite = fav.GetBoolean();
                store.Set(versionId, profile);
                store.Save();
                return new
                {
                    ok = true,
                    pinned = profile.Pinned,
                    favorite = profile.Favorite,
                };
            }

            case "versions.rename":
            {
                var oldId = p.GetProperty("versionId").GetString()!;
                var newId = p.GetProperty("newName").GetString()!.Trim();
                if (!InstanceLayout.IsValidVersionId(oldId) || !InstanceLayout.IsValidVersionId(newId))
                    throw new Exception("版本名不能为空，且不能包含 < > : \" / \\ | ? *");
                if (newId != oldId)
                {
                    InstanceLayout.RenameInstance(_settings.DotMinecraft, oldId, newId);
                    new InstanceSettingsStore(_settings.DotMinecraft).RenameKey(oldId, newId);
                }
                return new { ok = true, versionId = newId };
            }

            case "versions.copy":
            {
                var srcId = p.GetProperty("versionId").GetString()!;
                var newId = p.GetProperty("newId").GetString()!.Trim();
                if (!InstanceLayout.IsValidVersionId(srcId) || !InstanceLayout.IsValidVersionId(newId))
                    throw new Exception("版本名不能为空，且不能包含 < > : \" / \\ | ? *");
                var srcStore = new InstanceSettingsStore(_settings.DotMinecraft);
                var copyContent = p.TryGetProperty("copyContent", out var cc) && cc.GetBoolean();
                InstanceLayout.CopyInstance(_settings.DotMinecraft, srcId, newId, copyContent);
                // 档案深拷贝（Win 同款）：类别/备注等沿用，时间与图标从零开始
                var copy = JsonSerializer.Deserialize<VersionProfile>(
                    JsonSerializer.Serialize(srcStore.Get(srcId))) ?? new VersionProfile();
                copy.LastPlayedAt = null;
                copy.IconPath = null;
                srcStore.Set(newId, copy);
                srcStore.Save();
                return new { ok = true, versionId = newId };
            }

            case "versions.exportProbe":
            {
                var versionId = p.GetProperty("versionId").GetString()!;
                var (gameVersion, deps) = ResolvePackDeps(_settings.DotMinecraft, versionId);
                var isolated = InstanceLayout.IsIsolated(
                    new InstanceSettingsStore(_settings.DotMinecraft).Get(versionId), _settings);
                var gameRoot = InstanceLayout.GameRoot(_settings.DotMinecraft, versionId, isolated);
                return new
                {
                    versionId,
                    gameVersion,
                    dependencies = deps,
                    loader = DescribePackLoader(deps),
                    dirs = EnumerateContentDirs(gameRoot),
                };
            }

            case "versions.exportModpack":
            {
                var versionId = p.GetProperty("versionId").GetString()!;
                var store = new InstanceSettingsStore(_settings.DotMinecraft);
                var isolated = InstanceLayout.IsIsolated(store.Get(versionId), _settings);
                var gameRoot = InstanceLayout.GameRoot(_settings.DotMinecraft, versionId, isolated);
                var outPath = p.GetProperty("outPath").GetString()!;
                var format = p.TryGetProperty("format", out var fmt) && fmt.ValueKind == JsonValueKind.String
                    ? fmt.GetString()
                    : "modrinth";
                var deps = new Dictionary<string, string>();
                if (p.TryGetProperty("dependencies", out var depEl) && depEl.ValueKind == JsonValueKind.Object)
                {
                    foreach (var kv in depEl.EnumerateObject())
                        deps[kv.Name] = kv.Value.ValueKind == JsonValueKind.String ? kv.Value.GetString() ?? "" : kv.Value.ToString();
                }
                if (deps.Count == 0)
                {
                    var (_, auto) = ResolvePackDeps(_settings.DotMinecraft, versionId);
                    deps = new Dictionary<string, string>(auto);
                }
                var dirs = new List<string>();
                if (p.TryGetProperty("dirs", out var dirsEl) && dirsEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var d in dirsEl.EnumerateArray())
                    {
                        var name = d.GetString();
                        if (!string.IsNullOrWhiteSpace(name)) dirs.Add(name);
                    }
                }
                if (dirs.Count == 0) throw new Exception("请至少勾选一个内容目录。");
                var exclude = new List<string>();
                if (p.TryGetProperty("excludeRules", out var exEl) && exEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var e in exEl.EnumerateArray())
                    {
                        var r = e.GetString();
                        if (!string.IsNullOrWhiteSpace(r)) exclude.Add(r);
                    }
                }
                var request = new ExportRequest(
                    gameRoot, outPath,
                    p.TryGetProperty("name", out var nEl) && nEl.ValueKind == JsonValueKind.String && nEl.GetString() is { Length: > 0 } nm ? nm : versionId,
                    p.TryGetProperty("gameVersion", out var gvEl) && gvEl.ValueKind == JsonValueKind.String && gvEl.GetString() is { Length: > 0 } gv ? gv : deps.GetValueOrDefault("minecraft", ""),
                    deps, dirs)
                {
                    Format = format == "curseforge" ? ModPackExportFormat.CurseForge
                        : format == "multimc" ? ModPackExportFormat.MultiMc
                        : ModPackExportFormat.Modrinth,
                    VersionId = p.TryGetProperty("packageVersion", out var pvEl) && pvEl.ValueKind == JsonValueKind.String && pvEl.GetString() is { Length: > 0 } pv ? pv : "1.0.0",
                    Author = p.TryGetProperty("author", out var aEl) ? aEl.GetString() ?? "" : "",
                    Description = p.TryGetProperty("description", out var dEl) ? dEl.GetString() ?? "" : "",
                    ExcludeRules = exclude,
                    IncludeGameSettings = p.TryGetProperty("includeGameSettings", out var igs) && igs.GetBoolean(),
                    UnresolvedAsOverrides = !p.TryGetProperty("unresolvedAsOverrides", out var uao) || uao.GetBoolean(),
                };
                var exportStatus = new Progress<string>(st =>
                    Emit(stdout, "modpack.progress", new { stage = st, percent = -1 }));
                var result = await _modPackExport.ExportAsync(request, exportStatus);
                return new
                {
                    ok = true,
                    path = outPath,
                    result.DownloadableFiles,
                    result.OverriddenFiles,
                    result.SkippedFiles,
                    result.TotalBytes,
                    result.LoaderWarning,
                };
            }

            case "versions.resolvePackLink":
            {
                var link = p.GetProperty("url").GetString() ?? "";
                var (url, fileName) = await ResolvePackUrlAsync(link, CancellationToken.None);
                return new { url, fileName };
            }

            case "versions.downloadPack":
            {
                var url = p.GetProperty("url").GetString()!;
                var fileName = Path.GetFileName(p.TryGetProperty("fileName", out var fnEl)
                    ? fnEl.GetString() ?? "" : new Uri(url).AbsolutePath);
                if (fileName.Length == 0) fileName = "modpack.zip";
                var ext = fileName.EndsWith(".mrpack", StringComparison.OrdinalIgnoreCase) ? ".mrpack" : ".zip";
                var dir = Path.Combine(Path.GetTempPath(), "starcloud-pack");
                Directory.CreateDirectory(dir);
                var dest = Path.Combine(dir, $"{Guid.NewGuid():N}{ext}");
                Emit(stdout, "modpack.progress", new { stage = $"正在下载 {fileName}…", percent = -1 });
                await _download.DownloadFileAsync(url, dest, null, 3);
                return new { path = dest, fileName };
            }

            case "versions.packPreview":
            {
                var packPath = p.GetProperty("packPath").GetString()!;
                var probe = ModPackDetector.Detect(packPath)
                    ?? throw new Exception("未能识别整合包格式。支持 Modrinth（.mrpack）、packwiz（pack.toml）、CurseForge（manifest.json）与 MultiMC / Prism（mmc-pack.json）。");
                string name; string gameVersion = "";
                var deps = new Dictionary<string, string>();
                int fileCount; long totalBytes; var contentRoot = probe.Root;
                switch (probe.Format)
                {
                    case ModPackFormat.CurseForge:
                    {
                        var info = _cfPacks.ReadPackageInfo(packPath);
                        name = info.Name; gameVersion = info.GameVersion;
                        if (!string.IsNullOrWhiteSpace(info.GameVersion)) deps["minecraft"] = info.GameVersion;
                        if (CurseForgePackInstaller.ParseLoader(info.LoaderId) is var (lname, lver) && lname is not null)
                            deps[lname] = lver ?? "";
                        fileCount = info.FileCount + info.OverrideFileCount;
                        totalBytes = info.TotalBytes;
                        break;
                    }
                    case ModPackFormat.MultiMc:
                    {
                        var info = _multiMcPacks.ReadPackageInfo(packPath);
                        name = info.Name; gameVersion = info.GameVersion;
                        foreach (var kv in info.Dependencies) deps[kv.Key] = kv.Value;
                        fileCount = info.FileCount; totalBytes = info.TotalBytes;
                        break;
                    }
                    case ModPackFormat.Packwiz:
                    {
                        var info = PackwizPackInstaller.ReadPackageInfo(packPath, probe.Root);
                        name = info.Name; gameVersion = info.GameVersion;
                        foreach (var kv in info.Dependencies) deps[kv.Key] = kv.Value;
                        fileCount = info.DownloadFileCount + info.ContentFileCount;
                        totalBytes = info.TotalBytes;
                        break;
                    }
                    case ModPackFormat.Raw:
                    {
                        var (count, bytes) = MeasurePackPrefix(packPath, probe.Root);
                        name = Path.GetFileNameWithoutExtension(packPath);
                        fileCount = count; totalBytes = bytes;
                        break;
                    }
                    default:
                    {
                        var info = _mrPack.ReadPackageInfo(packPath);
                        name = info.Name; gameVersion = info.GameVersion;
                        foreach (var kv in info.Dependencies) deps[kv.Key] = kv.Value;
                        fileCount = info.DownloadFileCount + info.OverrideFileCount;
                        totalBytes = info.TotalBytes;
                        break;
                    }
                }
                return new
                {
                    format = probe.Format.ToString().ToLowerInvariant(),
                    name, gameVersion, dependencies = deps,
                    loader = DescribePackLoader(deps),
                    fileCount, totalBytes, contentRoot,
                };
            }

            case "versions.importPack":
            {
                var packPath = p.GetProperty("packPath").GetString()!;
                var targetId = p.GetProperty("targetId").GetString()!;
                var isolated = !p.TryGetProperty("isolated", out var isoEl) || isoEl.GetBoolean();
                var contentRoot = p.TryGetProperty("contentRoot", out var crEl) ? crEl.GetString() : null;
                var mcVersion = p.TryGetProperty("mcVersion", out var mcEl) ? mcEl.GetString() : null;
                return await ImportPackCoreAsync(stdout, packPath, targetId, isolated, mcVersion, contentRoot);
            }

            case "versions.backupList":
            {
                var versionId = p.TryGetProperty("versionId", out var blEl) && blEl.ValueKind == JsonValueKind.String
                    ? blEl.GetString()
                    : null;
                return new { entries = _versionBackup.List(_settings.DotMinecraft, versionId) };
            }

            case "versions.backupCreate":
            {
                var versionId = p.GetProperty("versionId").GetString()!;
                var store = new InstanceSettingsStore(_settings.DotMinecraft);
                var isolated = InstanceLayout.IsIsolated(store.Get(versionId), _settings);
                var dirs = new List<string>();
                if (p.TryGetProperty("dirs", out var bdEl) && bdEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var d in bdEl.EnumerateArray())
                    {
                        var dirName = d.GetString();
                        if (!string.IsNullOrWhiteSpace(dirName)) dirs.Add(dirName);
                    }
                }
                var includeSaves = !p.TryGetProperty("includeSaves", out var isEl) || isEl.GetBoolean();
                var backupName = p.TryGetProperty("name", out var bnEl) && bnEl.ValueKind == JsonValueKind.String
                    && bnEl.GetString() is { Length: > 0 } bn ? bn : "备份";
                var status = new Progress<string>(st =>
                    Emit(stdout, "modpack.progress", new { stage = st, percent = -1 }));
                var entry = await _versionBackup.BackupAsync(_settings.DotMinecraft,
                    new VersionBackupRequest(versionId, isolated, backupName, dirs, includeSaves), status);
                return new { ok = true, entry };
            }

            case "versions.backupRestore":
            {
                var entryId = p.GetProperty("entryId").GetString()!;
                var versionId = p.TryGetProperty("versionId", out var brEl) ? brEl.GetString() : null;
                var entry = _versionBackup.List(_settings.DotMinecraft, versionId)
                    .FirstOrDefault(e => e.Id == entryId)
                    ?? throw new Exception("找不到这条备份（索引可能已重建）。");
                var store = new InstanceSettingsStore(_settings.DotMinecraft);
                var isolated = InstanceLayout.IsIsolated(store.Get(entry.VersionId), _settings);
                var status = new Progress<string>(s =>
                    Emit(stdout, "modpack.progress", new { stage = s, percent = -1 }));
                await _versionBackup.RestoreAsync(_settings.DotMinecraft, entry, isolated, status);
                return new { ok = true, entryId };
            }

            case "versions.backupDelete":
                _versionBackup.Delete(_settings.DotMinecraft, p.GetProperty("entryId").GetString()!);
                return new { ok = true };

            case "versions.backupRebuild":
                return new { ok = true, entries = _versionBackup.RebuildIndex(_settings.DotMinecraft) };
            default:
                throw new Exception($"未知方法：{method}");
        }
    }
}
