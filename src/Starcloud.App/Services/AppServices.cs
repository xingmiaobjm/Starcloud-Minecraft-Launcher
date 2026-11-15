using System.Threading.Tasks;
using System.Text.Json;
using Starcloud.App.Services.Contracts;
using Starcloud.App.ViewModels;
using Starcloud.Core.Kernel.Contracts;
using Starcloud.Core.Rendering;
using Starcloud.Core.Services;

namespace Starcloud.App.Services;

/// <summary>One Core service graph and one shared observable state for all launcher pages.</summary>
public sealed partial class AppServices
{
    public static AppServices Instance { get; } = new();
    private readonly SemaphoreSlim _diskGate = new(1, 1);
    private readonly object _initializationGate = new();
    private Task? _initialization;
    public LauncherSettings Settings { get; private set; } = new();
    public AccountStore Accounts { get; private set; } = null!;
    public DownloadService Download { get; private set; } = null!;
    public ManifestService Manifest { get; private set; } = null!;
    public InstallerService Installer { get; private set; } = null!;
    public JavaService Java { get; private set; } = null!;
    public GameLauncher Launcher { get; private set; } = null!;
    public LaunchAccountService LaunchAccount { get; private set; } = null!;
    public LaunchPreflightService Preflight { get; private set; } = null!;
    public StarcloudIdService StarcloudId { get; private set; } = null!;
    public LauncherViewModel State { get; }
    public ILaunchCoordinator LaunchCoordinator { get; }
    public ISettingsStore SettingsStore { get; }
    public IVersionSnapshotService Snapshots { get; }
    public IVersionManagementService VersionManagement { get; }
    public IAppInitialization Initialization { get; }
    public IAccountAvatarService AccountAvatars { get; }
    public IAppRuntime Runtime { get; }
    public event Action? SettingsChanged;
    private AppServices()
    {
        // 先建协调器/适配器：LauncherViewModel 构造时要订阅 GameExited、持有 UI 契约。
        LaunchCoordinator = new LaunchCoordinator(this);
        SettingsStore = new AppSettingsStore(this);
        Snapshots = new AppVersionSnapshotService(this);
        VersionManagement = new AppVersionManagementService(this);
        Initialization = new AppInitialization(this);
        AccountAvatars = new AppAccountAvatarService(this);
        Runtime = new AppRuntimeAdapter(this);
        State = new LauncherViewModel(SettingsStore, Snapshots, VersionManagement,
            LaunchCoordinator, Initialization, AccountAvatars);
    }
    public static Task InitializeAsync() => Instance.State.InitializeAsync();

    internal Task InitializeCoreAsync()
    {
        lock (_initializationGate)
        {
            if (_shutdownRequested) return Task.FromException(new ObjectDisposedException(nameof(AppServices), "启动器服务正在关闭或已经关闭。"));
            return _initialization ??= Task.Run(async () =>
            {
                // Detect unreadable data before Core's tolerant loaders can replace it on save.
                ValidateJsonFile(LauncherPaths.SettingsFile, JsonValueKind.Object);
                ValidateJsonFile(LauncherPaths.AccountsFile, JsonValueKind.Array);
                Settings = LauncherSettings.Load();
                UiMotion.Configure(Settings.UiAnimationSpeed);
                Accounts = AccountStore.Load();
                await InitializeKernelServicesAsync().ConfigureAwait(false);
                try
                {
                    Installer = new InstallerService(Download);
                    Java = new JavaService(Download);
                    Launcher = new GameLauncher(Installer, Java);
                    LaunchAccount = new LaunchAccountService(Accounts, () => Settings);
                    Preflight = new LaunchPreflightService(Installer, Download, Manifest);
                    StarcloudId = new StarcloudIdService();
                    InitializePluginRuntime();
                }
                catch
                {
                    if (_kernelServices is not null) await _kernelServices.DisposeAsync().ConfigureAwait(false);
                    throw;
                }
            });
        }
    }

