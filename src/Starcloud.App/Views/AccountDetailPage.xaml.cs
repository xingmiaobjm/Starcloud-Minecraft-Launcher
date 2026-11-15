using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Starcloud.App.Services;
using Starcloud.App.ViewModels;
using Starcloud.Core.Rendering;
using Starcloud.Core.Services;

namespace Starcloud.App.Views;

public partial class AccountDetailPage : UserControl
{
    private string _uuid;
    private StarcloudAccountRow? _account;
    private List<AccountSkinChoice> _skins = [];
    private WriteableBitmap? _preview;
    private bool _binding;
    private bool _busy;
    private int _revision;
    private int _previewRevision;
    private readonly SkinLibraryService _library = new();

    public AccountDetailPage() : this("") { }
    public AccountDetailPage(string uuid)
    {
        _uuid = uuid;
        AvaloniaXamlLoader.Load(this);
        Find<ListBox>("SectionList").SelectedIndex = 0;
        Loaded += async (_, _) => await RefreshAsync();
        Unloaded += (_, _) => ReleaseImages();
    }

    public string AccountUuid => _uuid;
    public event EventHandler? BackRequested;
    public event EventHandler<string>? AccountRemoved;
    public event EventHandler<string>? ReauthenticateRequested;
    private T Find<T>(string name) where T : Control => this.FindControl<T>(name)!;
    private void Error(string? text)
    {
        Find<TextBlock>("ErrorText").Text = text;
        Find<Border>("ErrorPanel").IsVisible = !string.IsNullOrWhiteSpace(text);
        if (!string.IsNullOrWhiteSpace(text)) Find<Border>("StatusPanel").IsVisible = false;
    }
    private void Status(string text) { Find<TextBlock>("StatusText").Text = text; Find<Border>("StatusPanel").IsVisible = true; Error(null); }
    private void SetBusy(bool value)
    {
        _busy = value;
        Find<StackPanel>("SkinActions").IsEnabled = !value;
        Find<Button>("SetDefaultBtn").IsEnabled = !value && _account?.IsDefault == false;
        Find<Button>("DeleteBtn").IsEnabled = !value && _account is not null;
        Find<Button>("ConfirmDeleteBtn").IsEnabled = !value;
    }

    public async Task ShowAccountAsync(string uuid) { _uuid = uuid; await RefreshAsync(); }
    public async Task RefreshAsync()
    {
        var revision = ++_revision;
        _binding = true;
        try
        {
            await AppServices.Instance.Runtime.EnsureInitializedAsync();
            var saved = AppServices.Instance.Accounts.Accounts.FirstOrDefault(a => a.Uuid == _uuid)
                ?? throw new InvalidOperationException("找不到这个账户，请返回账户列表重新选择。");
            var row = new StarcloudAccountRow(saved);
            await row.LoadHeadAsync();
            if (revision != _revision) { row.Dispose(); return; }
            var previous = _account;
            _account = row;
            DataContext = row;
            previous?.Dispose();
            Find<TextBlock>("HeaderName").Text = row.Username;
            Find<SelectableTextBlock>("ServerText").Text = row.ServerBase ?? (row.Type == "offline" ? "无需认证服务器" : "Microsoft / Xbox / Minecraft");
            var session = AppServices.Instance.Accounts.GetSession(row.Uuid);
            Find<TextBlock>("SessionText").Text = row.Type == "offline" ? "离线身份，无需登录；仅用于单人 / 局域网。"
                : session?.HasAccessToken == true ? "已有会话凭据；有效性将在启动时由认证服务验证。"
                : row.Type == "microsoft" && MicrosoftTokenStore.HasValid(row.Uuid) ? "已保存刷新凭据；启动时尝试续期。" : "尚无可用会话，请重新登录。";
            Find<Button>("ReauthenticateBtn").IsVisible = row.Type != "offline";
            var supportsLocal = row.Type != "external";
            Find<StackPanel>("SkinActions").IsVisible = supportsLocal;
            Find<Border>("LocalSkinLibrary").IsVisible = supportsLocal;
            Find<TextBlock>("SkinUsageText").Text = row.SkinId is null ? "尚未指定本地皮肤；预览使用随附的 Steve 纹理。" : "已指定本地皮肤，可重新选择或取消使用。";
            Find<TextBlock>("SkinNote").Text = row.Type == "external" ? "该账户的真实皮肤由认证服务器提供，此处显示本地默认预览。请到对应皮肤站管理形象。"
                : row.Type == "microsoft" ? "本地皮肤只影响启动器预览及原有本地皮肤注入，不会上传到正版档案。Minecraft 1.19.3 及以上不保证显示本地注入皮肤。"
                : "本地皮肤由原有 Core 服务提供给游戏；Minecraft 1.19.3 及以上不保证显示。";
            Find<ComboBox>("ModelBox").SelectedIndex = row.SkinModel switch { "classic" => 1, "slim" => 2, _ => 0 };
            await LoadSkinChoicesAsync(revision);
            if (revision != _revision) return;
            SetBusy(_busy);
        }
        catch (Exception ex) { if (revision == _revision) { Error(ex.Message); SetBusy(true); } }
        finally { if (revision == _revision) _binding = false; }
        if (revision == _revision) await UpdatePreviewAsync();
    }

