using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Starcloud.App.Services;
using Starcloud.App.Services.Contracts;
using Starcloud.Core.Rendering;
using Starcloud.Core.Services;

namespace Starcloud.App.ViewModels;

/// <summary>Account UI state and serialized Core mutations shared by the account pages.</summary>
public sealed class StarcloudAccountWorkspaceViewModel : ObservableObject, IDisposable
{
    private static readonly SemaphoreSlim Changes = new(1, 1);
    private readonly IAccountWorkspaceService _accounts;

    public StarcloudAccountWorkspaceViewModel() : this(LauncherUi.Accounts) { }

    public StarcloudAccountWorkspaceViewModel(IAccountWorkspaceService accounts) =>
        _accounts = accounts ?? throw new ArgumentNullException(nameof(accounts));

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
            await _accounts.EnsureInitializedAsync();
            if (revision != _revision) return;
            if (!_observingSession) { _accounts.SessionChanged += OnSessionChanged; _observingSession = true; }
            _ = RefreshStarcloudSessionAsync();
            foreach (var account in _accounts.Accounts.OrderBy(a => a.Type switch { "microsoft" => 0, "offline" => 1, "external" => 2, _ => 3 }).ThenByDescending(a => a.IsDefault))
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
        var session = _accounts.CurrentSession;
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

    private static async Task<T> ChangeAsync<T>(Func<IAccountWorkspaceService, Task<T>> change)
    {
        Dispatcher.UIThread.VerifyAccess();
        await Changes.WaitAsync();
        try
        {
            var accounts = LauncherUi.Accounts;
            await accounts.EnsureInitializedAsync();
            if (LauncherUi.State.IsLaunching || LauncherUi.State.IsWorking)
                throw new InvalidOperationException("启动或修改游戏期间无法更改账户，请稍后重试。");
            // Finish any Core snapshot before mutating its List<StoredAccount> on the UI thread.
            if (LauncherUi.State.IsRefreshing) await LauncherUi.State.RefreshAsync();
            if (LauncherUi.State.IsLaunching || LauncherUi.State.IsWorking)
                throw new InvalidOperationException("启动或修改游戏期间无法更改账户，请稍后重试。");
            var result = await change(accounts);
            await RefreshLauncherAccountsAsync();
            return result;
        }
        finally { Changes.Release(); }
    }

    public static Task<StoredAccount> AddOfflineAsync(string username) =>
        ChangeAsync(a => a.AddOfflineAsync(username));

    public static Task<StoredAccount> SaveMicrosoftLoginAsync(MicrosoftAuthService.LoginResult login) =>
        ChangeAsync(a => a.SaveMicrosoftLoginAsync(login));

    public static Task<StoredAccount> SaveExternalLoginAsync(YggServer server, string alias, YggAuthResult login) =>
        ChangeAsync(a => a.SaveExternalLoginAsync(server, alias, login));

    public static Task<bool> SetDefaultAsync(string uuid) => ChangeAsync(a => a.SetDefaultAsync(uuid));

    public static Task<bool> RemoveAsync(string uuid) => ChangeAsync(a => a.RemoveAsync(uuid));

    public static async Task<bool> SetSkinAsync(string uuid, string? skinId, string? model)
    {
        var result = await ChangeAsync(a => a.SetSkinAsync(uuid, skinId, model));
        var state = LauncherUi.State;
        if (state.SelectedAccount is { } selected && selected.Uuid == uuid)
        {
            // The Core identity is mutable; refresh cannot detect a skin change by identity.
            state.SelectedAccount = null;
            state.SelectedAccount = selected;
        }
        return result;
    }

    public void Dispose()
    {
        ++_revision;
        ++_avatarRevision;
        if (_observingSession) { _accounts.SessionChanged -= OnSessionChanged; _observingSession = false; }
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
