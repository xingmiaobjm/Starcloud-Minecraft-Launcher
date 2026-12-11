using System.Text.Json;
using Starcloud.App.Services.Contracts;
using Starcloud.Core.Services;

namespace Starcloud.App.Services;

/// <summary>
/// 账户用例实现：串行化持久化变更，统一走 ISettingsStore 写 LastUsername，
/// 凭据落盘后立即回读验证。UI 的忙碌门禁与刷新仍由页面/VM 负责。
/// </summary>
internal sealed class AppAccountWorkspaceService(AppServices services) : IAccountWorkspaceService
{
    private static readonly SemaphoreSlim Changes = new(1, 1);
    private readonly object _sessionGate = new();
    private bool _observingSession;

    public IReadOnlyList<StoredAccount> Accounts => services.Accounts is { } store ? store.Accounts : [];
    public StarcloudSession? CurrentSession => services.StarcloudId?.Current;
    public event Action? SessionChanged;
    public event Action? Changed;

    public async Task EnsureInitializedAsync()
    {
        await services.Runtime.EnsureInitializedAsync().ConfigureAwait(false);
        lock (_sessionGate)
        {
            if (_observingSession) return;
            _observingSession = true;
            services.StarcloudId.SessionChanged += OnSessionChanged;
        }
    }

    private void OnSessionChanged() => SessionChanged?.Invoke();

    public async Task LoginStarcloudAsync(string id, string password, CancellationToken ct)
    {
        await EnsureInitializedAsync().ConfigureAwait(false);
        await services.StarcloudId.LoginAsync(id, password, ct).ConfigureAwait(false);
    }

    // 设备码登录：与密码登录产出的会话同构，只是 api_key 由服务端在授权后直接下发。
    private readonly StarcloudDeviceLoginService _deviceLogin = new();

    public async Task<DeviceCodeTicket> RequestStarcloudDeviceCodeAsync(
        string? clientVersion, CancellationToken ct = default)
    {
        await EnsureInitializedAsync().ConfigureAwait(false);
        return await _deviceLogin.RequestCodeAsync(clientVersion, ct).ConfigureAwait(false);
    }

    public async Task<StarcloudSession> PollStarcloudDeviceLoginAsync(
        DeviceCodeTicket ticket, CancellationToken ct = default)
    {
        await EnsureInitializedAsync().ConfigureAwait(false);
        var result = await _deviceLogin.PollAsync(ticket, ct).ConfigureAwait(false);
        return services.StarcloudId.SaveSession(
            result.ApiKey, result.UserId, result.DisplayName, result.AvatarUrl);
    }

    public void LogoutStarcloud() => services.StarcloudId?.Logout();

    public async Task<int> SendStarcloudEmailCodeAsync(string email, CancellationToken ct = default)
    {
        await EnsureInitializedAsync().ConfigureAwait(false);
        return await services.StarcloudId.SendEmailCodeAsync(email, ct).ConfigureAwait(false);
    }

    public async Task RegisterStarcloudAsync(string id, string password, string email, string code,
        CancellationToken ct = default)
    {
        await EnsureInitializedAsync().ConfigureAwait(false);
        await services.StarcloudId.RegisterAsync(id, password, email, code, ct).ConfigureAwait(false);
    }

    public StoredAccount? Find(string uuid) => Accounts.FirstOrDefault(a => a.Uuid == uuid);
    public AccountSession? GetSession(string uuid) => services.Accounts?.GetSession(uuid);

    public Task<StoredAccount> AddOfflineAsync(string username) =>
        ChangeAsync(s => s.Accounts.AddOrUpdateOffline(username));

    public Task<StoredAccount> SaveMicrosoftLoginAsync(MicrosoftAuthService.LoginResult login) => ChangeAsync(s =>
    {
        if (!Guid.TryParse(login.Uuid, out _) || string.IsNullOrWhiteSpace(login.Username) || string.IsNullOrWhiteSpace(login.AccessToken))
            throw new InvalidOperationException("微软未返回完整的 Minecraft 身份与会话凭据，账户未保存。");
        var account = s.Accounts.AddOrUpdateMicrosoft(login.Uuid, login.Username);
        s.Accounts.SetSession(account.Uuid, new AccountSession(login.AccessToken, login.RefreshToken, login.Xuid));
        if (!string.IsNullOrEmpty(login.RefreshToken))
        {
            MicrosoftTokenStore.SaveNew(account.Uuid, login.RefreshToken);
            // Core logs and swallows credential write failures; verify persistence before success.
            if (!MicrosoftTokenStore.TryGet(account.Uuid, out var saved) || saved != login.RefreshToken)
                throw new IOException("微软授权已完成，但刷新凭据未能保存。请检查数据目录权限后重新登录。");
        }
        return account;
    });

