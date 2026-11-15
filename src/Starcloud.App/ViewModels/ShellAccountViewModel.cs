using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Starcloud.App.Services;
using Starcloud.App.Services.Contracts;

namespace Starcloud.App.ViewModels;

/// <summary>Observes the shared session without loading the entire game-account workspace.</summary>
public sealed class ShellAccountViewModel : ObservableObject, IDisposable
{
    private static readonly HttpClient Images = new() { Timeout = TimeSpan.FromSeconds(12), MaxResponseContentBufferSize = 2 * 1024 * 1024 };
    private readonly CancellationTokenSource _lifetime = new();
    private readonly IAccountWorkspaceService _accounts;
    private Bitmap? _avatar;
    private string _initial = "";
    private bool _observing, _hasSession;
    private int _revision;
    public Bitmap? Avatar { get => _avatar; private set { SetProperty(ref _avatar, value); OnPropertyChanged(nameof(HasAvatar)); } }
    public bool HasAvatar => Avatar is not null;
    public string Initial { get => _initial; private set => SetProperty(ref _initial, value); }
    public bool HasSession { get => _hasSession; private set => SetProperty(ref _hasSession, value); }

    public ShellAccountViewModel() : this(LauncherUi.Accounts) { }

    public ShellAccountViewModel(IAccountWorkspaceService accounts) =>
        _accounts = accounts ?? throw new ArgumentNullException(nameof(accounts));

    public async Task InitializeAsync()
    {
        await _accounts.EnsureInitializedAsync();
        if (_lifetime.IsCancellationRequested) return;
        if (!_observing) { _accounts.SessionChanged += OnSessionChanged; _observing = true; }
        await RefreshAsync();
    }
    private void OnSessionChanged() => Dispatcher.UIThread.Post(async () => await RefreshAsync());
    private async Task RefreshAsync()
    {
        if (_lifetime.IsCancellationRequested) return;
        var revision = ++_revision;
        var session = _accounts.CurrentSession;
        HasSession = session is not null;
        Initial = string.IsNullOrWhiteSpace(session?.DisplayName) ? "?" : System.Globalization.StringInfo.GetNextTextElement(session.DisplayName);
        var previous = Avatar;
        Avatar = null;
        previous?.Dispose();
        if (!Uri.TryCreate(session?.AvatarUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) return;
        try
        {
            var bytes = await Images.GetByteArrayAsync(uri, _lifetime.Token);
            var bitmap = await Task.Run(() => { using var stream = new MemoryStream(bytes); return Bitmap.DecodeToWidth(stream, 96); }, _lifetime.Token);
            if (_lifetime.IsCancellationRequested || revision != _revision) { bitmap.Dispose(); return; }
            Avatar = bitmap;
        }
        catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException or ArgumentException or InvalidOperationException)
        {
            // The account initial remains visible when an optional profile image is unavailable.
        }
    }
    public void Dispose()
    {
        _lifetime.Cancel();
        ++_revision;
        if (_observing) _accounts.SessionChanged -= OnSessionChanged;
        _observing = false;
        var previous = Avatar;
        Avatar = null;
        previous?.Dispose();
    }
}