    private async Task LoadSkinChoicesAsync(int revision)
    {
        var choices = _library.List().Select(entry => new AccountSkinChoice(entry.Id, entry.Name, "本地皮肤 · " + entry.SizeText, entry.Model, null)).ToList();
        choices.AddRange(SkinPresets.All.Select(preset => new AccountSkinChoice(null, preset.Name, "官方默认 · " + (preset.Slim ? "纤细" : "经典"), preset.Slim ? "slim" : "classic", preset)));
        await Task.WhenAll(choices.Select(choice => choice.LoadHeadAsync(_library)));
        if (revision != _revision) { foreach (var choice in choices) choice.Dispose(); return; }
        var old = _skins;
        _skins = choices;
        Find<ListBox>("SkinList").ItemsSource = _skins.Where(s => s.Preset is null).ToArray();
        Find<ListBox>("DefaultSkinList").ItemsSource = _skins.Where(s => s.Preset is not null).ToArray();
        Find<TextBlock>("SavedSkinCount").Text = $"{_skins.Count(s => s.Preset is null)} 张皮肤 · 选择后预览并应用到该账户";
        var selected = _skins.FirstOrDefault(s => s.SkinId == _account?.SkinId && s.Preset is null);
        Find<ListBox>("SkinList").SelectedItem = selected;
        Find<ListBox>("DefaultSkinList").SelectedItem = selected is null ? _skins.FirstOrDefault(s => s.Preset?.Id == "steve") : null;
        foreach (var choice in old) choice.Dispose();
    }

