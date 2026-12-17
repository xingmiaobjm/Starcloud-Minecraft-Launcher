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
using Starcloud.Core.Services.P2P;
using Starcloud.Core.Services.Projection;

namespace Starcloud.Bridge;

/// <summary>桥接宿主入口：装配 Core 服务，stdin 行式 JSON 分发，stdout 输出。</summary>
public static partial class Program
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static LauncherSettings _settings = null!;
    private static DownloadService _download = null!;
    private static ManifestService _manifest = null!;
    private static InstallerService _installer = null!;
    private static JavaService _java = null!;
    private static GameLauncher _launcher = null!;
    private static AccountStore _accounts = null!;
    private static MicrosoftAuthService _msAuth = null!;
    private static YggdrasilService _yggdrasil = null!;
    private static readonly ConcurrentDictionary<string, MicrosoftAuthService.DeviceCodeInfo>
        PendingDeviceCodes = new();
    private static SaveService _saves = null!;
    private static SaveLibraryService _saveLibrary = null!;
    private static ModrinthService _modrinth = null!;
    private static ContentLibraryService _contentLibrary = null!;
    private static SkinLibraryService _skins = null!;
    private static SkinStationService _skinStation = null!;
    private static MultiplayerService _multiplayer = null!;
    private static ProjectionLibrary _projections = null!;
    private static StarcloudIdService _starcloudId = null!;
    private static DeviceLinkService _deviceLink = null!;
    private static InternetP2PService _internetP2P = null!;
    private static FriendsService _friends = null!;
    private static CurseForgeService _curseForge = null!;
    private static ForgeInstallerService _forge = null!;
    private static ModPackExportService _modPackExport = null!;
    private static MrPackInstallerService _mrPack = null!;
    private static CurseForgePackInstaller _cfPacks = null!;
    private static MultiMcPackService _multiMcPacks = null!;
    private static VersionBackupService _versionBackup = null!;
    private static GameDiagnosticsService _diagnostics = null!;
    private static ResourceCacheService _resourceCache = null!;
    private static SelfUpdateService _selfUpdate = null!;
    private static SearchTranslationService _translation = null!;
    private static NovaService _nova = null!;
    private static NovaActionLog _novaLog = null!;
    private static PluginHost _pluginHost = null!;
    private static KernelHost? _kernel;
    private static Task? _novaTask;
    private static readonly object NovaGate = new();
    private sealed record PendingNovaPlan(NovaPlan Plan, DateTime CreatedAt);
    private static readonly ConcurrentDictionary<string, PendingNovaPlan> PendingNovaPlans = new();
    private static readonly TimeSpan PendingPlanTtl = TimeSpan.FromMinutes(10);
    private static readonly ConcurrentDictionary<int, GameSession> Sessions = new();
    private static int _nextSessionId;
    private static Task? _installTask;
    private static Task? _mpInstallTask;
    private static readonly object InstallGate = new();

    public static async Task<int> Main(string[] args)
    {
        // stdio 固定 UTF-8：Windows 控制台默认代码页会让中文路径/版本名乱码，
        // Dart 侧的严格 UTF-8 解码会因此把整条协议流判死。
        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        using var stdin = new StreamReader(Console.OpenStandardInput(), utf8);
        var stdout = new StreamWriter(Console.OpenStandardOutput(), utf8)
        {
            AutoFlush = true,
        };

        // 父进程消失（崩溃/热重启）时自杀，避免留下孤儿桥接进程。
        StartParentWatchdog();

        // 数据根由拉起方（Flutter 壳）经环境变量注入，两端共享同一份数据。
        _settings = LauncherSettings.Load();
        // 桥接没有 UI，日志文件是它唯一的诊断出口：强度无条件锁到调试档，
        // Debug/Trace（逐条目细节）全量落盘 —— 排障全靠它，丢细节等于瞎（2026-11-07 教训）。
        LauncherLog.SetFloor(LauncherLog.LogIntensity.Debug);
        _download = new DownloadService(() => _settings);
        _manifest = new ManifestService(_download);
        _installer = new InstallerService(_download);
        _java = new JavaService(_download);
        _launcher = new GameLauncher(_installer, _java);
        _accounts = AccountStore.Load();
        _msAuth = new MicrosoftAuthService();
        _yggdrasil = new YggdrasilService();

        // Starcloud ID（好友/联机邀请的账号体系）：会话持久化在数据根，重启自动恢复。
        _starcloudId = new StarcloudIdService();
        _friends = new FriendsService(() => _starcloudId.Current?.ApiKey);
        _curseForge = new CurseForgeService(_download, () => _settings);
        _forge = new ForgeInstallerService(_download, _java);
        _modPackExport = new ModPackExportService(_modrinth, _curseForge);
        _mrPack = new MrPackInstallerService(_download);
        _cfPacks = new CurseForgePackInstaller(_download, _curseForge);
        _multiMcPacks = new MultiMcPackService();
        _versionBackup = new VersionBackupService();

        // 运行态监控（Core 单例）：1s 采样、跨重启恢复、结束进程都走它，
        // 与 Win 的 RunningStatusPage 同一份数据源。
        GameRuntimeMonitor.Instance.Configure(() => _settings.DotMinecraft);
        GameRuntimeMonitor.Instance.Changed += _ =>
        {
            try { Emit(stdout, "runtime.changed", RuntimePayload()); }
            catch { /* 采样线程里不抛 */ }
        };
        GameRuntimeMonitor.Instance.Start();
        _saves = new SaveService();
        _saveLibrary = new SaveLibraryService(_manifest, _saves);
        // 设备互联 + 公网传输优化作为下载管线的两个对等源；未登录/开关关闭时 PeerCount 为 0。
        _deviceLink = new DeviceLinkService(() => _settings, _starcloudId, _saveLibrary, _saves)
        {
            Log = message => LauncherLog.Write("p2p", message),
        };
        _internetP2P = new InternetP2PService(() => _settings, _starcloudId)
        {
            Log = message => LauncherLog.Write("p2p", message),
        };
        _download.PeerSource = () => _deviceLink;
        _download.InternetPeerSource = () => _internetP2P;
        _download.FileObtained = _internetP2P.RecordObtained;
        _deviceLink.Start();
        _internetP2P.Start();
        _projections = new ProjectionLibrary(() => _settings);
        _modrinth = new ModrinthService(_download);
        _contentLibrary = new ContentLibraryService(
            _download, _modrinth, _manifest, () => _settings);
        _skins = new SkinLibraryService();
        _skinStation = new SkinStationService();
        // 离线/微软账户的本地皮肤通过回环 HTTP 服务 + --userProperties 注入游戏。
        OfflineSkins.Configure(_accounts, _skins);
        _multiplayer = new MultiplayerService(
            _download,
            () => _settings,
            () => _accounts.Default?.Username,
            () => _settings.Save());
        _multiplayer.Changed += snapshot =>
            Emit(stdout, "multiplayer.changed", MultiplayerPayload(snapshot));
        _multiplayer.StartPolling();

        // Nova：只读工具集（跨端最小实现先打通对话与查询；写操作留给后续确认清单）。
        _diagnostics = new GameDiagnosticsService(_installer, _manifest);
        _resourceCache = new ResourceCacheService(() => _settings);
        _selfUpdate = new SelfUpdateService(() => _settings);
        var diagnostics = _diagnostics;
        var conflicts = new ModConflictService();
        var novaPermissions = new NovaPermissionStore();
        var novaLog = new NovaActionLog();
        _novaLog = novaLog;
        var novaMoments = new NovaMomentsService();
        var novaInvites = new NovaInviteService(
            _installer, _manifest, _java, _launcher, _download, AgentJarPath);
        _translation = new SearchTranslationService(_download);
        var translation = _translation;
        var novaContext = new NovaToolContext
        {
            Manifest = _manifest,
            Installer = _installer,
            Mods = _modrinth,
            Library = _contentLibrary,
            Settings = () => _settings,
            SaveSettings = () => _settings.Save(),
            Forge = new ForgeInstallerService(_download, _java),
            Fabric = new FabricService(_download),
            CurseForge = new CurseForgeService(_download, () => _settings),
            Diagnostics = diagnostics,
            Conflicts = conflicts,
            Java = _java,
            Launcher = _launcher,
            Store = _accounts,
            Saves = _saves,
            SaveLibrary = _saveLibrary,
            Multiplayer = _multiplayer,
            Translation = translation,
        };
        var novaTools = new NovaToolRegistry(novaContext, readOnlyOnly: false);
        // 外部插件不允许直接调用写工具：写操作必须回到 NovaPlan 确认清单。
        var pluginReadTools = new NovaToolRegistry(novaContext, readOnlyOnly: true);
        _nova = new NovaService(
            _modrinth, diagnostics, conflicts,
            novaPermissions, novaLog, novaMoments, novaInvites, _saves,
            novaTools, _starcloudId, translation, new NovaLlmGateway(() => _settings));

        // v2 插件运行时：JS（Jint）/ Python（python3 子进程）/ 纯声明式（Noop）。
        _pluginHost = new PluginHost(
            LauncherVersion,
            LauncherPaths.PluginLogsDir,
            PluginSdkPath(),
            new PluginHostServices
            {
                Settings = () => _settings,
                SaveSettings = () => _settings.Save(),
                Manifest = _manifest,
                Installer = _installer,
                Download = _download,
                Accounts = _accounts,
                Tasks = TaskCenterService.Instance,
                Tools = pluginReadTools,
                Bridge = new BridgePluginHostBridge(),
            });

        // 与桌面 App 共用同一份内核登记表（只登记不启动）：用于 kernel.plan / kernel.providers。
        _kernel = KernelComposition.Create(new KernelCompositionOptions
        {
            DataRoot = LauncherPaths.DataDir,
            Platform = PlatformInfo.Tag,
            Log = LauncherLog.Write,
            Settings = () => _settings,
        });

        Emit(stdout, "bridge.ready", new
        {
            dataDir = LauncherPaths.DataDir,
            dotMinecraft = _settings.DotMinecraft,
            downloadSource = _settings.DownloadSource,
        });

        while (await stdin.ReadLineAsync() is { } line)
        {
            if (line.Length == 0) continue;
            try
            {
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                var id = root.GetProperty("id").GetInt32();
                var method = root.GetProperty("method").GetString() ?? "";
                JsonElement parameters = root.TryGetProperty("params", out var p)
                    ? p.Clone()
                    : JsonSerializer.Deserialize<JsonElement>("{}");

                // install.vanilla 是长任务：先回执"已受理"，进度走事件流，完成再补终态响应。
                if (method == "install.vanilla")
                {
                    lock (InstallGate)
                    {
                        if (_installTask is { IsCompleted: false })
                        {
                            Reply(stdout, id, ok: false, error: "已有安装任务在进行");
                            continue;
                        }
                        var versionId = parameters.GetProperty("versionId").GetString()!;
                        _installTask = RunInstallAsync(stdout, id, versionId);
                    }
                    Reply(stdout, id, ok: true, result: new { accepted = true });
                    continue;
                }

                // 联机核心安装同样是长任务：先回执，进度/终态走事件。
                if (method == "multiplayer.install")
                {
                    lock (InstallGate)
                    {
                        if (_mpInstallTask is { IsCompleted: false })
                        {
                            Reply(stdout, id, ok: false, error: "联机核心正在安装");
                            continue;
                        }
                        _mpInstallTask = RunMultiplayerInstallAsync(stdout, id);
                    }
                    Reply(stdout, id, ok: true, result: new { accepted = true });
                    continue;
                }

                // Nova 对话：流式增量走事件，终态走 nova.done / nova.failed。
                if (method == "nova.chat")
                {
                    lock (NovaGate)
                    {
                        if (_novaTask is { IsCompleted: false })
                        {
                            Reply(stdout, id, ok: false, error: "Nova 正在回复上一条消息");
                            continue;
                        }
                        _novaTask = RunNovaChatAsync(stdout, id, parameters);
                    }
                    Reply(stdout, id, ok: true, result: new { accepted = true });
                    continue;
                }

                // 长请求不能串行阻塞主循环：否则下载/扫描 Java 期间 ping、game.kill
                // 全部排队，Dart 侧的短超时会把"其实已受理"的操作误判为失败。
                if (IsLongRunning(method))
                {
                    var capturedId = id;
                    var capturedMethod = method;
                    var capturedParams = parameters;
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            var result = await DispatchAsync(stdout, capturedMethod, capturedParams);
                            Reply(stdout, capturedId, ok: true, result: result);
                        }
                        catch (Exception e)
                        {
                            Reply(stdout, capturedId, ok: false, error: e.Message);
                        }
                    });
                    continue;
                }

                var result = await DispatchAsync(stdout, method, parameters);
                Reply(stdout, id, ok: true, result: result);
            }
            catch (Exception e)
            {
                // 单请求异常不拖垮宿主；错误经对应 id 回给调用方（id 取不到就发事件）。
                int? failedId = null;
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    if (doc.RootElement.TryGetProperty("id", out var idEl)) failedId = idEl.GetInt32();
                }
                catch { /* 忽略：连请求本身都解析不了 */ }
                if (failedId.HasValue)
                    Reply(stdout, failedId.Value, ok: false, error: e.Message);
                else
                    Emit(stdout, "bridge.error", new { message = e.Message });
            }
        }
        return 0;
    }

    private static bool IsLongRunning(string method) =>
        method is "download.file" or "download.text" or "java.list" or "launch.start"
            or "multiplayer.host" or "multiplayer.join" or "multiplayer.stop"
            or "multiplayer.logs" or "multiplayer.nodes"
            or "content.search" or "content.install"
            or "version.checkUpdates" or "version.updateMod" or "version.checkDependencies"
            or "skins.importUrl" or "skins.station.list" or "skins.station.apply"
            or "nova.plan.execute"
            or "lab.load" or "lab.worldEater" or "lab.assets"
            or "lab.projectionCommunitySearch" or "lab.projectionCommunityFiles"
            or "lab.projectionCommunityDownload"
            or "projections.scan" or "projections.copy" or "projections.move"
            or "projections.delete"
            or "plugins.invoke"
            or "lab.colorText"
            or "settings.checkUpdate" or "saves.exportShare" or "saves.importShare"
            or "saves.copyToVersion"
            or "runtime.diagnose"
            or "versions.rename" or "versions.copy" or "versions.exportProbe"
            or "versions.exportModpack" or "versions.resolvePackLink"
            or "versions.downloadPack" or "versions.packPreview" or "versions.importPack"
            or "versions.backupList" or "versions.backupCreate" or "versions.backupRestore"
            or "versions.backupDelete" or "versions.backupRebuild"
            or "starcloud.login" or "starcloud.register" or "starcloud.sendCode"
            or "friends.list" or "friends.requests" or "friends.search" or "friends.invites"
            or "friends.sendRequest" or "friends.createInvite" or "friends.conversation"
            or "friends.send" or "friends.markRead";

    /// <summary>父进程消失后退出（stdin 管道通常也会 EOF，这里是双保险）。</summary>
    private static void StartParentWatchdog()
    {
        if (!int.TryParse(
                Environment.GetEnvironmentVariable("STARCLOUD_BRIDGE_PARENT_PID"),
                out var parentPid) || parentPid <= 0)
            return;

        _ = Task.Run(async () =>
        {
            while (true)
            {
                await Task.Delay(2000);
                try
                {
                    using var parent = Process.GetProcessById(parentPid);
                    if (parent.HasExited) Environment.Exit(0);
                }
                catch (ArgumentException)
                {
                    Environment.Exit(0); // 父进程已不存在
                }
                catch
                {
                    // 权限等临时错误不当作父进程消失
                }
            }
        });
    }

    // ── 方法分发 ─────────────────────────────────────────────────────────────

    private static Task<object?> DispatchAsync(TextWriter stdout, string method, JsonElement p)
    {
        if (method == "ping")
            return Task.FromResult<object?>(new { pong = true, apiVersion = "bridge.1" });

        if (method.StartsWith("accounts.", StringComparison.Ordinal))
            return DispatchAccountsAsync(stdout, method, p);
        if (method.StartsWith("app.", StringComparison.Ordinal))
            return DispatchAppAsync(stdout, method, p);
        if (method.StartsWith("auth.", StringComparison.Ordinal))
            return DispatchAuthAsync(stdout, method, p);
        if (method.StartsWith("catalog.", StringComparison.Ordinal))
            return DispatchCatalogAsync(stdout, method, p);
        if (method.StartsWith("content.", StringComparison.Ordinal))
            return DispatchContentAsync(stdout, method, p);
        if (method.StartsWith("download.", StringComparison.Ordinal))
            return DispatchDownloadAsync(stdout, method, p);
        if (method.StartsWith("friends.", StringComparison.Ordinal))
            return DispatchFriendsAsync(stdout, method, p);
        if (method.StartsWith("game.", StringComparison.Ordinal))
            return DispatchGameAsync(stdout, method, p);
        if (method.StartsWith("java.", StringComparison.Ordinal))
            return DispatchJavaAsync(stdout, method, p);
        if (method.StartsWith("kernel.", StringComparison.Ordinal))
            return DispatchKernelAsync(stdout, method, p);
        if (method.StartsWith("lab.", StringComparison.Ordinal))
            return DispatchLabAsync(stdout, method, p);
        if (method.StartsWith("launch.", StringComparison.Ordinal))
            return DispatchLaunchAsync(stdout, method, p);
        if (method.StartsWith("multiplayer.", StringComparison.Ordinal))
            return DispatchMultiplayerAsync(stdout, method, p);
        if (method.StartsWith("nova.", StringComparison.Ordinal))
            return DispatchNovaAsync(stdout, method, p);
        if (method.StartsWith("plugins.", StringComparison.Ordinal))
            return DispatchPluginsAsync(stdout, method, p);
        if (method.StartsWith("projections.", StringComparison.Ordinal))
            return DispatchProjectionsAsync(stdout, method, p);
        if (method.StartsWith("runtime.", StringComparison.Ordinal))
            return DispatchRuntimeAsync(stdout, method, p);
        if (method.StartsWith("saves.", StringComparison.Ordinal))
            return DispatchSavesAsync(stdout, method, p);
        if (method.StartsWith("settings.", StringComparison.Ordinal))
            return DispatchSettingsAsync(stdout, method, p);
        if (method.StartsWith("shell.", StringComparison.Ordinal))
            return DispatchShellAsync(stdout, method, p);
        if (method.StartsWith("skins.", StringComparison.Ordinal))
            return DispatchSkinsAsync(stdout, method, p);
        if (method.StartsWith("starcloud.", StringComparison.Ordinal))
            return DispatchStarcloudAsync(stdout, method, p);
        if (method.StartsWith("version.", StringComparison.Ordinal))
            return DispatchVersionAsync(stdout, method, p);
        if (method.StartsWith("versions.", StringComparison.Ordinal))
            return DispatchVersionsAsync(stdout, method, p);

        throw new Exception($"未知方法：{method}");
    }

    private static async Task RunInstallAsync(TextWriter stdout, int id, string versionId)
    {
        try
        {
            var entry = await FindManifestEntryAsync(versionId)
                        ?? throw new Exception($"版本 {versionId} 不在官方清单里");
            var progress = new Progress<BatchProgress>(b => Emit(stdout, "install.progress", new
            {
                versionId,
                stage = b.Stage,
                detail = $"{b.DoneFiles}/{b.TotalFiles}",
                current = b.DoneFiles,
                total = b.TotalFiles,
                percent = b.Percentage,
                speedBytesPerSec = b.SpeedBytesPerSec,
            }));
            await _installer.InstallVanillaAsync(versionId, entry.Url, _settings, progress);
            Emit(stdout, "install.done", new { versionId });
            Reply(stdout, id, ok: true, result: new { versionId, installed = true });
        }
        catch (Exception e)
        {
            Emit(stdout, "install.failed", new { versionId, error = e.Message });
            Reply(stdout, id, ok: false, error: e.Message);
        }
    }

    private static async Task<ManifestVersion?> FindManifestEntryAsync(string versionId)
    {
        var manifest = await _manifest.GetManifestAsync(forceRefresh: false);
        return manifest.Versions.FirstOrDefault(v => v.Id == versionId);
    }

    /// <summary>整合包导入核心（文件导入与「下载页一键安装整合包」共用）。</summary>
    /// <summary>写隔离实例的版本骨架（父版本未知时写最小 JSON，保证能被 ListInstalled 扫到）。</summary>
    private static void WriteInstanceSkeleton(string installRoot, string targetId, string? parent,
        bool overwrite = false)
    {
        try
        {
            var jsonPath = Path.Combine(installRoot, $"{targetId}.json");
            if (!overwrite && File.Exists(jsonPath)) return;
            Directory.CreateDirectory(installRoot);
            object skeleton = string.IsNullOrWhiteSpace(parent)
                ? new { id = targetId, type = "release" }
                : new { id = targetId, inheritsFrom = parent, type = "release" };
            File.WriteAllText(jsonPath, JsonSerializer.Serialize(skeleton, JsonOpts));
        }
        catch (Exception ex)
        {
            LauncherLog.Write("import", $"写版本骨架失败（{targetId}）：{ex.Message}");
        }
    }

    private static async Task<object> ImportPackCoreAsync(
        TextWriter stdout, string packPath, string targetId, bool isolated,
        string? mcVersion, string? contentRoot)
    {
        // 与 Win 端 ModPackDialogs 同口径的分段计时日志：排障时两边日志长得一样
        var totalSw = System.Diagnostics.Stopwatch.StartNew();
        LauncherLog.Write("import",
            $"开始导入（桥接，isolated={isolated}）：{packPath}"
            + $"（{new FileInfo(packPath).Length / 1048576.0:F1} MB）"
            + (mcVersion is { Length: > 0 } ? $"，指定 mc={mcVersion}" : ""));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var probe = ModPackDetector.Detect(packPath)
            ?? throw new Exception("未能识别整合包格式。");
        LauncherLog.Debug("import",
            $"识别为 {probe.Format}，根={probe.Root ?? "(包根)"}，{sw.ElapsedMilliseconds} ms");
        var effective = probe.Format == ModPackFormat.Raw
            ? packPath
            : ModPackArchive.FlattenIfNested(packPath, probe);
        try
        {
            targetId = targetId.Trim();
            if (!InstanceLayout.IsValidVersionId(targetId))
                throw new Exception("版本名不能为空，且不能包含 < > : \" / \\ | ? *");
            var renamed = false;
            if (isolated && Directory.Exists(Path.Combine(_settings.DotMinecraft, "versions", targetId)))
            {
                targetId = NextVersionName(_settings.DotMinecraft, targetId);
                renamed = true;
            }
            var installRoot = isolated
                ? Path.Combine(_settings.DotMinecraft, "versions", targetId)
                : _settings.DotMinecraft;
            var progress = new Progress<BatchProgress>(b =>
                Emit(stdout, "modpack.progress", new { stage = b.Stage, percent = b.Percentage }));
            if (isolated)
            {
                Directory.CreateDirectory(installRoot);
                // 先写骨架再解包/装加载器：ListInstalled 只认 versions/<id>/<id>.json，
                // 缺了这个文件实例就「装了但列表里没有」（与 Win 端 ModPackDialogs 同口径）。
                WriteInstanceSkeleton(installRoot, targetId, null);
            }
            var result = probe.Format switch
            {
                ModPackFormat.CurseForge => await _cfPacks.InstallAsync(effective, _settings, installRoot, null, progress),
                ModPackFormat.MultiMc => await _multiMcPacks.InstallAsync(effective, _settings, installRoot, null, progress),
                ModPackFormat.Raw => await InstallPackRawAsync(effective, contentRoot ?? "", installRoot, mcVersion ?? "", progress),
                ModPackFormat.Packwiz => await PackwizPackInstaller.InstallAsync(
                    effective,
                    ReferenceEquals(effective, packPath) ? contentRoot ?? probe.Root : "",
                    installRoot, _download, progress, CancellationToken.None),
                _ => await _mrPack.InstallAsync(effective, _settings, installRoot, null, progress),
            };
            var (summary, installedLoaderId) = await EnsurePackGameAndLoaderAsync(result, progress);
            if (isolated)
            {
                // 骨架父版本用**实际装出的加载器目录名**（旧版 Forge 是 <mc>-Forge<build>-<mc>，
                // 按依赖拼的名字对不上 —— issue #11）
                var parent = installedLoaderId
                    ?? PackLoaderVersionId(_settings.DotMinecraft, result.GameVersion, result.Dependencies)
                    ?? result.GameVersion;
                WriteInstanceSkeleton(installRoot, targetId, parent, overwrite: true);
                var store = new InstanceSettingsStore(_settings.DotMinecraft);
                store.Set(targetId, new VersionProfile { Isolation = "isolated" });
                store.Save();
            }
            totalSw.Stop();
            LauncherLog.Write("import",
                $"导入完成（共 {totalSw.Elapsed.TotalSeconds:F1}s）：{targetId}（{probe.Format}），"
                + $"隔离={isolated}，{summary}");
            return new { ok = true, targetId, renamed, isolated, summary, gameVersion = result.GameVersion };
        }
        catch (Exception ex)
        {
            // 桥接侧失败同样必须落日志：Flutter 壳只拿到一条错误消息，细节全靠这里
            LauncherLog.Error("import",
                $"导入失败（已进行 {totalSw.Elapsed.TotalSeconds:F1}s）：{Path.GetFileName(packPath)}"
                + $" 格式={probe.Format} 目标={targetId}", ex);
            throw;
        }
        finally
        {
            if (!ReferenceEquals(effective, packPath))
            {
                try { File.Delete(effective); } catch { }
            }
        }
    }
    /// <summary>递归复制目录（跨版本复制世界用）。</summary>
    private static void CopyDirectory(string src, string dst)
    {
        Directory.CreateDirectory(dst);
        foreach (var file in Directory.EnumerateFiles(src))
        {
            var name = Path.GetFileName(file);
            if (name.Equals("session.lock", StringComparison.OrdinalIgnoreCase)) continue;
            File.Copy(file, Path.Combine(dst, name), overwrite: true);
        }
        foreach (var dir in Directory.EnumerateDirectories(src))
            CopyDirectory(dir, Path.Combine(dst, Path.GetFileName(dir)));
    }

    /// <summary>目标目录下不重名的目录名（同名则加 -2、-3…）。</summary>
    private static string NextAvailableDir(string parent, string baseName)
    {
        var name = baseName;
        for (var i = 2; Directory.Exists(Path.Combine(parent, name)); i++)
            name = $"{baseName}-{i}";
        return name;
    }
    // ── 整合包 / 备份辅助（对齐 Win 端 ModPackDialogs / MrPackFlow） ──────

    private static IProgress<BatchProgress> PackProgress(TextWriter stdout) =>
        new Progress<BatchProgress>(b =>
            Emit(stdout, "modpack.progress", new { stage = b.Stage, percent = b.Percentage }));

    /// <summary>推断 MC 版本与加载器依赖（JSON inheritsFrom/libraries → 目录名兜底）。</summary>
    private static (string GameVersion, Dictionary<string, string> Deps) ResolvePackDeps(
        string dotMc, string versionId)
    {
        var found = new Dictionary<string, string>();
        var game = versionId;
        var jsonPath = Path.Combine(dotMc, "versions", versionId, $"{versionId}.json");
        string? raw = null;
        try { if (File.Exists(jsonPath)) raw = File.ReadAllText(jsonPath); } catch { }
        if (raw is not null)
        {
            try
            {
                using var doc = JsonDocument.Parse(raw);
                var rootEl = doc.RootElement;
                if (rootEl.TryGetProperty("inheritsFrom", out var inh) &&
                    inh.ValueKind == JsonValueKind.String && inh.GetString() is { Length: > 0 } parent)
                    game = parent;
                else if (rootEl.TryGetProperty("id", out var idEl) &&
                         idEl.ValueKind == JsonValueKind.String && idEl.GetString() is { Length: > 0 } self)
                    game = self;
                if (rootEl.TryGetProperty("libraries", out var libs) && libs.ValueKind == JsonValueKind.Array)
                {
                    foreach (var lib in libs.EnumerateArray())
                    {
                        if (!lib.TryGetProperty("name", out var nameEl)) continue;
                        var name = nameEl.GetString();
                        if (string.IsNullOrEmpty(name)) continue;
                        var parts = name.Split(':');
                        if (parts.Length < 3) continue;
                        var (group, artifact, ver) = (parts[0], parts[1], parts[2]);
                        if (group == "net.fabricmc" && artifact == "fabric-loader") found["fabric-loader"] = ver;
                        else if (group == "org.quiltmc" && artifact == "quilt-loader") found["quilt-loader"] = ver;
                        else if (group == "net.minecraftforge" && artifact == "forge")
                            found["forge"] = TrimMcVersion(ver, game);
                        else if (group == "net.neoforged" && artifact == "neoforge") found["neoforge"] = ver;
                    }
                }
            }
            catch { }
        }
        if (found.Count == 0)
        {
            var m = Regex.Match(versionId, @"^(fabric-loader|quilt-loader)-(.+?)-(\d[\w.]*)$",
                RegexOptions.IgnoreCase);
            if (m.Success) found[m.Groups[1].Value.ToLowerInvariant()] = m.Groups[2].Value;
            else if ((m = Regex.Match(versionId, @"-forge-(.+)$", RegexOptions.IgnoreCase)).Success)
                found["forge"] = m.Groups[1].Value;
            else if ((m = Regex.Match(versionId, @"neoforge-(.+)$", RegexOptions.IgnoreCase)).Success)
                found["neoforge"] = m.Groups[1].Value;
        }
        var deps = new Dictionary<string, string> { ["minecraft"] = game };
        foreach (var kv in found) deps[kv.Key] = kv.Value;
        return (game, deps);
    }

    private static string TrimMcVersion(string version, string mc)
    {
        var prefix = mc + "-";
        return version.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? version[prefix.Length..]
            : version;
    }

    private static string DescribePackLoader(IReadOnlyDictionary<string, string> deps)
    {
        var parts = new List<string>();
        if (deps.TryGetValue("fabric-loader", out var f)) parts.Add($"Fabric {f}");
        if (deps.TryGetValue("quilt-loader", out var q)) parts.Add($"Quilt {q}");
        if (deps.TryGetValue("forge", out var fo)) parts.Add($"Forge {fo}");
        if (deps.TryGetValue("neoforge", out var n)) parts.Add($"NeoForge {n}");
        return string.Join(" · ", parts);
    }

    /// <summary>实例根下的顶层内容目录（排除运行期/公共目录），带文件数与体积。</summary>
    private static object EnumerateContentDirs(string gameRoot)
    {
        var standard = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "mods", "config", "resourcepacks", "shaderpacks", "kubejs", "scripts", "defaultconfigs" };
        var skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "logs", "crash-reports", "caches", ".mixin.out", ".fabric", ".quilt" };
        if (!Directory.Exists(gameRoot)) return Array.Empty<object>();
        return Directory.EnumerateDirectories(gameRoot)
            .Select(d => new DirectoryInfo(d))
            .Where(d => !d.Name.StartsWith("."))
            .Where(d => !skip.Contains(d.Name))
            .OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .Select(d =>
            {
                var files = 0; var bytes = 0L;
                try
                {
                    foreach (var f in Directory.EnumerateFiles(d.FullName, "*", SearchOption.AllDirectories))
                    {
                        files++;
                        try { bytes += new FileInfo(f).Length; } catch { }
                    }
                }
                catch { }
                return new { name = d.Name, fileCount = files, totalBytes = bytes, standard = standard.Contains(d.Name) };
            })
            .ToArray();
    }

    /// <summary>把粘贴的链接解析成整合包直链（Modrinth / CurseForge 页面或压缩包直链）。</summary>
    private static async Task<(string Url, string FileName)> ResolvePackUrlAsync(
        string link, CancellationToken ct)
    {
        if (!Uri.TryCreate(link, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw new Exception("请输入完整的 http(s) 链接。");

        var host = uri.Host.ToLowerInvariant();
        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);

        if (host.EndsWith("modrinth.com", StringComparison.Ordinal))
        {
            var index = Array.FindIndex(segments, x => x.Equals("modpack", StringComparison.OrdinalIgnoreCase) ||
                                                       x.Equals("modpacks", StringComparison.OrdinalIgnoreCase));
            if (index < 0 || index + 1 >= segments.Length)
                throw new Exception("不是有效的 Modrinth 整合包链接。");
            var versions = await _modrinth.ListVersionsAsync(segments[index + 1], null, null, ct);
            if (versions.Count == 0) throw new Exception("该整合包没有可下载的文件。");
            var pick = versions[0];
            if (index + 3 < segments.Length && segments[index + 2].Equals("version", StringComparison.OrdinalIgnoreCase))
            {
                var want = segments[index + 3];
                pick = versions.FirstOrDefault(v =>
                           string.Equals(v.VersionNumber, want, StringComparison.OrdinalIgnoreCase) ||
                           string.Equals(v.Id, want, StringComparison.OrdinalIgnoreCase)) ?? pick;
            }
            var file = pick.PrimaryFile ?? throw new Exception("该整合包没有可下载的文件。");
            return (file.Url, file.Filename);
        }

        if (host.EndsWith("curseforge.com", StringComparison.Ordinal))
        {
            var index = Array.FindIndex(segments, x => x.Equals("modpacks", StringComparison.OrdinalIgnoreCase) ||
                                                       x.Equals("modpack", StringComparison.OrdinalIgnoreCase));
            if (index < 0 || index + 1 >= segments.Length)
                throw new Exception("不是有效的 CurseForge 整合包链接。");
            var slug = segments[index + 1];
            var hits = (await _curseForge.SearchAsync(slug, "modpack", null, null, 0, 20, "relevance", ct)).Hits;
            var hit = hits.FirstOrDefault(h => string.Equals(h.Slug, slug, StringComparison.OrdinalIgnoreCase))
                      ?? hits.FirstOrDefault()
                      ?? throw new Exception("未找到该整合包。");
            var fileId = index + 3 < segments.Length &&
                         segments[index + 2].Equals("files", StringComparison.OrdinalIgnoreCase)
                ? segments[index + 3]
                : null;
            var version = fileId is null
                ? (await _curseForge.ListVersionsAsync(hit.ProjectId, null, null, ct)).FirstOrDefault()
                : await _curseForge.GetFileAsync(hit.ProjectId, fileId, ct);
            var cfFile = version?.PrimaryFile ?? throw new Exception("该整合包没有可下载的文件。");
            return (cfFile.Url, cfFile.Filename);
        }

        var ext = Path.GetExtension(uri.AbsolutePath);
        if (!ext.Equals(".zip", StringComparison.OrdinalIgnoreCase) &&
            !ext.Equals(".mrpack", StringComparison.OrdinalIgnoreCase))
            throw new Exception("无法识别的链接。请粘贴 Modrinth / CurseForge 整合包页面或压缩包直链。");
        return (uri.ToString(), Path.GetFileName(uri.AbsolutePath));
    }

    /// <summary>统计裸内容包在指定内容根下的文件数 / 字节数。</summary>
    private static (int Count, long Bytes) MeasurePackPrefix(string packPath, string root)
    {
        var prefix = string.IsNullOrEmpty(root) ? "" : root + "/";
        using var zip = PackZip.Open(packPath);
        var count = 0;
        long bytes = 0;
        foreach (var entry in zip.Entries)
        {
            if (entry.Name.Length == 0) continue;
            var name = entry.FullName.Replace('\\', '/');
            if (prefix.Length > 0 && !name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            count++;
            bytes += Math.Max(entry.Length, 0);
        }
        return (count, bytes);
    }

    /// <summary>裸内容包：把内容根下的文件原样铺进实例目录（不联网）。</summary>
    private static Task<MrPackInstallResult> InstallPackRawAsync(
        string packPath, string contentRoot, string installRoot, string mcVersion,
        IProgress<BatchProgress>? progress)
    {
        return Task.Run(() =>
        {
            var prefix = string.IsNullOrEmpty(contentRoot) ? "" : contentRoot + "/";
            using var zip = PackZip.Open(packPath);
            var done = 0;
            long doneBytes = 0;
            var (total, totalBytes) = (0, 0L);
            foreach (var entry in zip.Entries)
            {
                if (entry.Name.Length == 0) continue;
                var name = entry.FullName.Replace('\\', '/');
                if (prefix.Length > 0 && !name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                total++;
                totalBytes += Math.Max(entry.Length, 0);
            }
            foreach (var entry in zip.Entries)
            {
                if (entry.Name.Length == 0) continue;
                var name = entry.FullName.Replace('\\', '/');
                if (prefix.Length > 0 && !name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                var rel = prefix.Length == 0 ? name : name[prefix.Length..];
                var dest = PackPathGuard.Resolve(installRoot, rel);
                if (dest is null)
                {
                    continue;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                entry.ExtractToFile(dest, overwrite: true);
                done++;
                doneBytes += Math.Max(entry.Length, 0);
                if (done % 32 == 0 || done == total)
                    progress?.Report(new BatchProgress("实例文件", done, total, doneBytes, totalBytes, 0, null));
            }
            return new MrPackInstallResult(mcVersion, new Dictionary<string, string>(), done, doneBytes);
        });
    }

    /// <summary>按整合包依赖联动安装原版与加载器；返回中文摘要（Win MrPackFlow 同款）。</summary>
    private static async Task<(string Summary, string? LoaderVersionId)> EnsurePackGameAndLoaderAsync(
        MrPackInstallResult result, IProgress<BatchProgress>? progress)
    {
        var game = result.GameVersion;
        var parts = new List<string>();
        string? installedLoaderId = null;
        LauncherLog.Write("modpack",
            $"联动安装开始：mc={game}，依赖 [{string.Join("，", result.Dependencies.Select(kv => $"{kv.Key}={kv.Value}"))}]");
        if (!string.IsNullOrEmpty(game))
        {
            if (!_installer.IsInstalled(_settings.DotMinecraft, game))
            {
                var entry = await FindManifestEntryAsync(game);
                var sw = System.Diagnostics.Stopwatch.StartNew();
                if (entry is not null)
                {
                    LauncherLog.Write("modpack", $"原版 {game} 未安装，开始安装（清单 URL {entry.Url}）");
                    await _installer.InstallVanillaAsync(game, entry.Url, _settings, progress);
                    LauncherLog.Write("modpack", $"原版 {game} 安装完成，{sw.Elapsed.TotalSeconds:F1}s");
                }
                else
                {
                    LauncherLog.Write("modpack",
                        $"官方清单里没有 {game}：跳过原版安装，启动该整合包会因缺父版本失败");
                }
            }
            else
            {
                LauncherLog.Debug("modpack", $"原版 {game} 已安装，跳过");
            }
            parts.Add($"Minecraft {game}");

            var javaMajor = 8;
            try
            {
                var v = await _installer.LoadVersionAsync(_settings.DotMinecraft, game);
                javaMajor = JavaRequirement.Resolve(game, v.JavaVersion);
            }
            catch { }
            LauncherLog.Debug("modpack", $"加载器安装按 Java {javaMajor} 走");

            if (result.Dependencies.TryGetValue("fabric-loader", out var fab))
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                LauncherLog.Write("modpack", $"开始安装 Fabric {fab}（目标版本 fabric-loader-{fab}-{game}）");
                await _installer.InstallFabricCompatibleAsync(game, fab, _settings, progress);
                LauncherLog.Write("modpack", $"Fabric {fab} 安装完成，{sw.Elapsed.TotalSeconds:F1}s");
                parts.Add($"Fabric {fab}");
            }
            if (result.Dependencies.TryGetValue("quilt-loader", out var quilt))
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                LauncherLog.Write("modpack", $"开始安装 Quilt {quilt}（目标版本 quilt-loader-{quilt}-{game}）");
                await _installer.InstallQuiltAsync(game, quilt, _settings, progress);
                LauncherLog.Write("modpack", $"Quilt {quilt} 安装完成，{sw.Elapsed.TotalSeconds:F1}s");
                parts.Add($"Quilt {quilt}");
            }
            if (result.Dependencies.TryGetValue("forge", out var forge))
            {
                var url = ForgeInstallerService.ForgeInstallerUrl(game, forge);
                var sw = System.Diagnostics.Stopwatch.StartNew();
                LauncherLog.Write("modpack", $"开始安装 Forge {forge}（安装器 {url}，Java {javaMajor}）");
                var installed = await _forge.InstallViaInstallerAsync(url, game, javaMajor, _settings, progress);
                installedLoaderId ??= installed;
                LauncherLog.Write("modpack", $"Forge {forge} 安装完成，{sw.Elapsed.TotalSeconds:F1}s（版本 {installed ?? $"{game}-forge-{forge}"}）");
                parts.Add($"Forge {forge}");
            }
            if (result.Dependencies.TryGetValue("neoforge", out var neo))
            {
                var url = ForgeInstallerService.NeoForgeInstallerUrl(game, neo);
                var sw = System.Diagnostics.Stopwatch.StartNew();
                LauncherLog.Write("modpack", $"开始安装 NeoForge {neo}（安装器 {url}，Java {javaMajor}）");
                var installed = await _forge.InstallViaInstallerAsync(url, game, javaMajor, _settings, progress);
                installedLoaderId ??= installed;
                LauncherLog.Write("modpack", $"NeoForge {neo} 安装完成，{sw.Elapsed.TotalSeconds:F1}s（版本 {installed ?? $"neoforge-{neo}"}）");
                parts.Add($"NeoForge {neo}");
            }
        }
        else
        {
            LauncherLog.Write("modpack",
                "包依赖里没有 minecraft 版本：跳过原版/加载器联动，实例骨架将使用预览嗅探的版本");
        }

        var summary = parts.Count > 0
            ? "已联动安装 " + string.Join(" + ", parts)
            : $"共下载 {result.DownloadedFiles} 个文件";
        LauncherLog.Write("modpack", $"联动安装结束：{summary}");
        return (summary, installedLoaderId);
    }

    /// <summary>名称冲突时递增 " (n)"。</summary>
    private static string NextVersionName(string dotMc, string baseName)
    {
        if (!Directory.Exists(Path.Combine(dotMc, "versions", baseName))) return baseName;
        for (var i = 2; ; i++)
        {
            var candidate = $"{baseName} ({i})";
            if (!Directory.Exists(Path.Combine(dotMc, "versions", candidate))) return candidate;
        }
    }

    /// <summary>联动安装后实际存在的加载器版本目录名。</summary>
    private static string? PackLoaderVersionId(string dotMc, string mc, IReadOnlyDictionary<string, string> deps)
    {
        string? id = null;
        if (deps.TryGetValue("fabric-loader", out var fab) && fab.Length > 0) id = $"fabric-loader-{fab}-{mc}";
        else if (deps.TryGetValue("quilt-loader", out var quilt) && quilt.Length > 0) id = $"quilt-loader-{quilt}-{mc}";
        else if (deps.TryGetValue("forge", out var forge) && forge.Length > 0) id = $"{mc}-forge-{forge}";
        else if (deps.TryGetValue("neoforge", out var neo) && neo.Length > 0) id = $"neoforge-{neo}";
        return id is not null && File.Exists(Path.Combine(dotMc, "versions", id, $"{id}.json")) ? id : null;
    }

    private static object RuntimeInstancePayload(GameRunInfo i) => new
    {
        pid = i.Pid,
        versionId = i.VersionId,
        startedAt = i.StartedAt,
        uptimeSec = i.Uptime.TotalSeconds,
        recovered = i.RecoveredFromLock,
        cpuPercent = i.Latest.CpuPercent,
        workingSetBytes = i.Latest.WorkingSetBytes,
        peakWorkingSetBytes = i.Latest.PeakWorkingSetBytes,
        threadCount = i.Latest.ThreadCount,
        gpuPercent = i.Latest.GpuPercent,
    };

    private static object RuntimePayload()
    {
        var monitor = GameRuntimeMonitor.Instance;
        var current = monitor.Current;
        var ctx = monitor.LaunchContext;
        var fallback = false;
        if (ctx is null && current is not null)
        {
            ctx = RuntimeFallbackContext(current.VersionId);
            fallback = ctx is not null;
        }
        return new
        {
            selectedPid = monitor.SelectedPid,
            samplingPaused = monitor.SamplingPaused,
            collectGpu = monitor.CollectGpu,
            intervalMs = monitor.IntervalMs,
            commandLine = monitor.CommandLine,
            contextFallback = fallback,
            context = ctx,
            instances = monitor.Instances.Select(RuntimeInstancePayload),
            samples = monitor.Samples(60).Select(s => new
            {
                at = s.At,
                cpuPercent = s.CpuPercent,
                workingSetBytes = s.WorkingSetBytes,
                gpuPercent = s.GpuPercent,
            }),
        };
    }

    /// <summary>本轮启动上下文缺失时（上一轮启动器拉起的会话）按当前配置降级重算，Win 同款。</summary>
    private static GameLaunchContext? RuntimeFallbackContext(string versionId)
    {
        if (string.IsNullOrEmpty(versionId) || versionId == "未知版本") return null;
        try
        {
            var dotMc = _settings.DotMinecraft;
            var profile = new InstanceSettingsStore(dotMc).Get(versionId);
            var isolated = InstanceLayout.IsIsolated(profile, _settings);
            var gameRoot = InstanceLayout.GameRoot(dotMc, versionId, isolated);
            var eff = InstanceLayout.Resolve(dotMc, versionId, profile, _settings,
                MemoryAdvisor.Probe(gameRoot));
            return GameLaunchContextStore.Capture(versionId, eff,
                GameLaunchContextStore.CountFiles(Path.Combine(gameRoot, "mods")),
                GameLaunchContextStore.CountFiles(Path.Combine(gameRoot, "shaderpacks")),
                GameLaunchContextStore.CountFiles(Path.Combine(gameRoot, "resourcepacks")));
        }
        catch { return null; }
    }
    private static bool IsBool(JsonElement e) =>
        e.ValueKind == JsonValueKind.True || e.ValueKind == JsonValueKind.False;

    private static object SnapshotSettings() => new
    {
        gameDir = _settings.DotMinecraft,
        javaExecutable = _settings.JavaExecutable,
        minMemoryMb = _settings.DefaultMinMemoryMb,
        maxMemoryMb = _settings.DefaultMaxMemoryMb,
        downloadSource = _settings.DownloadSource,
        downloadConcurrency = _settings.DownloadConcurrency,
        downloadMaxRetries = _settings.DownloadMaxRetries,
        downloadCustomMirrorUrl = _settings.DownloadCustomMirrorUrl ?? "",
        versionIsolated = _settings.VersionIsolated,
        useBuiltinJvmArgs = _settings.UseBuiltinJvmArgs,
        extraJvmArgs = _settings.ExtraJvmArgs,
        language = _settings.Language,
        theme = _settings.Theme,
        accountWalkAnimation = _settings.AccountWalkAnimation,
        microsoftLoginEmbedded = _settings.MicrosoftLoginEmbedded,
        curseforgeApiKey = _settings.CurseForgeApiKey,
        windowWidth = _settings.DefaultWindowWidth ?? 854,
        windowHeight = _settings.DefaultWindowHeight ?? 480,
        fullscreen = _settings.DefaultFullscreen,
        globalEnvVars = _settings.GlobalEnvVars,
        launchAutoRetry = _settings.LaunchAutoRetry,
        showGameLogOnLaunch = _settings.ShowGameLogOnLaunch,
        novaOverlayEnabled = _settings.NovaOverlayEnabled,
        resourceCacheEnabled = _settings.ResourceCacheEnabled,
        motionLevel = _settings.UiMotionLevel,
        backgroundMode = _settings.BackgroundMode,
        backgroundFit = _settings.BackgroundFit,
        backgroundImagePath = _settings.BackgroundImagePath ?? "",
        backgroundImageOpacity = _settings.BackgroundImageOpacity,
        backgroundBlurRadius = _settings.BackgroundBlurRadius,
        backgroundMaskOpacity = _settings.BackgroundMaskOpacity ?? 0,
        backgroundFollowTheme = _settings.BackgroundFollowTheme,
        deviceLinkEnabled = _settings.DeviceLinkEnabled,
        deviceName = _settings.DeviceName,
        p2pDownloadEnabled = _settings.P2pDownloadEnabled,
        p2pInternetEnabled = _settings.P2pInternetEnabled,
        p2pInternetUploadMbps = _settings.P2pInternetUploadMbps,
        deviceP2pCrossAccount = _settings.DeviceP2PCrossAccount,
        microsoftTokenPersist = _settings.MicrosoftTokenPersist,
        homeVersionCardMode = _settings.HomeVersionCardMode ?? "installed",
        autoUpdateEnabled = _settings.AutoUpdateEnabled,
        updateManifestUrl = _settings.UpdateManifestUrl ?? "",
    };

    /// <summary>clientToken 规范是 UUID；老数据可能是不带连字符的 32 位十六进制。</summary>
    private static string AsUuid(string token)
    {
        var hex = token.Replace("-", "");
        if (hex.Length != 32 || !hex.All(Uri.IsHexDigit)) return token;
        return $"{hex[..8]}-{hex[8..12]}-{hex[12..16]}-{hex[16..20]}-{hex[20..]}";
    }

    /// <summary>authlib-injector（第三方账户启动必需）：环境变量 → 发布目录 → 仓库资产。</summary>
    private static string? AgentJarPath()
    {
        var env = Environment.GetEnvironmentVariable("STARCLOUD_AGENT_JAR");
        if (!string.IsNullOrWhiteSpace(env) && File.Exists(env)) return env;
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "Assets", "authlib-injector",
                "authlib-injector-1.2.8.jar"),
            Path.Combine(AppContext.BaseDirectory, "..", "dotnet", "src", "Starcloud.App",
                "Assets", "authlib-injector", "authlib-injector-1.2.8.jar"),
        };
        return candidates.Select(Path.GetFullPath).FirstOrDefault(File.Exists);
    }

    /// <summary>校验存档操作目标：根目录必须在游戏目录内，目录名不得含路径符号。</summary>
    private static (string Root, string Folder) SaveTarget(JsonElement p)
    {
        var root = NormalizeGameRoot(p.GetProperty("gameRoot").GetString()!);
        var folder = p.GetProperty("folderName").GetString()!;
        if (string.IsNullOrWhiteSpace(folder) || folder is "." or ".." ||
            folder.IndexOfAny(['/', '\\', ':', '*', '?', '"', '<', '>', '|']) >= 0)
            throw new Exception("非法存档目录名");
        return (root, folder);
    }

    private static string NormalizeGameRoot(string gameRoot)
    {
        var full = Path.GetFullPath(gameRoot);
        var dotMc = Path.GetFullPath(_settings.DotMinecraft);
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (!string.Equals(full, dotMc, comparison) &&
            !full.StartsWith(dotMc + Path.DirectorySeparatorChar, comparison))
            throw new Exception("存档根目录不在游戏目录内");
        return full;
    }

    private static void OpenFolder(string dir)
    {
        if (OperatingSystem.IsWindows())
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"")
            {
                UseShellExecute = true,
            });
        }
        else if (OperatingSystem.IsMacOS())
        {
            Process.Start(new ProcessStartInfo("open", $"\"{dir}\""));
        }
        else
        {
            Process.Start(new ProcessStartInfo("xdg-open", $"\"{dir}\""));
        }
    }

    private static object AccountPayload(StoredAccount account) => new
    {
        account.Uuid,
        name = account.Username,
        account.Type,
        isDefault = account.IsDefault,
        account.ServerName,
        account.ServerAlias,
        account.SkinId,
        account.SkinModel,
        // 凭证只在内存：登录过期后 hasSession=false，UI 可提示重新登录。
        hasSession = _accounts.GetSession(account.Uuid) is not null,
    };

    private static object SkinPayload(SkinEntry entry) => new
    {
        entry.Id,
        entry.Name,
        entry.Model,
        entry.FileName,
        path = _skins.PathOf(entry),
        entry.Source,
        entry.SourceUrl,
        entry.Width,
        entry.Height,
        addedAt = entry.AddedAt.ToString("O"),
    };

    /// <summary>投影文件路径校验：必须真实存在，且落在游戏目录（全局或某实例）之内。</summary>
    private static string LabSafePath(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new Exception("投影路径不能为空");
        var full = Path.GetFullPath(filePath);
        if (!File.Exists(full)) throw new Exception($"投影文件不存在：{filePath}");
        var dotMc = Path.GetFullPath(_settings.DotMinecraft);
        if (!full.StartsWith(dotMc + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new Exception("只能管理游戏目录内的投影文件");
        return full;
    }

    private static string? LabNullableString(JsonElement p, string key) =>
        p.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString()
            : null;

    private static string LabStripState(string state)
    {
        var bracket = state.IndexOf('[');
        return bracket < 0 ? state : state[..bracket];
    }

    private static int LabInt(JsonElement p, string key, int fallback) =>
        p.TryGetProperty(key, out var value) && value.TryGetInt32(out var number)
            ? number
            : fallback;

    // ── 外部插件（v2 沙箱）：清单/权限/安装/启停状态 ─────────────────────────

    /// <summary>与 Windows 端一致的启动器版本（manifest 兼容性校验用）。</summary>
    private const string LauncherVersion = "0.4.0";

    private static readonly object PluginGate = new();

    private static readonly JsonSerializerOptions PluginStateJsonOpts = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private sealed class PluginStateFile
    {
        [JsonPropertyName("plugins")]
        public Dictionary<string, PluginEntryState> Plugins { get; set; } = new();

        [JsonPropertyName("pageTipShown")]
        public bool PageTipShown { get; set; }
    }

    private sealed class PluginEntryState
    {
        [JsonPropertyName("enabled")] public bool Enabled { get; set; }
        [JsonPropertyName("disclaimerAccepted")] public bool DisclaimerAccepted { get; set; }
        [JsonPropertyName("version")] public string Version { get; set; } = "";
        [JsonPropertyName("panelTipShown")] public bool PanelTipShown { get; set; }
    }

    private static PluginStateFile LoadPluginState()
    {
        try
        {
            if (File.Exists(LauncherPaths.PluginStateFile))
                return JsonSerializer.Deserialize<PluginStateFile>(
                    File.ReadAllText(LauncherPaths.PluginStateFile),
                    PluginStateJsonOpts) ?? new PluginStateFile();
        }
        catch
        {
            // 损坏按全新状态处理（与 Windows 端一致）
        }
        return new PluginStateFile();
    }

    private static void SavePluginState(PluginStateFile state)
    {
        Directory.CreateDirectory(LauncherPaths.PluginsDir);
        var tmp = LauncherPaths.PluginStateFile + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(state, PluginStateJsonOpts));
        File.Move(tmp, LauncherPaths.PluginStateFile, overwrite: true);
    }

    private static void SetPluginState(
        string id, Action<PluginEntryState> mutate, bool remove = false)
    {
        lock (PluginGate)
        {
            var state = LoadPluginState();
            if (remove)
            {
                state.Plugins.Remove(id);
            }
            else
            {
                if (!state.Plugins.TryGetValue(id, out var entry))
                    state.Plugins[id] = entry = new PluginEntryState();
                mutate(entry);
            }
            SavePluginState(state);
        }
    }

    private static bool IsPluginEnabled(string id) =>
        LoadPluginState().Plugins.TryGetValue(id, out var entry) && entry.Enabled;

    private static string SafePluginId(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || id is "." or ".." ||
            id.IndexOfAny(['/', '\\', ':', '*', '?', '"', '<', '>', '|']) >= 0)
            throw new Exception("非法插件 id");
        return id;
    }

    private static List<(PluginManifest Manifest, string Dir, bool Official)> ScanPlugins()
    {
        var root = LauncherPaths.PluginUnpackedDir;
        var result = new List<(PluginManifest, string, bool)>();
        if (!Directory.Exists(root)) return result;
        foreach (var dir in Directory.GetDirectories(root))
        {
            var manifestPath = Path.Combine(dir, "manifest.json");
            if (!File.Exists(manifestPath)) continue;
            var manifest = PluginManifest.ParseFile(manifestPath);
            if (manifest is null || manifest.Validate(LauncherVersion).Count > 0) continue;
            result.Add((manifest, dir, IsOfficialPlugin(manifest, dir, manifestPath)));
        }
        return result
            .OrderBy(p => p.Item1.Name, StringComparer.CurrentCulture)
            .ToList();
    }

    private static bool IsOfficialPlugin(
        PluginManifest manifest, string dir, string manifestPath)
    {
        if (!manifest.IsApi2) return manifest.VerifyOfficialSignature(manifestPath);
        var integrity = PluginIntegrity.ParseFile(
            Path.Combine(dir, PluginIntegrity.FileName));
        if (integrity is null || integrity.VerifyFiles(dir).Count > 0) return false;
        return integrity.Verify(out _) == PluginTrustState.Verified;
    }

    private static object PluginPayload(
        PluginManifest manifest, string dir, bool official, PluginStateFile state)
    {
        state.Plugins.TryGetValue(manifest.Id, out var entry);
        return new
        {
            id = manifest.Id,
            name = manifest.Name,
            version = manifest.Version,
            apiVersion = manifest.ApiVersion,
            author = manifest.Author,
            description = manifest.Description,
            permissions = manifest.Permissions,
            optionalPermissions = manifest.OptionalPermissions,
            runtime = manifest.Runtime,
            official,
            enabled = entry?.Enabled ?? false,
            disclaimerAccepted = entry?.DisclaimerAccepted ?? false,
            loaded = _pluginHost.IsLoaded(manifest.Id),
            panelCount = manifest.Contributes?.Panels?.Length ?? 0,
            dir,
            dependencies = manifest.Dependencies,
            conflicts = manifest.Conflicts,
            homepage = manifest.Homepage,
            license = manifest.License,
            keywords = manifest.Keywords,
            api2 = manifest.IsApi2,
        };
    }

    /// <summary>
    /// 安装 .mclplug（zip）：防穿越 → 解压到 staging → 校验 manifest/integrity →
    /// 原子替换 unpacked/&lt;id&gt;/。与 Windows 端 PluginService 同一套规则；
    /// 区别是不启动运行时（Linux 端暂无 v2 视图宿主）。
    /// </summary>
    private static ((PluginManifest Manifest, string Dir, bool Official)? Plugin,
        List<string> Errors) InstallPlugin(string mclplugPath)
    {
        var errors = new List<string>();
        if (!File.Exists(mclplugPath))
        {
            errors.Add($"安装包不存在：{mclplugPath}");
            return (null, errors);
        }
        Directory.CreateDirectory(LauncherPaths.PluginPacksDir);
        Directory.CreateDirectory(LauncherPaths.PluginUnpackedDir);

        var archivePath = Path.Combine(
            LauncherPaths.PluginPacksDir,
            $"{Path.GetFileNameWithoutExtension(mclplugPath)}-{DateTime.Now:yyyyMMdd-HHmmss}.zip");
        try { File.Copy(mclplugPath, archivePath, overwrite: true); }
        catch { /* 归档失败不阻塞安装 */ }

        var staging = Path.Combine(
            LauncherPaths.PluginUnpackedDir,
            ".staging-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            using (var archive = ZipFile.OpenRead(mclplugPath))
            {
                foreach (var entry in archive.Entries)
                {
                    if (string.IsNullOrEmpty(entry.FullName)) continue;
                    var norm = entry.FullName.Replace('\\', '/');
                    if (Path.IsPathRooted(norm) || norm.Split('/').Contains(".."))
                    {
                        errors.Add($"zip 条目路径非法：{entry.FullName}");
                        return (null, errors);
                    }
                }
                if (!archive.Entries.Any(e =>
                        e.FullName.Equals("manifest.json", StringComparison.OrdinalIgnoreCase)))
                {
                    errors.Add("包内缺少 manifest.json（拒绝加载）");
                    return (null, errors);
                }
                archive.ExtractToDirectory(staging);
            }

            var manifestPath = Path.Combine(staging, "manifest.json");
            var manifest = PluginManifest.ParseFile(manifestPath);
            if (manifest is null)
            {
                errors.Add("manifest.json 解析失败");
                return (null, errors);
            }
            errors = manifest.Validate(LauncherVersion);
            if (errors.Count > 0) return (null, errors);

            if (manifest.IsApi2)
            {
                var integrity = PluginIntegrity.ParseFile(
                    Path.Combine(staging, PluginIntegrity.FileName));
                if (integrity is null)
                {
                    errors.Add($"2.0 插件包缺少 {PluginIntegrity.FileName}（整包摘要与签名）");
                    return (null, errors);
                }
                if (!string.Equals(integrity.Id, manifest.Id, StringComparison.Ordinal) ||
                    !string.Equals(integrity.Version, manifest.Version, StringComparison.Ordinal))
                {
                    errors.Add("integrity.json 的 id/version 与 manifest 不一致");
                    return (null, errors);
                }
                var mismatches = integrity.VerifyFiles(staging);
                if (mismatches.Count > 0)
                {
                    errors.AddRange(mismatches);
                    return (null, errors);
                }
                if (integrity.Verify(out var detail) == PluginTrustState.Invalid)
                {
                    errors.Add($"插件签名无效（拒绝安装）：{detail}");
                    return (null, errors);
                }
            }

            var target = Path.Combine(LauncherPaths.PluginUnpackedDir, manifest.Id);
            if (Directory.Exists(target))
            {
                var trash = target + ".old-" + Guid.NewGuid().ToString("N")[..8];
                Directory.Move(target, trash);
                try { Directory.Delete(trash, recursive: true); }
                catch { /* 旧目录删除失败不阻塞新装 */ }
            }
            Directory.Move(staging, target);
            staging = target;

            SetPluginState(manifest.Id, s => s.Version = manifest.Version);
            var installed = (manifest, target,
                IsOfficialPlugin(manifest, target,
                    Path.Combine(target, "manifest.json")));
            return (installed, errors);
        }
        catch (Exception e)
        {
            errors.Add($"安装失败：{e.Message}");
            return (null, errors);
        }
        finally
        {
            try
            {
                if (Directory.Exists(staging) && staging.Contains(".staging-"))
                    Directory.Delete(staging, recursive: true);
            }
            catch { /* 清理失败忽略 */ }
        }
    }

    private static void EnsurePluginStarted(string id, bool allowDisabled = false)
    {
        if (!allowDisabled && !IsPluginEnabled(id))
            throw new Exception("插件未启用，请先启用（第三方插件需要免责确认）");
        if (_pluginHost.IsLoaded(id)) return;
        var installed = ScanPlugins();
        var target = installed.FirstOrDefault(x => x.Manifest.Id == id);
        if (target.Manifest is null) throw new Exception($"插件未安装：{id}");
        var error = _pluginHost.Start(target.Manifest, target.Dir);
        if (error is not null) throw new Exception(error.Message);
    }

    /// <summary>插件宿主 SDK（Python 需要 starcloud_host.py；JS 由 Jint 注入）。</summary>
    private static string PluginSdkPath()
    {
        var env = Environment.GetEnvironmentVariable("STARCLOUD_PLUGIN_SDK");
        if (!string.IsNullOrWhiteSpace(env) && Directory.Exists(env)) return env;
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "Assets", "pluginsdk"),
            Path.Combine(AppContext.BaseDirectory, "..", "dotnet", "src", "Starcloud.App",
                "Assets", "pluginsdk"),
        };
        return candidates.Select(Path.GetFullPath).FirstOrDefault(Directory.Exists) ?? "";
    }

    private static void CollectBindings(PluginViewNode node, HashSet<string> keys)
    {
        if (node.Value.Bind is { } valueBind)
            keys.Add($"{valueBind.Scope}.{valueBind.Key}");
        if (node.Bind is { } bind)
            keys.Add($"{bind.Scope}.{bind.Key}");
        if (node.ItemsBind is { } itemsBind)
            keys.Add($"{itemsBind.Scope}.{itemsBind.Key}");
        foreach (var child in node.Children) CollectBindings(child, keys);
    }

    /// <summary>只有 App 宿主才有的 UI 能力：桥接进程没有窗口，确认/剪贴板按“不可用”处理。</summary>
    private sealed class BridgePluginHostBridge : IPluginHostBridge
    {
        public bool? Confirm(string title, string message) => null;

        public bool? ShowInfo(string title, string message) => null;

        public void OpenPage(string page)
        {
            // 无 UI 页面栈；插件调用只作为提示忽略。
        }

        public string OpenUrl(string url) => OpenExternal(url);

        public string OpenPath(string path) => OpenExternal(path);

        public string? ClipboardText() => null;

        public void SetClipboardText(string text)
        {
            // 无剪贴板访问
        }

        private static string OpenExternal(string target)
        {
            try
            {
                if (OperatingSystem.IsWindows())
                    Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
                else if (OperatingSystem.IsMacOS())
                    Process.Start(new ProcessStartInfo("open", $"\"{target}\""));
                else
                    Process.Start(new ProcessStartInfo("xdg-open", $"\"{target}\""));
                return "已打开";
            }
            catch (Exception e)
            {
                return e.Message;
            }
        }
    }

    /// <summary>版本实例设置：档案原值 + 层叠后的生效值。</summary>
    private static object VersionSettingsPayload(string versionId)
    {
        if (!InstanceLayout.IsValidVersionId(versionId))
            throw new Exception("非法版本 id");
        var dotMc = _settings.DotMinecraft;
        var profile = new InstanceSettingsStore(dotMc).Get(versionId);
        var isolated = InstanceLayout.IsIsolated(profile, _settings);
        var gameRoot = InstanceLayout.GameRoot(dotMc, versionId, isolated);
        var eff = InstanceLayout.Resolve(
            dotMc, versionId, profile, _settings, MemoryAdvisor.Probe(gameRoot));
        return new
        {
            versionId,
            isolation = profile.Isolation,
            memoryMode = profile.MemoryMode ?? "global",
            memoryMinMb = profile.MemoryMinMb,
            memoryMaxMb = profile.MemoryMaxMb,
            javaMode = profile.JavaMode ?? "global",
            javaPath = profile.JavaPath,
            windowMode = profile.WindowMode ?? "global",
            windowWidth = profile.WindowWidth,
            windowHeight = profile.WindowHeight,
            fullscreen = profile.Fullscreen,
            serverAddress = profile.ServerAddress,
            extraJvmArgs = profile.ExtraJvmArgs,
            extraGameArgs = profile.ExtraGameArgs,
            effective = new
            {
                gameRoot,
                isolated,
                minMem = eff.MinMem,
                maxMem = eff.MaxMem,
                java = eff.Java,
                windowW = eff.WindowW,
                windowH = eff.WindowH,
                fullscreen = eff.Fullscreen,
            },
        };
    }

    private static string? NormalizeMode(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.String) return null;
        var value = element.GetString();
        return value is "manual" or "auto" ? value : null;
    }

    private static int? ReadNullableInt(JsonElement element) =>
        element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out var value)
            ? value
            : null;

    private static bool? ReadNullableBool(JsonElement element) =>
        element.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? element.GetBoolean()
            : null;

    private static async Task<string> TitleOf(
        string projectId, Dictionary<string, string> cache)
    {
        lock (cache)
        {
            if (cache.TryGetValue(projectId, out var cached)) return cached;
        }
        var title = await _modrinth.GetProjectTitleAsync(projectId) ?? projectId;
        lock (cache)
        {
            cache[projectId] = title;
        }
        return title;
    }

    /// <summary>版本内容上下文：实例根、隔离、MC 版本、加载器（mods/资源包/光影共用）。</summary>
    private static (string GameRoot, bool Isolated, string McVersion,
        string Loader, string? LoaderVersion) VersionContentContext(string versionId)
    {
        if (!InstanceLayout.IsValidVersionId(versionId))
            throw new Exception("非法版本 id");
        var dotMc = _settings.DotMinecraft;
        var profile = new InstanceSettingsStore(dotMc).Get(versionId);
        var isolated = InstanceLayout.IsIsolated(profile, _settings);
        var root = InstanceLayout.GameRoot(dotMc, versionId, isolated);
        var loader = ContentLibraryService.ResolveLoader(versionId, out var loaderVersion);
        return (root, isolated, ContentLibraryService.ResolveMc(versionId),
            loader, loaderVersion);
    }

    private static string NormalizeKind(string? kind) => kind switch
    {
        "mod" or "resourcepack" or "shader" or "datapack" or "modpack" => kind,
        _ => throw new Exception($"未知内容类别：{kind}"),
    };

    private static string SafeFileName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name is "." or ".." ||
            name.IndexOfAny(['/', '\\', ':', '*', '?', '"', '<', '>', '|']) >= 0)
            throw new Exception("非法文件名");
        return name;
    }

    /// <summary>列出实例内容目录里的 jar/zip（`.disabled` 视为已停用）。</summary>
    private static object[] ContentFiles(string gameRoot, string kind)
    {
        var dir = Path.Combine(gameRoot, InstanceLayout.ContentDirFor(kind));
        if (!Directory.Exists(dir)) return [];
        return Directory.EnumerateFiles(dir)
            .Where(f =>
            {
                var n = Path.GetFileName(f);
                return n.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) ||
                       n.EndsWith(".jar.disabled", StringComparison.OrdinalIgnoreCase) ||
                       n.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ||
                       n.EndsWith(".zip.disabled", StringComparison.OrdinalIgnoreCase);
            })
            .Select(f =>
            {
                var name = Path.GetFileName(f);
                var disabled = name.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase);
                return new
                {
                    fileName = name,
                    displayName = disabled ? name[..^".disabled".Length] : name,
                    enabled = !disabled,
                    sizeBytes = new FileInfo(f).Length,
                    path = f,
                };
            })
            .OrderBy(x => x.displayName, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static async Task RunNovaChatAsync(
        TextWriter stdout, int id, JsonElement parameters)
    {
        try
        {
            var message = parameters.GetProperty("message").GetString() ?? "";
            var versionId = parameters.TryGetProperty("versionId", out var vid) &&
                            vid.ValueKind == JsonValueKind.String
                ? vid.GetString()
                : null;
            if (!string.IsNullOrWhiteSpace(versionId))
                _nova.SetCurrentInstance(versionId);

            var history = new List<NovaChatTurn>();
            if (parameters.TryGetProperty("history", out var h) &&
                h.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in h.EnumerateArray())
                {
                    var role = item.TryGetProperty("role", out var r) &&
                               r.ValueKind == JsonValueKind.String
                        ? r.GetString() ?? "user"
                        : "user";
                    var content = item.TryGetProperty("content", out var c) &&
                                  c.ValueKind == JsonValueKind.String
                        ? c.GetString() ?? ""
                        : "";
                    if (content.Length > 0) history.Add(new NovaChatTurn(role, content));
                }
            }

            var buffer = new StringBuilder();
            NovaReply? full = null;
            await foreach (var delta in _nova.ChatStreamAsync(
                               message, _settings, history,
                               onFullReply: reply =>
                               {
                                   full = reply;
                                   if (reply.Plan is { } plan)
                                   {
                                       var now = DateTime.UtcNow;
                                       foreach (var stale in PendingNovaPlans
                                                    .Where(kv => now - kv.Value.CreatedAt > PendingPlanTtl)
                                                    .Select(kv => kv.Key).ToList())
                                           PendingNovaPlans.TryRemove(stale, out _);
                                       if (PendingNovaPlans.Count > 20)
                                           PendingNovaPlans.Clear();
                                       PendingNovaPlans[plan.Id] = new PendingNovaPlan(plan, now);
                                   }
                               },
                               onToolStarted: tool =>
                                   Emit(stdout, "nova.tool", new { tool })))
            {
                buffer.Append(delta);
                Emit(stdout, "nova.delta", new { text = delta });
            }

            var text = string.IsNullOrEmpty(full?.Text) ? buffer.ToString() : full!.Text;
            Emit(stdout, "nova.done", new
            {
                text,
                fromCloud = full?.FromCloud ?? false,
                planId = full?.Plan?.Id,
                planTitle = full?.Plan?.Title,
                plan = full?.Plan?.Items.Select(i => new { i.Title, i.Detail }),
            });
            Reply(stdout, id, ok: true, result: new { ok = true });
        }
        catch (Exception e)
        {
            Emit(stdout, "nova.failed", new { error = e.Message });
            Reply(stdout, id, ok: false, error: e.Message);
        }
    }

    /// <summary>联机快照 + 提供方/玩家名/节点地区，一次给全（UI 只渲染）。</summary>
    private static object MultiplayerPayload(MultiplayerSnapshot snap)
    {
        var state = snap.State;
        return new
        {
            providers = _multiplayer.Providers.Select(p => new
            {
                p.Id,
                p.DisplayName,
                p.Vendor,
                p.VendorUrl,
                p.Description,
                p.BuiltIn,
                p.SupportsJoin,
                p.SupportsNodes,
                p.SupportsLogs,
            }),
            activeId = snap.ProviderId,
            nickname = _multiplayer.Nickname,
            nodeRegion = _multiplayer.NodeRegion,
            hostPort = _settings.MultiplayerHostPort,
            core = new
            {
                installed = snap.Core.Installed,
                version = snap.Core.Version,
                sessionRunning = snap.Core.SessionRunning,
            },
            state = new
            {
                phase = PhaseKey(state.Phase),
                room = state.Room,
                address = state.Address,
                difficulty = state.Difficulty,
                players = state.Players,
                errorKind = state.ErrorKind,
                error = state.Error,
                isBusy = state.IsBusy,
            },
            lastError = snap.LastError,
        };
    }

    private static string PhaseKey(MultiplayerPhase phase) => phase switch
    {
        MultiplayerPhase.Idle => "idle",
        MultiplayerPhase.HostScanning => "hostScanning",
        MultiplayerPhase.HostStarting => "hostStarting",
        MultiplayerPhase.HostReady => "hostReady",
        MultiplayerPhase.GuestConnecting => "guestConnecting",
        MultiplayerPhase.GuestEntering => "guestEntering",
        MultiplayerPhase.GuestReady => "guestReady",
        _ => "failed",
    };

    private static async Task RunMultiplayerInstallAsync(TextWriter stdout, int id)
    {
        try
        {
            var progress = new Progress<MultiplayerProgress>(p =>
                Emit(stdout, "multiplayer.progress", new
                {
                    stage = p.Stage,
                    bytes = p.Bytes,
                    total = p.Total,
                    speedBps = p.SpeedBps,
                }));
            await _multiplayer.InstallCoreAsync(progress, CancellationToken.None);
            Emit(stdout, "multiplayer.install.done", new { });
            Reply(stdout, id, ok: true, result: new { installed = true });
        }
        catch (Exception e)
        {
            Emit(stdout, "multiplayer.install.failed", new { error = e.Message });
            Reply(stdout, id, ok: false, error: e.Message);
        }
    }

    /// <summary>版本列表条目：目录/JSON/jar/依赖/默认/隔离状态一次给全，UI 不再自己猜。</summary>
    private static object DescribeInstalled(
        InstalledVersionInfo info, InstanceSettingsStore instances)
    {
        var dir = Path.Combine(_settings.DotMinecraft, "versions", info.Id);
        var json = Path.Combine(dir, info.Id + ".json");
        string? inheritsFrom = null;
        string? versionType = null;
        // 整合包的版本 JSON 常没有 inheritsFrom，加载器信息藏在 libraries 里
        // （net.neoforged:neoforge:...），所以按 Win 端口径扫描全文。
        string? jsonText = null;
        var jarExists = false;
        try
        {
            if (File.Exists(json))
            {
                var text = File.ReadAllText(json);
                jsonText = text;
                using var doc = JsonDocument.Parse(text);
                if (doc.RootElement.TryGetProperty("inheritsFrom", out var inh) &&
                    inh.ValueKind == JsonValueKind.String)
                    inheritsFrom = inh.GetString();
                // 版本类型（release / snapshot / old_beta / old_alpha）：
                // 壳端据此选图标（草方块 / 紫水晶 / 圆石 / 泥土），与 Win 端口径一致。
                if (doc.RootElement.TryGetProperty("type", out var tp) &&
                    tp.ValueKind == JsonValueKind.String)
                    versionType = tp.GetString();
            }
            // 与 GameLauncher.ResolveClientJar 的回退口径一致：同名 jar 或目录内唯一客户端 jar。
            jarExists = File.Exists(Path.Combine(dir, info.Id + ".jar")) ||
                Directory.EnumerateFiles(dir, "*.jar").Any(f =>
                    !f.Contains("-sources", StringComparison.OrdinalIgnoreCase) &&
                    !f.Contains("-javadoc", StringComparison.OrdinalIgnoreCase) &&
                    !f.Contains("-dev", StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            // 单个版本读失败不影响整个列表
        }

        return new
        {
            info.Id,
            sizeBytes = info.SizeBytes,
            directory = dir,
            jsonPath = json,
            jarExists,
            inheritsFrom,
            loader = DetectLoader(info.Id, inheritsFrom, jsonText),
            type = versionType ?? InferVersionType(info.Id),
            lastPlayedAt = instances.Get(info.Id).LastPlayedAt?.ToString("O"),
            isDefault = _settings.LastVersion == info.Id,
            isolated = _settings.VersionIsolated,
            favorite = instances.Get(info.Id).Favorite,
            pinned = instances.Get(info.Id).Pinned,
            playSeconds = instances.Get(info.Id).PlaySeconds,
            iconPath = instances.Get(info.Id).IconPath ?? "",
        };
    }

    /// <summary>从版本 id 推断加载器（顺序敏感：neoforge 必须先于 forge）。</summary>
    private static string DetectLoader(string id, string? inheritsFrom, string? jsonText)
    {
        var lower = (id + " " + (inheritsFrom ?? "") + " " + (jsonText ?? "")).ToLowerInvariant();
        if (lower.Contains("neoforge")) return "neoforge";
        if (lower.Contains("forge")) return "forge";
        if (lower.Contains("fabric")) return "fabric";
        if (lower.Contains("quilt")) return "quilt";
        return "vanilla";
    }

    /// <summary>版本 JSON 缺 type 时的兜底推断。</summary>
    private static string InferVersionType(string id)
    {
        var lower = id.ToLowerInvariant();
        if (lower.Contains("-rc") || lower.Contains("-pre") || lower.Contains("-snapshot"))
            return "snapshot";
        return "release";
    }

    // ── 输出 ─────────────────────────────────────────────────────────────────

    private static readonly object StdoutLock = new();

    private static void Reply(TextWriter writer, int id, bool ok, object? result = null, string? error = null)
    {
        WriteLine(writer, JsonSerializer.Serialize(new
        {
            id,
            ok,
            result,
            error,
        }, JsonOpts));
    }

    private static void Emit(TextWriter writer, string eventName, object parameters)
    {
        WriteLine(writer, JsonSerializer.Serialize(new
        {
            @event = eventName,
            @params = parameters,
        }, JsonOpts));
    }

    private static void WriteLine(TextWriter writer, string line)
    {
        lock (StdoutLock)
        {
            writer.WriteLine(line);
            writer.Flush();
        }
    }
}
