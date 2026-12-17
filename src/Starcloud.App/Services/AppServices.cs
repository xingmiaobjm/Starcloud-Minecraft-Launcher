using System.Threading.Tasks;
using System.Text.Json;
using Starcloud.App.Services.Contracts;
using Starcloud.App.ViewModels;
using Starcloud.Stellaria.Kernel.Contracts;
using Starcloud.Core.Rendering;
using Starcloud.Core.Services;
using Starcloud.Core.Services.Multiplayer;
using Starcloud.Core.Services.P2P;

namespace Starcloud.App.Services;

/// <summary>One Core service graph and one shared observable state for all launcher pages.</summary>
public sealed partial class AppServices
{
    public static AppServices Instance { get; } = new();
    private readonly SemaphoreSlim _diskGate = new(1, 1);
    private readonly AppDataStore _data;
    private readonly AppBootstrap _bootstrap;
    // 服务图属性由 AppBootstrap 在初始化时填充，因此 setter 是 internal（组合根内部）。
    public LauncherSettings Settings { get => _data.Settings; private set => _data.Settings = value; }
    public AccountStore Accounts { get; internal set; } = null!;
    public DownloadService Download { get; internal set; } = null!;
    public ManifestService Manifest { get; internal set; } = null!;
    public InstallerService Installer { get; internal set; } = null!;
    public JavaService Java { get; internal set; } = null!;
    public GameLauncher Launcher { get; internal set; } = null!;
    public LaunchAccountService LaunchAccount { get; internal set; } = null!;
    public LaunchPreflightService Preflight { get; internal set; } = null!;
    public StarcloudIdService StarcloudId { get; internal set; } = null!;
    /// <summary>局域网/蓝牙/星闪设备互联；同时作为下载管线的本地对等源。</summary>
    public DeviceLinkService DeviceLink { get; internal set; } = null!;
    /// <summary>公网 P2P 传输优化；同时作为下载管线的公网对等源。</summary>
    public InternetP2PService InternetP2P { get; internal set; } = null!;
    /// <summary>联机服务（陶瓦 + 红石联机；提供方在 Core 内注册）</summary>
    public MultiplayerService Multiplayer { get; internal set; } = null!;
    public ILaunchCoordinator LaunchCoordinator { get; }
    public ISettingsStore SettingsStore { get; }
    public IVersionSnapshotService Snapshots { get; }
    public IVersionManagementService VersionManagement { get; }
    public IAppInitialization Initialization { get; }
    public IAccountAvatarService AccountAvatars { get; }
    public IAppRuntime Runtime { get; }
    public IContentDownloadSessionFactory ContentDownloads { get; }
    public IContentDownloadHost ContentDownloadHost { get; }
    public IAccountWorkspaceService AccountsWorkspace { get; }
    public IJavaRuntimeService JavaRuntimes { get; }
    public ISettingsEffects SettingsEffects { get; }
    public event Action? SettingsChanged;
    private AppServices()
    {
        _data = new AppDataStore(_diskGate);
        _bootstrap = new AppBootstrap(this);
        // 先建协调器/适配器：LauncherViewModel 构造时要订阅 GameExited、持有 UI 契约。
        LaunchCoordinator = new LaunchCoordinator(this);
        SettingsStore = new AppSettingsStore(this);
        Snapshots = new AppVersionSnapshotService(this);
        VersionManagement = new AppVersionManagementService(this);
        Initialization = new AppInitialization(this);
        AccountAvatars = new AppAccountAvatarService(this);
        Runtime = new AppRuntimeAdapter(this);
        ContentDownloads = new AppContentDownloadSessionFactory(this);
        ContentDownloadHost = new AppContentDownloadHost(this);
        AccountsWorkspace = new AppAccountWorkspaceService(this);
        JavaRuntimes = new AppJavaRuntimeService(this);
        SettingsEffects = new AppSettingsEffects(this);
    }

    public static Task InitializeAsync() =>
        LauncherUi.EnsureCreated(Instance).InitializeAsync();

    // 初始化/关闭编排移入 AppBootstrap；这里只保留组合根入口。
    internal Task InitializeCoreAsync() => _bootstrap.InitializeCoreAsync();

    internal void RetryInitialization() => _bootstrap.RetryInitialization();