    public Task<StoredAccount> SaveExternalLoginAsync(YggServer server, string alias, YggAuthResult login) => ChangeAsync(s =>
    {
        if (!Guid.TryParse(login.ProfileId, out _) || string.IsNullOrWhiteSpace(login.ProfileName) ||
            string.IsNullOrWhiteSpace(login.AccessToken) || string.IsNullOrWhiteSpace(login.ClientToken))
            throw new InvalidOperationException("认证服务器未返回完整的游戏角色与会话凭据，账户未保存。");
        var account = s.Accounts.AddOrUpdateExternal(login.ProfileId, login.ProfileName, server.Base, alias, server.ServerName);
        account.ClientToken = login.ClientToken;
        s.Accounts.Save();
        s.Accounts.SetSession(account.Uuid, new AccountSession(login.AccessToken));
        if (!ExternalTokenStore.TryGet(account.Uuid, out var persisted) || persisted != login.AccessToken)
            throw new IOException("第三方授权已完成，但会话凭据未能保存。请检查数据目录权限后重新登录。");
        return account;
    });

    public Task<bool> SetDefaultAsync(string uuid) => ChangeAsync(s =>
    {
        var account = s.Accounts.Accounts.FirstOrDefault(a => a.Uuid == uuid)
            ?? throw new InvalidOperationException("该账户已被删除，请返回列表刷新。");
        s.Accounts.SetDefault(uuid);
        if (s.LaunchAccount.Mode == account.Type)
            s.Settings.LastUsername = LaunchAccountService.PrefixFor(account.Type) + account.Username;
        return true;
    });

    public Task<bool> RemoveAsync(string uuid) => ChangeAsync(s =>
    {
        var account = s.Accounts.Accounts.FirstOrDefault(a => a.Uuid == uuid)
            ?? throw new InvalidOperationException("该账户已被删除，请返回列表刷新。");
        s.Accounts.Remove(uuid);
        VerifyCredentialRemoved(LauncherPaths.MicrosoftTokensFile, uuid);
        VerifyCredentialRemoved(LauncherPaths.ExternalTokensFile, uuid);
        if (s.LaunchAccount.Mode == account.Type)
            s.Settings.LastUsername = LaunchAccountService.PrefixFor(account.Type) + (s.Accounts.DefaultOf(account.Type)?.Username ?? "");
        return true;
    });

    public Task<bool> SetSkinAsync(string uuid, string? skinId, string? model) => ChangeAsync(s =>
    {
        var account = s.Accounts.Accounts.FirstOrDefault(a => a.Uuid == uuid)
            ?? throw new InvalidOperationException("该账户已被删除，请返回列表刷新。");
        if (account.Type == "external") throw new InvalidOperationException("第三方账户的皮肤由认证服务器管理，请前往对应皮肤站修改。");
        if (skinId is not null && new SkinLibraryService().Find(skinId) is null)
            throw new InvalidOperationException("该皮肤已不在本地皮肤库中，请重新选择。");
        s.Accounts.SetSkin(uuid, skinId, model);
        return true;
    });

    private async Task<T> ChangeAsync<T>(Func<AppServices, T> change)
    {
        await EnsureInitializedAsync().ConfigureAwait(false);
        await Changes.WaitAsync().ConfigureAwait(false);
        try
        {
            var lastName = services.Settings.LastUsername;
            var result = change(services);
            // 账户变更可能顺带改 LastUsername：统一走 ISettingsStore 的原子写与磁盘 gate。
            if (!string.Equals(lastName, services.Settings.LastUsername, StringComparison.Ordinal))
                await services.SettingsStore.UpdateAsync(x => x.LastUsername = services.Settings.LastUsername).ConfigureAwait(false);
            Changed?.Invoke();
            return result;
        }
        finally { Changes.Release(); }
    }

    private static void VerifyCredentialRemoved(string path, string uuid)
    {
        if (!File.Exists(path)) return;
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        if (document.RootElement.ValueKind != JsonValueKind.Object || document.RootElement.TryGetProperty(uuid, out _))
            throw new IOException("账户身份已移除，但保存的登录凭据未能清除。请检查数据目录权限。");
    }
}
