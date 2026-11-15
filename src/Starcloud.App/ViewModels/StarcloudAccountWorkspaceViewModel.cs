using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using Starcloud.App.Services;
using Starcloud.Core.Rendering;
using Starcloud.Core.Services;

namespace Starcloud.App.ViewModels;

/// <summary>Account UI state and serialized Core mutations shared by the account pages.</summary>
public sealed class StarcloudAccountWorkspaceViewModel : ObservableObject, IDisposable
{
    private static readonly SemaphoreSlim Changes = new(1, 1);
    private readonly AppServices _services = AppServices.Instance;
    private IReadOnlyList<StarcloudAccountRow> _rows = [];
    private bool _isLoading;
    private string? _errorText;
    private string? _statusText;
    private int _revision;
    private int _avatarRevision;
    private bool _observingSession;
    private Bitmap? _starcloudAvatar;
    private string _starcloudName = "";
    private string _starcloudUserId = "";
    private bool _isStarcloudLoggedIn;
    private static readonly HttpClient AvatarClient = new() { Timeout = TimeSpan.FromSeconds(12), MaxResponseContentBufferSize = 2 * 1024 * 1024 };

    public bool IsStarcloudLoggedIn { get => _isStarcloudLoggedIn; private set => SetProperty(ref _isStarcloudLoggedIn, value); }
    public string StarcloudName { get => _starcloudName; private set { SetProperty(ref _starcloudName, value); OnPropertyChanged(nameof(StarcloudInitial)); } }
    public string StarcloudUserId { get => _starcloudUserId; private set => SetProperty(ref _starcloudUserId, value); }
    public string StarcloudInitial => string.IsNullOrWhiteSpace(StarcloudName) ? "?" : StarcloudName[..1].ToUpperInvariant();
    public Bitmap? StarcloudAvatar { get => _starcloudAvatar; private set { SetProperty(ref _starcloudAvatar, value); OnPropertyChanged(nameof(HasStarcloudAvatar)); } }
    public bool HasStarcloudAvatar => StarcloudAvatar is not null;
    public string AccountCountText => $"{Rows.Count} 个账户";
    public bool HasAccounts => Rows.Count > 0;