    /// <summary>测试 seam：暴露数据层，避免反射 _diskGate/_data。</summary>
    internal AppDataStore Data => _data;

    internal async Task<LauncherSettings> ReadSettingsAsync()
    {
        await InitializeCoreAsync().ConfigureAwait(false);
        return await _data.ReadSettingsAsync().ConfigureAwait(false);
    }

    internal async Task UpdateSettingsAsync(Action<LauncherSettings> update)
    {
        ArgumentNullException.ThrowIfNull(update);
        await InitializeCoreAsync().ConfigureAwait(false);
        await _data.UpdateSettingsAsync(update).ConfigureAwait(false);
        UiMotion.Configure(Settings.UiAnimationSpeed);
        ApplyP2PSettings(Settings);
        SettingsChanged?.Invoke();
    }

    /// <summary>设置页切换设备互联 / 传输优化后立即生效，不需要重启启动器。</summary>
    internal void ApplyP2PSettings(LauncherSettings settings)
    {
        if (DeviceLink is null || InternetP2P is null) return;
        if (settings.DeviceLinkEnabled) DeviceLink.Start(); else DeviceLink.Stop();
        // Stop 会等待发现循环退出（最多 2 秒），放到后台避免卡住设置页。
        if (settings.P2pInternetEnabled) _ = Task.Run(InternetP2P.Start);
        else _ = Task.Run(InternetP2P.Stop);
    }

