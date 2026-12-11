using System.Text.Json;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Themes.Fluent;
using Starcloud.App.Services.Contracts;
using Starcloud.Core.Services;

[assembly: AvaloniaTestApplication(typeof(Starcloud.NovaSettings.Tests.NovaSettingsTestApplication))]

namespace Starcloud.NovaSettings.Tests
{
    public sealed class NovaSettingsTestApplication : Application
    {
        public override void Initialize() => Styles.Add(new FluentTheme());
        public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<NovaSettingsTestApplication>()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions());
    }
}

namespace Starcloud.App.Services
{
    // Test-only stand-in for the shared graph. It never reads or writes user settings.
    public sealed class AppServices
    {
        public static AppServices Instance { get; } = new();
        public LauncherSettings Settings { get; private set; } = new();
        public StarcloudIdService StarcloudId { get; } = new();
        public int Writes { get; private set; }
        public event Action? SettingsChanged;

        public AppServices() => SettingsStore = new TestSettingsStore(this);
        public ISettingsStore SettingsStore { get; }

        // NovaPage 组合适配器经此读取会话能力；测试桩提供与 StarcloudId 同源的只读实现。
        public IAccountWorkspaceService AccountsWorkspace { get; } = new TestAccountsWorkspace();

        public void Reset(LauncherSettings settings) { Settings = settings; Writes = 0; }
        internal Task<LauncherSettings> ReadSettingsAsync() => Task.FromResult(Clone(Settings));
        internal Task UpdateSettingsAsync(Action<LauncherSettings> update)
        {
            var candidate = Clone(Settings); update(candidate); Settings = candidate; Writes++;
            SettingsChanged?.Invoke(); return Task.CompletedTask;
        }
        private static LauncherSettings Clone(LauncherSettings value) =>
            JsonSerializer.Deserialize<LauncherSettings>(JsonSerializer.Serialize(value))!;

        /// <summary>页面测试用设置契约：只维护内存状态，不碰用户磁盘。</summary>
        private sealed class TestSettingsStore(AppServices owner) : ISettingsStore
        {
            public LauncherSettings Current => owner.Settings;
            public event Action? Changed
            {
                add => owner.SettingsChanged += value;
                remove => owner.SettingsChanged -= value;
            }
            public Task<LauncherSettings> ReadAsync() => owner.ReadSettingsAsync();
            public Task UpdateAsync(Action<LauncherSettings> update) => owner.UpdateSettingsAsync(update);
            public Task SaveSelectionAsync(string root, string instanceId)
            {
                owner.Settings.LastVersion = instanceId;
                return Task.CompletedTask;
            }
            public Task SelectAccountAsync(string mode, string? uuid) => Task.CompletedTask;
            public Task ChangeDirectoryAsync(string path)
            {
                owner.Settings.DotMinecraft = path;
                return Task.CompletedTask;
            }
            public Task SetHomeModeAsync(string mode) => Task.CompletedTask;
        }
    }

    /// <summary>
    /// 页面测试用会话契约：与桩 StarcloudId 同源（CurrentSession/SessionChanged 直接转发），
    /// 持久化变更不支持——Nova 设置页只读会话，不改游戏账户。
    /// </summary>
    public sealed class TestAccountsWorkspace : IAccountWorkspaceService
    {
        private readonly StarcloudIdService _starcloudId = new();

        public Task EnsureInitializedAsync() => Task.CompletedTask;
        public IReadOnlyList<StoredAccount> Accounts => [];
        public StoredAccount? Find(string uuid) => null;
        public AccountSession? GetSession(string uuid) => null;
        public StarcloudSession? CurrentSession => _starcloudId.Current;
        public event Action? SessionChanged
        {
            add => _starcloudId.SessionChanged += value;
            remove => _starcloudId.SessionChanged -= value;
        }
        public Task LoginStarcloudAsync(string id, string password, CancellationToken ct) => throw new NotSupportedException();
        public Task<DeviceCodeTicket> RequestStarcloudDeviceCodeAsync(string? clientVersion, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<StarcloudSession> PollStarcloudDeviceLoginAsync(DeviceCodeTicket ticket, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> SendStarcloudEmailCodeAsync(string email, CancellationToken ct = default) => throw new NotSupportedException();
        public Task RegisterStarcloudAsync(string id, string password, string email, string code, CancellationToken ct = default) => throw new NotSupportedException();
        public void LogoutStarcloud() => throw new NotSupportedException();
        public Task<StoredAccount> AddOfflineAsync(string username) => throw new NotSupportedException();
        public Task<StoredAccount> SaveMicrosoftLoginAsync(MicrosoftAuthService.LoginResult login) => throw new NotSupportedException();
        public Task<StoredAccount> SaveExternalLoginAsync(YggServer server, string alias, YggAuthResult login) => throw new NotSupportedException();
        public Task<bool> SetDefaultAsync(string uuid) => throw new NotSupportedException();
        public Task<bool> RemoveAsync(string uuid) => throw new NotSupportedException();
        public Task<bool> SetSkinAsync(string uuid, string? skinId, string? model) => throw new NotSupportedException();
        public event Action? Changed { add { } remove { } }
    }

    /// <summary>探针覆盖：除 ProbeEndpointAsync 外全部转发真实适配器，供超时/竞态测试注入受控响应。</summary>
    public sealed class ProbeOverrideNovaServices(INovaPageServices inner) : INovaPageServices
    {
        public Func<string, string, CancellationToken, Task<LlmProbeResult>>? Probe { get; init; }
        public ISettingsStore SettingsStore => inner.SettingsStore;
        public IAccountWorkspaceService Accounts => inner.Accounts;
        public Task<LlmProbeResult> ProbeEndpointAsync(string address, string key, CancellationToken ct) =>
            Probe is { } probe ? probe(address, key, ct) : inner.ProbeEndpointAsync(address, key, ct);
        public Task<IReadOnlyList<NovaPermission>> ReadPermissionsAsync() => inner.ReadPermissionsAsync();
    }
}
