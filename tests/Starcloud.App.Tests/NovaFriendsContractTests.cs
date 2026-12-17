using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Starcloud.App.Services.Contracts;
using Starcloud.App.Views;
using Starcloud.Core.Services;
using Xunit;

namespace Starcloud.App.Tests;

/// <summary>Nova 页与好友页的契约 seam：不启动 AppServices、不碰真实磁盘/网络/真实 Jint。</summary>
public class NovaFriendsContractTests
{
    [AvaloniaFact]
    public async Task Nova_权限档位读取_经契约渲染()
    {
        var services = new FakeNovaServices();
        // 旧文件没有 level 字段的档位（game）→ 用 on 推断为确认档；其余按 level 直读。
        services.Permissions.Add(new NovaPermission(NovaPermissionStore.Computer, Enabled: false, Level: 0));
        services.Permissions.Add(new NovaPermission(NovaPermissionStore.Recording, Enabled: true, Level: 2));
        services.Permissions.Add(new NovaPermission(NovaPermissionStore.GameControl, Enabled: true));
        var page = AttachNova(services, out var window);
        try
        {
            await PumpAsync();

            Assert.Equal("本机保存的许可：关闭（执行服务未接入）",
                page.FindControl<TextBlock>("ComputerPermissionText")!.Text);
            Assert.Equal("本机保存的许可：自主模式（执行服务未接入）",
                page.FindControl<TextBlock>("RecordingPermissionText")!.Text);
            Assert.Equal("本机保存的许可：变更前确认（执行服务未接入）",
                page.FindControl<TextBlock>("GamePermissionText")!.Text);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Nova_会话变化_经契约更新账户区与签到入口()
    {
        var services = new FakeNovaServices();
        var page = AttachNova(services, out var window);
        try
        {
            await PumpAsync();

            // 订阅会话事件前必须先接通工作区的内部观察。
            Assert.True(services.Accounts.EnsureInitializedCalled);
            Assert.True(page.FindControl<Grid>("LoginForm")!.IsVisible);
            Assert.False(page.FindControl<Grid>("AccountInfo")!.IsVisible);
            Assert.Equal("登录后签到", page.FindControl<Button>("CheckinPageBtn")!.Content?.ToString());

            services.Accounts.SetSession(new StarcloudSession("user-1", "Nova用户", "sk-secret-nova", "cloud", DateTime.UtcNow));
            services.Accounts.RaiseSessionChanged();
            await PumpAsync();

            Assert.False(page.FindControl<Grid>("LoginForm")!.IsVisible);
            Assert.True(page.FindControl<Grid>("AccountInfo")!.IsVisible);
            Assert.Equal("Nova用户 · user-1", page.FindControl<TextBlock>("UserSub")!.Text);
            Assert.Equal("签到领 token", page.FindControl<Button>("CheckinPageBtn")!.Content?.ToString());
            // 网关关闭时的额度提示文案随会话刷新重新计算。
            Assert.Equal("云端模型已关闭；开启后可刷新当前账户的额度。",
                page.FindControl<TextBlock>("QuotaHintText")!.Text);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Nova_设置保存_经契约写回并刷新()
    {
        var services = new FakeNovaServices();
        var page = AttachNova(services, out var window);
        try
        {
            await PumpAsync();

            Assert.False(services.Store.Current.NovaGatewayEnabled);
            page.FindControl<ToggleSwitch>("GatewaySwitch")!.IsChecked = true;
            await PumpAsync();

            // 开关事件经契约写入 fake 设置仓，并通过 Changed → ReadAsync 完成页面刷新。
            Assert.True(services.Store.Current.NovaGatewayEnabled);
            Assert.Equal(1, services.Store.UpdateCount);
            Assert.True(page.FindControl<ToggleSwitch>("GatewaySwitch")!.IsChecked);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void 好友页_注入契约后工作区仍由页面持有()
    {
        var services = new FakeNovaServices();
        services.Accounts.SetSession(new StarcloudSession("user-1", "Nova用户", "sk-secret-nova", "cloud", DateTime.UtcNow));
        var page = new FriendsPage(services);
        Dispatcher.UIThread.RunJobs();

        Assert.IsType<FriendsPageWorkspace>(page.DataContext);
        // 未登录态由工作区驱动：会话来源已换成契约注入，未触发刷新前保持登出态。
        Assert.True(page.FindControl<Border>("SignedOutCard")!.IsVisible);
    }

    private static NovaPage AttachNova(INovaPageServices services, out Window window)
    {
        var page = new NovaPage(services);
        window = new Window { Width = 800, Height = 600, Content = page };
        window.Show();
        return page;
    }

    private static async Task PumpAsync()
    {
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();
    }

    private sealed class FakeNovaServices : INovaPageServices, IFriendsServices
    {
        public FakeSettingsStore Store { get; } = new();
        public FakeAccounts Accounts { get; } = new();
        public List<NovaPermission> Permissions { get; } = [];

        ISettingsStore INovaPageServices.SettingsStore => Store;
        IAccountWorkspaceService INovaPageServices.Accounts => Accounts;
        IAccountWorkspaceService IFriendsServices.Accounts => Accounts;

        Task<LlmProbeResult> INovaPageServices.ProbeEndpointAsync(string address, string key, CancellationToken ct) =>
            Task.FromResult(new LlmProbeResult(true, 200, ["nova-loopback"], ""));

        Task<IReadOnlyList<NovaPermission>> INovaPageServices.ReadPermissionsAsync() =>
            Task.FromResult<IReadOnlyList<NovaPermission>>(Permissions);
    }

    private sealed class FakeSettingsStore : ISettingsStore
    {
        public LauncherSettings Current { get; } = new() { NovaGatewayEnabled = false };
        public int UpdateCount { get; private set; }
        public event Action? Changed;
        public Task<LauncherSettings> ReadAsync() => Task.FromResult(Current);
        public Task UpdateAsync(Action<LauncherSettings> update) { update(Current); UpdateCount++; Changed?.Invoke(); return Task.CompletedTask; }
        public Task SaveSelectionAsync(string root, string instanceId) => Task.CompletedTask;
        public Task SelectAccountAsync(string mode, string? uuid) => Task.CompletedTask;
        public Task ChangeDirectoryAsync(string path) => Task.CompletedTask;
        public Task SetHomeModeAsync(string mode) => Task.CompletedTask;
    }

    private sealed class FakeAccounts : IAccountWorkspaceService
    {
        public bool EnsureInitializedCalled { get; private set; }
        public StarcloudSession? CurrentSession { get; private set; }
        public event Action? SessionChanged;
        public event Action? Changed { add { } remove { } }

        public Task EnsureInitializedAsync() { EnsureInitializedCalled = true; return Task.CompletedTask; }
        public Task LoginStarcloudAsync(string id, string password, CancellationToken ct)
        {
            CurrentSession = new StarcloudSession("user-" + id, id, "sk-" + id, "cloud", DateTime.UtcNow);
            SessionChanged?.Invoke();
            return Task.CompletedTask;
        }
        public Task<DeviceCodeTicket> RequestStarcloudDeviceCodeAsync(string? clientVersion, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<StarcloudSession> PollStarcloudDeviceLoginAsync(DeviceCodeTicket ticket, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> SendStarcloudEmailCodeAsync(string email, CancellationToken ct = default) => throw new NotSupportedException();
        public Task RegisterStarcloudAsync(string id, string password, string email, string code, CancellationToken ct = default) => throw new NotSupportedException();
        public void LogoutStarcloud() { CurrentSession = null; SessionChanged?.Invoke(); }
        public void SetSession(StarcloudSession? session) => CurrentSession = session;
        public void RaiseSessionChanged() => SessionChanged?.Invoke();

        public IReadOnlyList<StoredAccount> Accounts { get; } = [];
        public StoredAccount? Find(string uuid) => null;
        public AccountSession? GetSession(string uuid) => null;
        public Task<StoredAccount> AddOfflineAsync(string username) => throw new NotSupportedException();
        public Task<StoredAccount> SaveMicrosoftLoginAsync(MicrosoftAuthService.LoginResult login) => throw new NotSupportedException();
        public Task<StoredAccount> SaveExternalLoginAsync(YggServer server, string alias, YggAuthResult login) => throw new NotSupportedException();
        public Task<bool> SetDefaultAsync(string uuid) => throw new NotSupportedException();
        public Task<bool> RemoveAsync(string uuid) => throw new NotSupportedException();
        public Task<bool> SetSkinAsync(string uuid, string? skinId, string? model) => throw new NotSupportedException();
    }
}