    public IReadOnlyList<StarcloudAccountRow> Rows { get => _rows; private set { SetProperty(ref _rows, value); OnPropertyChanged(nameof(IsEmpty)); OnPropertyChanged(nameof(AccountCountText)); OnPropertyChanged(nameof(HasAccounts)); } }
    public bool IsLoading { get => _isLoading; private set { SetProperty(ref _isLoading, value); OnPropertyChanged(nameof(IsEmpty)); } }
    public bool IsEmpty => !IsLoading && Rows.Count == 0 && !HasError;
    public string? ErrorText { get => _errorText; set { SetProperty(ref _errorText, value); OnPropertyChanged(nameof(HasError)); OnPropertyChanged(nameof(IsEmpty)); } }
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorText);
    public string? StatusText { get => _statusText; set { SetProperty(ref _statusText, value); OnPropertyChanged(nameof(HasStatus)); } }
    public bool HasStatus => !string.IsNullOrWhiteSpace(StatusText);

    public async Task RefreshAsync()
    {
        Dispatcher.UIThread.VerifyAccess();
        var revision = ++_revision;
        IsLoading = true;
        ErrorText = null;
        var next = new List<StarcloudAccountRow>();
        try
        {
            await _services.Runtime.EnsureInitializedAsync();
            if (revision != _revision) return;
            if (!_observingSession) { _services.StarcloudId.SessionChanged += OnSessionChanged; _observingSession = true; }
            _ = RefreshStarcloudSessionAsync();
            foreach (var account in _services.Accounts.Accounts.OrderBy(a => a.Type switch { "microsoft" => 0, "offline" => 1, "external" => 2, _ => 3 }).ThenByDescending(a => a.IsDefault))
                next.Add(new StarcloudAccountRow(account));
            await Task.WhenAll(next.Select(row => row.LoadHeadAsync()));
            if (revision != _revision) { foreach (var row in next) row.Dispose(); return; }
            var previous = Rows;
            Rows = next;
            foreach (var row in previous) row.Dispose();
        }
        catch (Exception ex)
        {
            foreach (var row in next) row.Dispose();
            if (revision == _revision) ErrorText = $"读取账户失败：{ex.Message}";
        }
        finally { if (revision == _revision) IsLoading = false; }
    }

    private void OnSessionChanged() => Dispatcher.UIThread.Post(() => _ = RefreshStarcloudSessionAsync());

    private async Task RefreshStarcloudSessionAsync()
    {
        if (!_observingSession) return;
        var revision = ++_avatarRevision;
        var session = _services.StarcloudId.Current;
        IsStarcloudLoggedIn = session is not null;
        StarcloudName = session?.DisplayName ?? "";
        StarcloudUserId = session?.UserId ?? "";
        var previous = StarcloudAvatar;
        StarcloudAvatar = null;
        previous?.Dispose();
        if (!Uri.TryCreate(session?.AvatarUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) return;
        try
        {
            var bytes = await AvatarClient.GetByteArrayAsync(uri);
            using var stream = new MemoryStream(bytes);
            var bitmap = Bitmap.DecodeToWidth(stream, 96);
            if (revision != _avatarRevision) { bitmap.Dispose(); return; }
            StarcloudAvatar = bitmap;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException or ArgumentException or InvalidOperationException)
        {
            // Profile images are optional; retain the real account's initial when unavailable.
        }
    }

    /// <summary>Call on the UI thread after persistence to update Home and other account selectors.</summary>
    public static async Task RefreshLauncherAccountsAsync()
    {
        Dispatcher.UIThread.VerifyAccess();
        var state = LauncherUi.State;
        // If a refresh is in flight, follow it with a fresh snapshot of the committed accounts.
        var wasRefreshing = state.IsRefreshing;
        await state.RefreshAsync();
        if (wasRefreshing) await state.RefreshAsync();
    }

    private static async Task<T> ChangeAsync<T>(Func<AppServices, T> change)
    {
        Dispatcher.UIThread.VerifyAccess();
        await Changes.WaitAsync();
        try
        {
            var services = AppServices.Instance;
            await services.Runtime.EnsureInitializedAsync();
            if (LauncherUi.State.IsLaunching || LauncherUi.State.IsWorking)
                throw new InvalidOperationException("启动或修改游戏期间无法更改账户，请稍后重试。");
            // Finish any Core snapshot before mutating its List<StoredAccount> on the UI thread.
            if (LauncherUi.State.IsRefreshing) await LauncherUi.State.RefreshAsync();
            if (LauncherUi.State.IsLaunching || LauncherUi.State.IsWorking)
                throw new InvalidOperationException("启动或修改游戏期间无法更改账户，请稍后重试。");
            var lastName = services.Settings.LastUsername;
            var result = change(services);
            // 账户变更可能顺带改 LastUsername：统一走 ISettingsStore 的原子写与磁盘 gate。
            if (!string.Equals(lastName, services.Settings.LastUsername, StringComparison.Ordinal))
                await services.SettingsStore.UpdateAsync(x =>
                    x.LastUsername = services.Settings.LastUsername);
            await RefreshLauncherAccountsAsync();
            return result;
        }
        finally { Changes.Release(); }
    }

    public static Task<StoredAccount> AddOfflineAsync(string username) =>
        ChangeAsync(s => s.Accounts.AddOrUpdateOffline(username));

    public static Task<StoredAccount> SaveMicrosoftLoginAsync(MicrosoftAuthService.LoginResult login) => ChangeAsync(s =>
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

    public static Task<StoredAccount> SaveExternalLoginAsync(YggServer server, string alias, YggAuthResult login) => ChangeAsync(s =>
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

    public static Task<bool> SetDefaultAsync(string uuid) => ChangeAsync(s =>
    {
        var account = s.Accounts.Accounts.FirstOrDefault(a => a.Uuid == uuid)
            ?? throw new InvalidOperationException("该账户已被删除，请返回列表刷新。");
        s.Accounts.SetDefault(uuid);
        if (s.LaunchAccount.Mode == account.Type)
        {
            s.Settings.LastUsername = LaunchAccountService.PrefixFor(account.Type) + account.Username;
            // Keep Home's active selection aligned with the newly chosen default.
            LauncherUi.State.SelectedAccount = account;
        }
        return true;
    });

    public static Task<bool> RemoveAsync(string uuid) => ChangeAsync(s =>
    {
        var account = s.Accounts.Accounts.FirstOrDefault(a => a.Uuid == uuid)
            ?? throw new InvalidOperationException("该账户已被删除，请返回列表刷新。");
        s.Accounts.Remove(uuid);
        VerifyCredentialRemoved(LauncherPaths.MicrosoftTokensFile, uuid);
        VerifyCredentialRemoved(LauncherPaths.ExternalTokensFile, uuid);
        if (s.LaunchAccount.Mode == account.Type)
        {
            s.Settings.LastUsername = LaunchAccountService.PrefixFor(account.Type) + (s.Accounts.DefaultOf(account.Type)?.Username ?? "");
        }
        return true;
    });

    public static async Task<bool> SetSkinAsync(string uuid, string? skinId, string? model)
    {
        var result = await ChangeAsync(s =>
        {
            var account = s.Accounts.Accounts.FirstOrDefault(a => a.Uuid == uuid)
                ?? throw new InvalidOperationException("该账户已被删除，请返回列表刷新。");
            if (account.Type == "external") throw new InvalidOperationException("第三方账户的皮肤由认证服务器管理，请前往对应皮肤站修改。");
            if (skinId is not null && new SkinLibraryService().Find(skinId) is null)
                throw new InvalidOperationException("该皮肤已不在本地皮肤库中，请重新选择。");
            s.Accounts.SetSkin(uuid, skinId, model);
            return true;
        });
        var state = LauncherUi.State;
        if (state.SelectedAccount is { } selected && selected.Uuid == uuid)
        {
            // The Core identity is mutable; refresh cannot detect a skin change by identity.
            state.SelectedAccount = null;
            state.SelectedAccount = selected;
        }
        return result;
    }

    private static void VerifyCredentialRemoved(string path, string uuid)
    {
        if (!File.Exists(path)) return;
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        if (document.RootElement.ValueKind != JsonValueKind.Object || document.RootElement.TryGetProperty(uuid, out _))
            throw new IOException("账户身份已移除，但保存的登录凭据未能清除。请检查数据目录权限。");
    }

    public void Dispose()
    {
        ++_revision;
        ++_avatarRevision;
        if (_observingSession) { _services.StarcloudId.SessionChanged -= OnSessionChanged; _observingSession = false; }
        var avatar = StarcloudAvatar;
        StarcloudAvatar = null;
        avatar?.Dispose();
        foreach (var row in Rows) row.Dispose();
        Rows = [];
    }
}

public sealed class StarcloudAccountRow : ObservableObject, IDisposable
{
    private Bitmap? _head;
    private bool _disposed;
    public StarcloudAccountRow(StoredAccount account)
    {
        Uuid = account.Uuid; Username = account.Username; Type = account.Type; IsDefault = account.IsDefault;
        SkinId = account.SkinId; SkinModel = account.SkinModel; ServerBase = account.ServerBase; ServerName = account.ServerName;
        SkinText = SkinId is null ? "" : new SkinLibraryService().Find(SkinId)?.Name ?? "本地皮肤";
    }
    public string Uuid { get; }
    public string Username { get; }
    public string Type { get; }
    public bool IsDefault { get; }
    public string? SkinId { get; }
    public string? SkinModel { get; }
    public string? ServerBase { get; }
    public string? ServerName { get; }
    public string Initial => string.IsNullOrWhiteSpace(Username) ? "?" : Username[..1].ToUpperInvariant();
    public string TypeLabel => Type switch { "offline" => "离线账户", "external" => string.IsNullOrWhiteSpace(ServerName) ? "第三方账户" : "第三方账户 · " + ServerName, _ => "微软账户" };
    public string DefaultActionText => "设为首选" + (Type switch { "offline" => "离线", "external" => "第三方", _ => "微软" }) + "账户";
    public string SkinText { get; }
    public bool HasSkin => !string.IsNullOrWhiteSpace(SkinText);
    public Bitmap? Head { get => _head; private set { SetProperty(ref _head, value); OnPropertyChanged(nameof(HasHead)); } }
    public bool HasHead => Head is not null;

    public async Task LoadHeadAsync()
    {
        try
        {
            var id = SkinId;
            var bytes = await Task.Run(() =>
            {
                var png = string.IsNullOrWhiteSpace(id) ? null : new SkinLibraryService().ReadBytes(id);
                png ??= ReadCachedTexture();
                if (png is null)
                {
                    using var source = AssetLoader.Open(new Uri("avares://Starcloud.App/Assets/Skins/default/steve.png"));
                    using var data = new MemoryStream();
                    source.CopyTo(data);
                    png = data.ToArray();
                }
                return SkinHeadImage.Encode(png);
            });
            if (_disposed) return;
            using var stream = new MemoryStream(bytes);
            Head = new Bitmap(stream);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ArgumentException or SkinTextureException)
        {
            // Invalid or missing local skins keep the visible name initial.
        }
    }

    /// <summary>Reuse the original launcher's existing player texture cache without downloading or changing it.</summary>
    public byte[]? ReadCachedTexture()
    {
        var key = Type switch
        {
            "microsoft" when !string.IsNullOrWhiteSpace(Uuid) => $"m_{Uuid}",
            "external" when !string.IsNullOrWhiteSpace(ServerBase) && !string.IsNullOrWhiteSpace(Uuid) =>
                $"e_{Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(ServerBase)), 0, 4).ToLowerInvariant()}_{Uuid}",
            _ when !string.IsNullOrWhiteSpace(Username) => $"u_{Username}",
            _ => "steve",
        };
        var safe = string.Concat(key.Select(c => char.IsLetterOrDigit(c) || c is '_' or '-' ? c : '_'));
        var path = Path.Combine(LauncherPaths.DataDir, "skin_cache", safe + ".png");
        try
        {
            if (!File.Exists(path)) return null;
            var bytes = File.ReadAllBytes(path);
            return SkinTexture.TryDecode(bytes, out _, out _) ? bytes : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    public void Dispose() { _disposed = true; Head?.Dispose(); Head = null; }
}