    internal async Task<LauncherSnapshot> ReadSnapshotAsync()
    {
        await InitializeCoreAsync().ConfigureAwait(false);
        return await OnDiskAsync(() =>
        {
            var root = Path.GetFullPath(Settings.DotMinecraft);
            var profiles = ReadProfiles(root);
            var warnings = new List<string>();
            if (!Directory.Exists(root)) warnings.Add($"游戏目录不存在：{root}，可在版本页选择已有目录。");
            var versions = new List<LocalVersionItem>();
            var allInstalled = Manifest.ListInstalled(root);
            foreach (var installed in VersionVisibility.Filter(root, allInstalled, includeHidden: true))
            {
                if (!InstanceLayout.IsValidVersionId(installed.Id)) continue;
                var profile = profiles.Get(installed.Id);
                var directory = Path.Combine(root, "versions", installed.Id);
                string type = "release";
                string? readError = null;
                try
                {
                    using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, installed.Id + ".json")));
                    if (json.RootElement.TryGetProperty("type", out var value) && value.ValueKind == JsonValueKind.String)
                        type = value.GetString() ?? type;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
                {
                    readError = $"版本元数据无法读取：{ex.Message}";
                    warnings.Add($"{installed.Id}：{readError}");
                }
                var info = Kernel.Get<ILoaderDetector>().Detect(root, installed.Id);
                versions.Add(new LocalVersionItem(installed.Id, root, info.Kind, type, info.McVersion,
                    profile.Category, InstanceLayout.IsIsolated(profile, Settings), installed.SizeBytes,
                    profile.LastPlayedAt, profile.Pinned, profile.Favorite,
                    LocalVersionAssets.LoadVersionIcon(root, info.Kind, type, profile.IconPath, installed.Id), readError,
                    profile.Hidden)
                { PlaySeconds = profile.PlaySeconds });
            }
            // 顺序固定为添加顺序：当前目录不置顶，避免切换时列表跳动。
            var dirs = (Settings.KnownDotMinecraftDirs ?? [])
                .Append(root)
                .Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(PlatformInfo.PathComparer).ToArray();
            return new LauncherSnapshot(root, dirs, versions, Accounts.Accounts.ToArray(),
                Settings.LastVersion, LaunchAccount.Mode, Settings.HomeVersionCardMode,
                warnings.Count == 0 ? null : string.Join(Environment.NewLine, warnings.Take(5)));
        }).ConfigureAwait(false);
    }

    internal Task SaveSelectionAsync(string root, string id) => OnDiskAsync(() =>
    {
        if (!PlatformInfo.PathComparer.Equals(root, Path.GetFullPath(Settings.DotMinecraft))) return;
        Settings.LastVersion = id;
        Settings.Save();
    });

    internal Task SelectAccountAsync(string mode, string? uuid) => OnDiskAsync(() =>
    {
        LaunchAccount.Mode = mode;
        if (uuid is not null) Accounts.SetDefault(uuid);
        var account = Accounts.DefaultOf(mode);
        Settings.LastUsername = LaunchAccountService.PrefixFor(mode) + (account?.Username ?? "");
        Settings.Save();
    });

    internal Task ChangeDirectoryAsync(string path) => OnDiskAsync(() =>
    {
        var root = Path.GetFullPath(path);
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException($"游戏目录不存在：{root}");
        using (var entries = Directory.EnumerateFileSystemEntries(root).GetEnumerator()) _ = entries.MoveNext();
        Settings.KnownDotMinecraftDirs ??= [];
        if (!Settings.KnownDotMinecraftDirs.Contains(root, PlatformInfo.PathComparer)) Settings.KnownDotMinecraftDirs.Add(root);
        Settings.DotMinecraft = root;
        Settings.Save();
    });

    /// <summary>把目录加入「已知游戏目录」列表，不切换当前目录；displayName 为自定义备注名。</summary>
    internal Task AddKnownDirectoryAsync(string path, string? displayName = null) => OnDiskAsync(() =>
    {
        var root = Path.GetFullPath(path);
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException($"游戏目录不存在：{root}");
        Settings.KnownDotMinecraftDirs ??= [];
        if (!Settings.KnownDotMinecraftDirs.Contains(root, PlatformInfo.PathComparer)) Settings.KnownDotMinecraftDirs.Add(root);
        SetDirectoryNameCore(root, displayName);
        Settings.Save();
    });

    /// <summary>设置或清除目录备注名（null / 空白 = 恢复显示目录名）。</summary>
    internal Task SetDirectoryNameAsync(string path, string? displayName) => OnDiskAsync(() =>
    {
        SetDirectoryNameCore(Path.GetFullPath(path), displayName);
        Settings.Save();
    });

    private void SetDirectoryNameCore(string root, string? displayName)
    {
        Settings.DirectoryNames ??= [];
        foreach (var key in Settings.DirectoryNames.Keys
                     .Where(k => PlatformInfo.PathComparer.Equals(k, root)).ToList())
            Settings.DirectoryNames.Remove(key);
        if (!string.IsNullOrWhiteSpace(displayName))
            Settings.DirectoryNames[root] = displayName.Trim();
    }

    /// <summary>目录在左侧列表中的显示名：有备注用备注，否则用目录名。</summary>
    internal string GetDirectoryName(string path)
    {
        var root = Path.GetFullPath(path);
        if (Settings.DirectoryNames is { } names)
        {
            if (names.TryGetValue(root, out var name) && !string.IsNullOrWhiteSpace(name)) return name;
            foreach (var pair in names)
                if (PlatformInfo.PathComparer.Equals(pair.Key, root) && !string.IsNullOrWhiteSpace(pair.Value))
                    return pair.Value;
        }
        var trimmed = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var leaf = Path.GetFileName(trimmed);
        return string.IsNullOrEmpty(leaf) ? root : leaf;
    }

    /// <summary>从「已知游戏目录」列表移除；当前正在使用的目录不允许移除。</summary>
    internal Task RemoveKnownDirectoryAsync(string path) => OnDiskAsync(() =>
    {
        var root = Path.GetFullPath(path);
        if (PlatformInfo.PathComparer.Equals(root, Path.GetFullPath(Settings.DotMinecraft)))
            throw new InvalidOperationException("不能移除当前正在使用的游戏目录，请先切换到其他目录。");
        Settings.KnownDotMinecraftDirs?.RemoveAll(p => PlatformInfo.PathComparer.Equals(p, root));
        Settings.Save();
    });

    internal Task SetHomeModeAsync(string mode) => OnDiskAsync(() =>
    {
        Settings.HomeVersionCardMode = mode;
        Settings.Save();
    });

    internal Task SetVersionFlagAsync(LocalVersionItem item, bool favorite) => OnDiskAsync(() =>
    {
        var store = ReadProfiles(item.RootDirectory);
        var profile = store.Get(item.Id);
        if (favorite) profile.Favorite = !profile.Favorite;
        else profile.Pinned = !profile.Pinned;
        store.Set(item.Id, profile);
        store.Save();
    });

    internal Task<PreflightReport> CheckVersionAsync(LocalVersionItem item) =>
        OnDiskAsync(() => Preflight.CheckAsync(item.RootDirectory, item.Id));

    internal Task RepairVersionAsync(LocalVersionItem item, IProgress<BatchProgress> progress, CancellationToken ct) =>
        OnDiskAsync(async () =>
        {
            ct.ThrowIfCancellationRequested();
            if (GameSessionGuard.IsVersionAlive(item.RootDirectory, item.Id))
                throw new InvalidOperationException("版本正在运行，请先停止游戏再补全文件。");
            var report = await Preflight.CheckAsync(item.RootDirectory, item.Id, ct).ConfigureAwait(false);
            if (report.MissingParentVersion is { } parent)
                throw new InvalidOperationException($"缺少继承版本 {parent}，请先在下载页安装该版本。");
            if (report.VersionJsonBroken && !report.CanAutoRestoreJson)
                throw new InvalidOperationException("版本 JSON 缺失或损坏且无法自动恢复，请到下载页重新安装。");
            if (report.NeedsRepair)
                await Preflight.EnsureReadyAsync(item.RootDirectory, item.Id, report, Settings, progress, ct).ConfigureAwait(false);
            return true;
        });

    internal Task<VersionProfile> ReadVersionProfileAsync(LocalVersionItem item) => OnDiskAsync(() =>
        JsonSerializer.Deserialize<VersionProfile>(JsonSerializer.Serialize(ReadProfiles(item.RootDirectory).Get(item.Id)))!);

    internal Task UpdateVersionProfileAsync(LocalVersionItem item, Action<VersionProfile> update) => OnDiskAsync(() =>
    {
        if (!Directory.Exists(item.VersionDirectory))
            throw new DirectoryNotFoundException("版本目录已移动或删除，请刷新版本列表后重新打开。");
        var store = ReadProfiles(item.RootDirectory);
        var profile = store.Get(item.Id);
        var previousIsolation = profile.Isolation;
        update(profile);
        if (profile.Isolation != previousIsolation && GameSessionGuard.IsVersionAlive(item.RootDirectory, item.Id))
            throw new InvalidOperationException("游戏正在运行，无法修改此版本的隔离方式。");
        store.Set(item.Id, profile);
        store.Save();
    });

    // Only called after the page confirms the instance name and absolute path.
    internal Task DeleteVersionAsync(LocalVersionItem item) => OnDiskAsync(() =>
    {
        var directory = Path.GetFullPath(item.VersionDirectory);
        var allowedRoot = Path.GetFullPath(Path.Combine(item.RootDirectory, "versions")) + Path.DirectorySeparatorChar;
        if (!directory.StartsWith(allowedRoot, PlatformInfo.IsWindows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
            || !InstanceLayout.IsValidVersionId(item.Id)) throw new InvalidOperationException("版本路径超出游戏目录，已取消删除。");
        if (Directory.Exists(directory) && (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidOperationException("此版本目录为符号链接，请在文件管理器中处理。");
        if (GameSessionGuard.IsVersionAlive(item.RootDirectory, item.Id))
            throw new InvalidOperationException("该版本仍在运行，请关闭游戏后再删除。");
        var store = ReadProfiles(item.RootDirectory);
        InstalledVersionManager.Remove(item.RootDirectory, item.Id);
        store.Remove(item.Id);
        store.Save();
    });

    internal Task<byte[]?> ReadAccountHeadAsync(StoredAccount? account) => Task.Run(() =>
    {
        if (account is null) return null;
        var skins = new SkinLibraryService();
        byte[]? png = string.IsNullOrWhiteSpace(account.SkinId) ? null : skins.ReadBytes(account.SkinId);
        var defaultSkin = Path.Combine(AppContext.BaseDirectory, "Assets", "Skins", "default", "steve.png");
        if (png is null && File.Exists(defaultSkin)) png = File.ReadAllBytes(defaultSkin);
        return png is null ? null : SkinHeadImage.Encode(png);
    });

    internal static InstanceSettingsStore ReadProfiles(string root) => AppDataStore.ReadProfiles(root);

    internal Task OnDiskAsync(Action action) => _data.OnDiskAsync(action);
    internal Task<T> OnDiskAsync<T>(Func<T> action) => _data.OnDiskAsync(action);
    internal Task<T> OnDiskAsync<T>(Func<Task<T>> action) => _data.OnDiskAsync(action);
}