    private string SelectedModel => (Find<ComboBox>("ModelBox").SelectedItem as ComboBoxItem)?.Tag as string ?? "auto";
    private AccountSkinChoice? SelectedSkin => Find<ListBox>("SkinList").SelectedItem as AccountSkinChoice
        ?? Find<ListBox>("DefaultSkinList").SelectedItem as AccountSkinChoice;
    private async void Skin_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_binding || e.AddedItems.Count == 0) return;
        _binding = true;
        try { Find<ListBox>(ReferenceEquals(sender, Find<ListBox>("SkinList")) ? "DefaultSkinList" : "SkinList").SelectedItem = null; }
        finally { _binding = false; }
        await UpdatePreviewAsync();
    }
    private async void Model_SelectionChanged(object? sender, SelectionChangedEventArgs e) { if (!_binding && _account is not null) await UpdatePreviewAsync(); }
    private async Task UpdatePreviewAsync()
    {
        if (SelectedSkin is not { } choice) return;
        var revision = ++_previewRevision;
        var model = SelectedModel;
        try
        {
            var frame = await Task.Run(() =>
            {
                var bytes = choice.ReadBytes(_library);
                if (bytes is null) throw new InvalidOperationException("皮肤文件缺失，请重新导入。");
                var texture = PngDecoder.Decode(bytes);
                var resolved = SkinTexture.ResolveModel(model == "auto" ? choice.Model : model, texture);
                return SkinRenderer.Render(new SkinModel(texture, resolved == "slim"), new RenderOptions(new Camera(25, 8, 72)), 240, 336);
            });
            if (revision != _previewRevision) return;
            var bitmap = new WriteableBitmap(new PixelSize(frame.Width, frame.Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
            using (var buffer = bitmap.Lock())
            {
                for (var y = 0; y < frame.Height; y++) Marshal.Copy(frame.Bgra, y * frame.Width * 4, buffer.Address + y * buffer.RowBytes, frame.Width * 4);
            }
            var previous = _preview;
            _preview = bitmap;
            Find<Image>("PlayerPreview").Source = bitmap;
            previous?.Dispose();
            Find<TextBlock>("SkinNameText").Text = choice.Name;
            Find<TextBlock>("SkinMetaText").Text = choice.Description;
        }
        catch (Exception ex) { if (revision == _previewRevision) Error($"皮肤预览失败：{ex.Message}"); }
    }

    private async void ApplySkin_Click(object? sender, RoutedEventArgs e)
    {
        if (_busy || _account is null || SelectedSkin is not { } choice) return;
        SetBusy(true);
        try
        {
            var id = choice.SkinId;
            if (id is null)
            {
                var bytes = choice.ReadBytes(_library) ?? throw new InvalidOperationException("默认皮肤资源缺失。");
                var imported = _library.ImportBytes(bytes, choice.Name, "preset", choice.Preset?.Id);
                id = imported.Entry?.Id ?? throw new InvalidOperationException(imported.Error ?? "无法导入默认皮肤。");
            }
            await StarcloudAccountWorkspaceViewModel.SetSkinAsync(_uuid, id, SelectedModel == "auto" ? choice.Model : SelectedModel);
            Status($"已将 {choice.Name} 应用到该账户。");
            await RefreshAsync();
        }
        catch (Exception ex) { Error(ex.Message); }
        finally { SetBusy(false); }
    }

    private async void ImportSkin_Click(object? sender, RoutedEventArgs e)
    {
        if (_busy) return;
        SetBusy(true);
        try
        {
            var top = TopLevel.GetTopLevel(this) ?? throw new InvalidOperationException("无法打开文件选择器。");
            var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "导入 Minecraft 皮肤", AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("PNG 皮肤") { Patterns = ["*.png"], MimeTypes = ["image/png"] }],
            });
            if (files.Count == 0) return;
            await using var input = await files[0].OpenReadAsync();
            using var data = new MemoryStream();
            await input.CopyToAsync(data);
            var imported = _library.ImportBytes(data.ToArray(), Path.GetFileNameWithoutExtension(files[0].Name));
            if (imported.Entry is null) throw new InvalidOperationException(imported.Error ?? "皮肤导入失败。");
            await RefreshAsync();
            Find<ListBox>("SkinList").SelectedItem = _skins.FirstOrDefault(s => s.SkinId == imported.Entry.Id);
            Status("皮肤已导入，预览后点击应用到该账户。");
        }
        catch (Exception ex) { Error(ex.Message); }
        finally { SetBusy(false); }
    }

    private async void ClearSkin_Click(object? sender, RoutedEventArgs e)
    {
        if (_busy || _account is null) return;
        SetBusy(true);
        try { await StarcloudAccountWorkspaceViewModel.SetSkinAsync(_uuid, null, null); await RefreshAsync(); Status("已取消使用本地皮肤。"); }
        catch (Exception ex) { Error(ex.Message); }
        finally { SetBusy(false); }
    }
    private async void SetDefault_Click(object? sender, RoutedEventArgs e)
    {
        if (_busy || _account is null) return;
        SetBusy(true);
        try { await StarcloudAccountWorkspaceViewModel.SetDefaultAsync(_uuid); await RefreshAsync(); Status("已设为此类型的首选账户。"); }
        catch (Exception ex) { Error(ex.Message); }
        finally { SetBusy(false); }
    }
    private void Delete_Click(object? sender, RoutedEventArgs e)
    {
        if (_account is null) return;
        Find<TextBlock>("DeletePrompt").Text = $"确定从启动器删除账户「{_account.Username}」？";
        Find<Border>("DeleteConfirmation").IsVisible = true;
    }
    private void CancelDelete_Click(object? sender, RoutedEventArgs e) => Find<Border>("DeleteConfirmation").IsVisible = false;
    private async void ConfirmDelete_Click(object? sender, RoutedEventArgs e)
    {
        if (_busy || _account is null) return;
        var name = _account.Username;
        SetBusy(true);
        try { await StarcloudAccountWorkspaceViewModel.RemoveAsync(_uuid); AccountRemoved?.Invoke(this, $"已删除账户：{name}"); }
        catch (Exception ex) { Error(ex.Message); SetBusy(false); }
    }
    private void Section_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (this.FindControl<StackPanel>("SkinPanel") is not { } skin) return;
        var info = Find<ListBox>("SectionList").SelectedIndex == 1;
        skin.IsVisible = !info;
        Find<Border>("InfoPanel").IsVisible = info;
    }
    private void Reauthenticate_Click(object? sender, RoutedEventArgs e) { if (_account is { } account) ReauthenticateRequested?.Invoke(this, account.Type); }
    private void Back_Click(object? sender, RoutedEventArgs e) => BackRequested?.Invoke(this, EventArgs.Empty);
    private void ReleaseImages()
    {
        ++_revision; ++_previewRevision;
        Find<Image>("PlayerPreview").Source = null;
        _preview?.Dispose(); _preview = null;
        DataContext = null;
        _account?.Dispose(); _account = null;
        Find<ListBox>("SkinList").ItemsSource = null;
        Find<ListBox>("DefaultSkinList").ItemsSource = null;
        foreach (var skin in _skins) skin.Dispose();
        _skins.Clear();
    }

    private sealed class AccountSkinChoice(string? skinId, string name, string description, string model, SkinPreset? preset) : IDisposable
    {
        public string? SkinId { get; } = skinId;
        public string Name { get; } = name;
        public string Description { get; } = description;
        public string Model { get; } = model;
        public SkinPreset? Preset { get; } = preset;
        public Bitmap? Figure { get; private set; }
        public byte[]? ReadBytes(SkinLibraryService library)
        {
            if (SkinId is not null) return library.ReadBytes(SkinId);
            if (Preset is null) return null;
            using var input = AssetLoader.Open(new Uri("avares://Starcloud.App/Assets/Skins/default/" + Preset.File));
            using var data = new MemoryStream();
            input.CopyTo(data);
            return data.ToArray();
        }
        public async Task LoadHeadAsync(SkinLibraryService library)
        {
            try
            {
                var frame = await Task.Run(() =>
                {
                    var bytes = ReadBytes(library);
                    if (bytes is null) return null;
                    var texture = PngDecoder.Decode(bytes);
                    return SkinRenderer.Render(new SkinModel(texture, SkinTexture.ResolveModel(Model, texture) == "slim"),
                        new RenderOptions(new Camera(25, 8, 72)), 96, 128);
                });
                if (frame is null) return;
                var bitmap = new WriteableBitmap(new PixelSize(frame.Width, frame.Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
                using (var buffer = bitmap.Lock())
                    for (var y = 0; y < frame.Height; y++) Marshal.Copy(frame.Bgra, y * frame.Width * 4, buffer.Address + y * buffer.RowBytes, frame.Width * 4);
                Figure = bitmap;
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or ArgumentException or SkinTextureException) { }
        }
        public void Dispose() { Figure?.Dispose(); Figure = null; }
    }
}