    internal void RetryInitialization()
    {
        lock (_initializationGate)
            if (!_shutdownRequested && _initialization?.IsFaulted == true) _initialization = null;
    }

    internal async Task<LauncherSettings> ReadSettingsAsync()
    {
        await InitializeCoreAsync().ConfigureAwait(false);
        return await OnDiskAsync(() => JsonSerializer.Deserialize<LauncherSettings>(
            JsonSerializer.Serialize(Settings, SettingsJson.Options), SettingsJson.Options)!).ConfigureAwait(false);
    }

    internal async Task UpdateSettingsAsync(Action<LauncherSettings> update)
    {
        ArgumentNullException.ThrowIfNull(update);
        await InitializeCoreAsync().ConfigureAwait(false);
        await OnDiskAsync(() =>
        {
            var candidate = JsonSerializer.Deserialize<LauncherSettings>(
                JsonSerializer.Serialize(Settings, SettingsJson.Options), SettingsJson.Options)!;
            update(candidate);
            Directory.CreateDirectory(LauncherPaths.DataDir);
            var temporary = LauncherPaths.SettingsFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporary, JsonSerializer.Serialize(candidate, SettingsJson.Options));
                File.Move(temporary, LauncherPaths.SettingsFile, true);
                Settings = candidate;
                UiMotion.Configure(Settings.UiAnimationSpeed);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }).ConfigureAwait(false);
        SettingsChanged?.Invoke();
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
            foreach (var installed in VersionVisibility.Filter(root, Manifest.ListInstalled(root)))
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
                    LocalVersionAssets.LoadVersionIcon(root, info.Kind, type, profile.IconPath), readError)
                { PlaySeconds = profile.PlaySeconds });
            }
            var dirs = new[] { root }.Concat(Settings.KnownDotMinecraftDirs ?? [])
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

    internal static InstanceSettingsStore ReadProfiles(string root)
    {
        ValidateJsonFile(Path.Combine(root, "starcloud", "version-settings.json"), JsonValueKind.Object);
        return new InstanceSettingsStore(root);
    }
    private static void ValidateJsonFile(string path, JsonValueKind expected)
    {
        if (!File.Exists(path)) return;
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllText(path));
            if (json.RootElement.ValueKind != expected) throw new JsonException("JSON 根节点类型不正确");
            // Validate field types too: Core otherwise catches deserialization errors and
            // returns defaults, which would overwrite the original data on the next save.
            if (PlatformInfo.PathComparer.Equals(path, LauncherPaths.SettingsFile))
                _ = json.RootElement.Deserialize<LauncherSettings>();
            else if (PlatformInfo.PathComparer.Equals(path, LauncherPaths.AccountsFile))
                _ = json.RootElement.Deserialize<List<StoredAccount>>();
            else if (json.RootElement.TryGetProperty("profiles", out var profiles))
            {
                if (profiles.ValueKind != JsonValueKind.Object) throw new JsonException("profiles 必须为对象");
                foreach (var profile in profiles.EnumerateObject())
                    if (profile.Value.ValueKind != JsonValueKind.Null) _ = profile.Value.Deserialize<VersionProfile>();
            }
        }
        catch (JsonException ex) { throw new InvalidDataException($"数据文件无法解析，原文件已保留：{path}。{ex.Message}", ex); }
    }
    internal Task OnDiskAsync(Action action) => OnDiskAsync(() => { action(); return true; });
    internal Task<T> OnDiskAsync<T>(Func<T> action) => Task.Run(async () =>
    {
        await _diskGate.WaitAsync().ConfigureAwait(false);
        try { return action(); }
        finally { _diskGate.Release(); }
    });
    internal Task<T> OnDiskAsync<T>(Func<Task<T>> action) => Task.Run(async () =>
    {
        await _diskGate.WaitAsync().ConfigureAwait(false);
        try { return await action().ConfigureAwait(false); }
        finally { _diskGate.Release(); }
    });
}

