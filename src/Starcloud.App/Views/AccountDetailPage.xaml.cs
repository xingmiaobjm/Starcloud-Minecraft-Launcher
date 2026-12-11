using System.Runtime.InteropServices;
using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Starcloud.App.Services;
using Starcloud.App.Shell;
using Starcloud.App.Ui.Controls;
using Starcloud.App.ViewModels;
using Starcloud.App.Views.Controls;
using Starcloud.App.Views.Dialogs;
using Starcloud.Core.Rendering;
using Starcloud.Core.Services;

namespace Starcloud.App.Views;

public partial class AccountDetailPage : UserControl
{
    private string _uuid;
    private StarcloudAccountRow? _account;
    private List<AccountSkinChoice> _skins = [];
    private bool _binding;
    private bool _busy;
    private int _revision;
    private int _previewRevision;
    private readonly SkinLibraryService _library = new();

    // 长按拖拽排序：按下 → 420ms 长按进入排序态 → 拖动换位 → 松手落盘。
    private DispatcherTimer? _holdTimer;
    private Point _pressPoint;
    private AccountSkinChoice? _pressChoice;
    private ListBoxItem? _pressItem;
    private AccountSkinChoice? _reordering;
    private bool _capturing;
    // 「我的皮肤」列表的条目源：换位用 ObservableCollection.Move 原地移动，不重建容器（重建会掉选中、也会闪）。
    private ObservableCollection<AccountSkinChoice> _skinItems = [];

    public AccountDetailPage() : this("") { }
    public AccountDetailPage(string uuid)
    {
        _uuid = uuid;
        AvaloniaXamlLoader.Load(this);
        // ListBox / ListBoxItem 的类处理器会先处理指针事件并把它们标记为 Handled，XAML 上的普通事件处理器收不到；
        // 这里显式用 handledEventsToo 注册，长按拖拽排序才会真正触发。
        var skinList = Find<ListBox>("SkinList");
        skinList.AddHandler(PointerPressedEvent, SkinList_PointerPressed, RoutingStrategies.Bubble, handledEventsToo: true);
        skinList.AddHandler(PointerMovedEvent, SkinList_PointerMoved, RoutingStrategies.Bubble, handledEventsToo: true);
        skinList.AddHandler(PointerReleasedEvent, SkinList_PointerReleased, RoutingStrategies.Bubble, handledEventsToo: true);
        skinList.AddHandler(PointerCaptureLostEvent, SkinList_PointerCaptureLost, RoutingStrategies.Bubble, handledEventsToo: true);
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
    }
    // 操作结果统一走框架层提示条（左对齐、从左滑入），不再在页面里占一条会挤压布局的横幅。
    private void Status(string text, ToastKind kind = ToastKind.Success, TimeSpan? duration = null) =>
        Toast.Show(this, text, kind, duration);
    private void SetBusy(bool value)
    {
        _busy = value;
        Find<StackPanel>("SkinActions").IsEnabled = !value;
        Find<Button>("SetDefaultBtn").IsEnabled = !value && _account?.IsDefault == false;
        Find<Button>("RemoteSkinBtn").IsEnabled = !value;
        Find<Button>("DeleteBtn").IsEnabled = !value && _account is not null;
    }

    public async Task ShowAccountAsync(string uuid) { _uuid = uuid; await RefreshAsync(); }
    public async Task RefreshAsync()
    {
        var revision = ++_revision;
        // 刷新会重建列表容器：先把长按拖拽的临时状态清干净，避免引用到已经被丢弃的 ListBoxItem。
        ResetReorder();
        _binding = true;
        try
        {
            await LauncherUi.Accounts.EnsureInitializedAsync();
            var saved = LauncherUi.Accounts.Find(_uuid)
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
            var session = LauncherUi.Accounts.GetSession(row.Uuid);
            Find<TextBlock>("SessionText").Text = row.Type == "offline" ? "离线身份，无需登录；仅用于单人 / 局域网。"
                : session?.HasAccessToken == true ? "已有会话凭据；有效性将在启动时由认证服务验证。"
                : row.Type == "microsoft" && MicrosoftTokenStore.HasValid(row.Uuid) ? "已保存刷新凭据；启动时尝试续期。" : "尚无可用会话，请重新登录。";
            Find<Button>("ReauthenticateBtn").IsVisible = row.Type != "offline";
            var supportsLocal = row.Type != "external";
            Find<StackPanel>("SkinActions").IsVisible = supportsLocal;
            Find<ScrollViewer>("LocalSkinLibrary").IsVisible = supportsLocal;
            Find<Button>("RemoteSkinBtn").IsVisible =
                row.Type == "external" && !string.IsNullOrWhiteSpace(row.ServerBase);
            Find<TextBlock>("SkinNote").Text = row.Type == "external" ? "该账户的真实皮肤由认证服务器提供，此处显示本地默认预览。可点“从皮肤站选择…”读取皮肤站衣柜并直接切换。"
                : "";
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
        // 默认皮肤不进「我的皮肤」：用户导入的预设（来源 SkinPresetMigration.PresetSource）只是账户皮肤的载体，
        // 界面上统一由下方「默认皮肤」列表表达，否则「我的皮肤」会凭空多出官方皮肤副本。
        var localEntries = _library.List().Where(entry => entry.Source != SkinPresetMigration.PresetSource).ToList();
        var choices = localEntries.Select(entry => new AccountSkinChoice(entry.Id, entry.Name, "本地皮肤 · " + entry.SizeText, entry.Model, null)).ToList();
        choices.AddRange(SkinPresets.All.Select(preset => new AccountSkinChoice(null, preset.Name, "官方默认 · " + (preset.Slim ? "纤细" : "经典"), preset.Slim ? "slim" : "classic", preset)));
        await Task.WhenAll(choices.Select(choice => choice.LoadHeadAsync(_library)));
        if (revision != _revision) { foreach (var choice in choices) choice.Dispose(); return; }
        var old = _skins;
        _skins = choices;
        _skinItems = new ObservableCollection<AccountSkinChoice>(_skins.Where(s => s.Preset is null));
        Find<ListBox>("SkinList").ItemsSource = _skinItems;
        Find<ListBox>("DefaultSkinList").ItemsSource = _skins.Where(s => s.Preset is not null).ToArray();
        Find<TextBlock>("SavedSkinCount").Text = $"{localEntries.Count} 张皮肤";
        // 当前皮肤若是「默认皮肤」导入的库条目，选中态回落到对应的默认皮肤，避免出现没有宿主的幽灵选中。
        var current = _account?.SkinId is { Length: > 0 } skinId ? _library.Find(skinId) : null;
        var presetInUse = current is { Source: SkinPresetMigration.PresetSource }
            ? SkinPresets.All.FirstOrDefault(preset => preset.Id == current.SourceUrl)
            : null;
        var selected = current is not null && presetInUse is null ? _skins.FirstOrDefault(s => s.SkinId == current.Id) : null;
        Find<ListBox>("SkinList").SelectedItem = selected;
        Find<ListBox>("DefaultSkinList").SelectedItem = selected is null
            ? _skins.FirstOrDefault(s => s.Preset is not null && s.Preset.Id == (presetInUse?.Id ?? "steve"))
            : null;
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
            var skin = await Task.Run(() =>
            {
                var bytes = choice.ReadBytes(_library);
                if (bytes is null) throw new InvalidOperationException("皮肤文件缺失，请重新导入。");
                var texture = PngDecoder.Decode(bytes);
                var resolved = SkinTexture.ResolveModel(model == "auto" ? choice.Model : model, texture);
                return new SkinModel(texture, resolved == "slim");
            });
            if (revision != _previewRevision) return;
            var preview = Find<Skin3DView>("PlayerPreview");
            preview.WalkEnabled = AppServices.Instance.Settings.AccountWalkAnimation;
            preview.Skin = skin;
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
                var preset = choice.Preset ?? throw new InvalidOperationException("默认皮肤信息缺失。");
                // 同一张默认皮肤在库里只保留一份，重复应用不产生副本。
                var existing = _library.List().FirstOrDefault(e =>
                    e.Source == SkinPresetMigration.PresetSource && e.SourceUrl == preset.Id);
                if (existing is null)
                {
                    var bytes = choice.ReadBytes(_library) ?? throw new InvalidOperationException("默认皮肤资源缺失。");
                    existing = _library.ImportBytes(bytes, choice.Name, SkinPresetMigration.PresetSource, preset.Id).Entry
                        ?? throw new InvalidOperationException("无法导入默认皮肤。");
                }
                id = existing.Id;
            }
            await StarcloudAccountWorkspaceViewModel.SetSkinAsync(_uuid, id, SelectedModel == "auto" ? choice.Model : SelectedModel);
            Status($"已将 {choice.Name} 应用到该账户");
            await RefreshAsync();
            var applied = Find<ListBox>("SkinList").ItemsSource?.Cast<AccountSkinChoice>().FirstOrDefault(s => s.SkinId == id);
            if (applied is not null) Find<ListBox>("SkinList").ScrollIntoView(applied);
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
            Status("皮肤已导入，预览后点击应用到该账户");
        }
        catch (Exception ex) { Error(ex.Message); }
        finally { SetBusy(false); }
    }

    private async void ClearSkin_Click(object? sender, RoutedEventArgs e)
    {
        if (_busy || _account is null) return;
        SetBusy(true);
        try { await StarcloudAccountWorkspaceViewModel.SetSkinAsync(_uuid, null, null); await RefreshAsync(); Status("已取消使用本地皮肤"); }
        catch (Exception ex) { Error(ex.Message); }
        finally { SetBusy(false); }
    }

    /// <summary>把 PNG 皮肤拖到「我的皮肤」卡片即导入（支持一次拖多个）。</summary>
    private void SkinDrop_DragOver(object? sender, DragEventArgs e)
    {
        var hasPng = e.DataTransfer?.TryGetFiles()?.OfType<IStorageFile>().Any(IsSkinFile) == true;
        e.DragEffects = hasPng ? DragDropEffects.Copy : DragDropEffects.None;
        (sender as Control)?.Classes.Set("dropActive", hasPng);
        e.Handled = true;
    }

    private void SkinDrop_DragLeave(object? sender, DragEventArgs e)
        => (sender as Control)?.Classes.Set("dropActive", false);

    private async void SkinDrop_Drop(object? sender, DragEventArgs e)
    {
        (sender as Control)?.Classes.Set("dropActive", false);
        var files = e.DataTransfer?.TryGetFiles()?.OfType<IStorageFile>().Where(IsSkinFile).ToArray();
        if (_busy || files is not { Length: > 0 }) return;
        SetBusy(true);
        var imported = new List<SkinEntry>();
        var failures = new List<string>();
        try
        {
            foreach (var file in files)
            {
                try
                {
                    await using var input = await file.OpenReadAsync();
                    using var data = new MemoryStream();
                    await input.CopyToAsync(data);
                    var result = _library.ImportBytes(data.ToArray(), Path.GetFileNameWithoutExtension(file.Name));
                    if (result.Entry is null) failures.Add($"{file.Name}：{result.Error ?? "导入失败"}");
                    else imported.Add(result.Entry);
                }
                catch (Exception ex) { failures.Add($"{file.Name}：{ex.Message}"); }
            }
            if (imported.Count > 0)
            {
                await RefreshAsync();
                Find<ListBox>("SkinList").SelectedItem = _skins.FirstOrDefault(s => s.SkinId == imported[^1].Id);
                Status($"已导入 {imported.Count} 张皮肤，预览后点击应用到该账户");
            }
            if (failures.Count > 0) Error("以下文件未能导入：" + string.Join("；", failures));
        }
        catch (Exception ex) { Error(ex.Message); }
        finally { SetBusy(false); }
    }

    private static bool IsSkinFile(IStorageFile file) =>
        string.Equals(Path.GetExtension(file.Name), ".png", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 长按拖拽排序（「我的皮肤」）：按下后静止 420ms 进入排序态，之后拖到别的卡片上换位，松手落盘。
    /// <para>长按前移动超过 6px 视为普通点击/拖动取消，不打断列表原本的点击选中。</para>
    /// <para>右键在这里先选中该项：右键菜单只作用于「当前右键的那张皮肤」，不依赖菜单项的数据上下文继承。</para>
    /// </summary>
    private void SkinList_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not ListBox list) return;
        if ((e.Source as Control)?.FindAncestorOfType<ListBoxItem>() is not { } item) return;
        if (item.DataContext is not AccountSkinChoice choice) return;
        var point = e.GetCurrentPoint(list);
        if (point.Properties.IsRightButtonPressed)
        {
            list.SelectedItem = choice;
            return;
        }
        if (_busy || !point.Properties.IsLeftButtonPressed) return;
        ResetReorder();
        _pressPoint = point.Position;
        _pressItem = item;
        _pressChoice = choice;
        _holdTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(420) };
        _holdTimer.Tick += (_, _) =>
        {
            CancelHold();
            if (_pressChoice is null || _pressItem is null) return;
            // 列表接管指针时卡片自己会掉一次捕获，那不是「拖拽结束」，用 _capturing 挡掉。
            _capturing = true;
            try { e.Pointer.Capture(list); }
            finally { _capturing = false; }
            if (_pressChoice is null) return;
            _reordering = _pressChoice;
            RefreshReorderVisual();
        };
        _holdTimer.Start();
    }

    private void SkinList_PointerMoved(object? sender, PointerEventArgs e)
    {
        if (sender is not ListBox list || _pressChoice is null) return;
        var pos = e.GetPosition(list);
        if (_reordering is null)
        {
            if (new Vector(pos.X - _pressPoint.X, pos.Y - _pressPoint.Y).Length > 6) CancelHold();
            return;
        }
        var target = ItemIndexAt(list, pos);
        var from = _skinItems.IndexOf(_reordering);
        if (target < 0 || from < 0 || from == target) return;
        // 原地移动：容器复用，选中态与滚动位置都不会被打断。
        _skinItems.Move(from, target);
        RefreshReorderVisual();
    }

    private void SkinList_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        var moved = _reordering;
        if (moved is null) { ResetReorder(); return; }
        var index = _skinItems.IndexOf(moved);
        ResetReorder();
        if (moved.SkinId is not { } id || index < 0) return;
        // 只重排可见条目（默认皮肤载体留在索引里的原位置）。
        if (_library.Move(id, index, entry => entry.Source != SkinPresetMigration.PresetSource))
            Status("顺序已保存");
        else
            Error("顺序保存失败：皮肤库索引读不出来，这次没有写入。");
    }

    private void SkinList_PointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (_capturing) return;
        ResetReorder();
    }

    private void CancelHold()
    {
        _holdTimer?.Stop();
        _holdTimer = null;
    }

    private void ResetReorder()
    {
        CancelHold();
        _pressChoice = null;
        _pressItem = null;
        _reordering = null;
        RefreshReorderVisual();
    }

    /// <summary>排序态只压暗正在拖动的那一张；容器会被复用，所以每次换位后重新对齐，避免残留半透明。</summary>
    private void RefreshReorderVisual()
    {
        foreach (var item in Find<ListBox>("SkinList").GetVisualDescendants().OfType<ListBoxItem>())
            item.Opacity = ReferenceEquals(item.DataContext, _reordering) ? 0.45 : 1;
    }

    /// <summary>指针落在第几个卡片上（用容器的真实布局位置判断，WrapPanel 换行也正确）。</summary>
    private static int ItemIndexAt(ListBox list, Point pos)
    {
        if (list.ItemsPanelRoot is null) return -1;
        foreach (var child in list.ItemsPanelRoot.Children)
        {
            if (child is not ListBoxItem item) continue;
            if (item.TranslatePoint(default, list) is not { } origin) continue;
            if (!new Rect(origin, item.Bounds.Size).Contains(pos)) continue;
            return list.IndexFromContainer(item);
        }
        return -1;
    }

    private AccountSkinChoice? MenuSkin(object? sender) =>
        (sender as Control)?.DataContext as AccountSkinChoice
        ?? Find<ListBox>("SkinList").SelectedItem as AccountSkinChoice;

    private void OpenSkinLocation_Click(object? sender, RoutedEventArgs e)
    {
        if (MenuSkin(sender) is not { SkinId: { } id } || _library.Find(id) is not { } entry) return;
        var path = _library.PathOf(entry);
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception ex) { Error($"无法打开文件所在位置：{ex.Message}"); }
    }

    /// <summary>把皮肤文件本身放进系统剪贴板（可直接粘贴到资源管理器 / 聊天窗口）。</summary>
    private async void CopySkinFile_Click(object? sender, RoutedEventArgs e)
    {
        if (MenuSkin(sender) is not { SkinId: { } id } || _library.Find(id) is not { } entry) return;
        try
        {
            var path = _library.PathOf(entry);
            if (!File.Exists(path)) throw new InvalidOperationException("皮肤文件缺失，无法复制。");
            if (TopLevel.GetTopLevel(this) is not { Clipboard: { } clipboard } top)
                throw new InvalidOperationException("系统剪贴板不可用。");
            var file = await top.StorageProvider.TryGetFileFromPathAsync(path)
                ?? throw new InvalidOperationException("无法读取皮肤文件。");
            await clipboard.SetValueAsync(DataFormat.File, file);
            Status($"已复制「{entry.Name}」到剪贴板");
        }
        catch (Exception ex) { Error($"复制失败：{ex.Message}"); }
    }

    private async void DeleteSkin_Click(object? sender, RoutedEventArgs e)
    {
        if (_busy || MenuSkin(sender) is not { SkinId: { } id } || _library.Find(id) is not { } entry) return;
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        var inUse = _account?.SkinId == id;
        var dialog = new ThemedDialog
        {
            Title = "删除皮肤",
            PrimaryButtonText = "删除",
            CloseButtonText = "取消",
            DefaultButton = DialogButton.Close,
            Content = new TextBlock
            {
                Text = $"确定从本地皮肤库删除「{entry.Name}」？"
                    + (inUse ? "\n\n该皮肤正被此账户使用，删除后会自动取消使用。" : "")
                    + "\n\n皮肤文件会一并删除，无法撤销。",
                TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                MaxWidth = 400,
                Margin = new Thickness(20),
            },
        };
        if (await dialog.ShowAsync(owner) != DialogResult.Primary) return;
        SetBusy(true);
        try
        {
            if (inUse) await StarcloudAccountWorkspaceViewModel.SetSkinAsync(_uuid, null, null);
            if (!_library.Delete(id)) throw new InvalidOperationException("删除失败：皮肤文件可能正被占用。");
            await RefreshAsync();
            Status($"已删除「{entry.Name}」");
        }
        catch (Exception ex) { Error(ex.Message); }
        finally { SetBusy(false); }
    }

    /// <summary>第三方账号：读取皮肤站衣柜并把选中的皮肤设为当前（依赖皮肤站 / authlib-injector）。</summary>
    private async void RemoteSkin_Click(object? sender, RoutedEventArgs e)
    {
        if (_busy || _account is not { Type: "external" } row) return;
        if (string.IsNullOrWhiteSpace(row.ServerBase))
        {
            Error("该账户没有记录皮肤站地址，无法读取衣柜。请先在皮肤站登录后重新添加账户。");
            return;
        }
        if (LauncherUi.Accounts.GetSession(row.Uuid) is not { HasAccessToken: true } session)
        {
            Error("该账户的会话凭据已失效，请先重新登录（点右上角“重新登录”）。");
            return;
        }
        if (TopLevel.GetTopLevel(this) is not Window owner) return;

        var service = new SkinStationService();
        var server = row.ServerBase;
        var token = session.AccessToken;
        SetBusy(true);
        try
        {
            var skins = await service.ListAsync(server, token);
            if (skins.Count == 0)
            {
                Status("皮肤站衣柜是空的：先在皮肤站上传一张皮肤，再回来选择", ToastKind.Info);
                return;
            }

            var list = new ListBox { Height = 300, SelectionMode = SelectionMode.Single };
            list.ItemsSource = skins
                .Select((s, i) => $"{i + 1}. {s.Name} · {(s.Slim ? "纤细" : "经典")}")
                .ToArray();
            list.SelectedIndex = 0;
            var dialog = new ThemedDialog
            {
                Title = "皮肤站衣柜",
                PrimaryButtonText = "设为当前皮肤",
                CloseButtonText = "取消",
                DefaultButton = DialogButton.Primary,
                Content = new StackPanel
                {
                    Spacing = 10,
                    Margin = new Thickness(20),
                    Children =
                    {
                        new TextBlock
                        {
                            Text = $"来自 {SkinStationService.SiteRootOf(server)} 的 {skins.Count} 张皮肤。应用后会立即同步到游戏内（需要皮肤站支持或 authlib-injector）。",
                            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                            MaxWidth = 440,
                        },
                        list,
                    },
                },
            };
            if (await dialog.ShowAsync(owner) != DialogResult.Primary) return;
            if (list.SelectedIndex < 0 || list.SelectedIndex >= skins.Count) return;

            var selected = skins[list.SelectedIndex];
            var message = await service.ApplyAsync(server, token, selected);
            Status($"已切换为「{selected.Name}」：{message}");
        }
        catch (Exception ex) { Error(ex.Message); }
        finally { SetBusy(false); }
    }

    private async void SetDefault_Click(object? sender, RoutedEventArgs e)
    {
        if (_busy || _account is null) return;
        SetBusy(true);
        try { await StarcloudAccountWorkspaceViewModel.SetDefaultAsync(_uuid); await RefreshAsync(); Status("已设为此类型的首选账户"); }
        catch (Exception ex) { Error(ex.Message); }
        finally { SetBusy(false); }
    }
    private async void Delete_Click(object? sender, RoutedEventArgs e)
    {
        if (_busy || _account is null) return;
        // 删除不可撤销，用 Modal 二次确认；默认焦点放在取消上。
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        var name = _account.Username;
        var dialog = new ThemedDialog
        {
            Title = "删除账户",
            PrimaryButtonText = "删除账户",
            CloseButtonText = "取消",
            DefaultButton = DialogButton.Close,
            Content = new TextBlock
            {
                Text = $"确定从启动器删除账户「{name}」？本地记录会一并移除，此操作不可撤销。",
                TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                MaxWidth = 360,
                Margin = new Thickness(20),
            },
        };
        if (await dialog.ShowAsync(owner) != DialogResult.Primary) return;
        SetBusy(true);
        try { await StarcloudAccountWorkspaceViewModel.RemoveAsync(_uuid); AccountRemoved?.Invoke(this, $"已删除账户：{name}"); }
        catch (Exception ex) { Error(ex.Message); SetBusy(false); }
    }
    private async void Section_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (this.FindControl<Control>("SkinPanel") is not { } skin) return;
        if (this.FindControl<Border>("InfoPanel") is not { } infoPanel) return;
        var info = Find<ListBox>("SectionList").SelectedIndex == 1;
        var entering = info ? (Control)infoPanel : skin;
        var leaving = info ? (Control)skin : infoPanel;
        if (entering.IsVisible && !leaving.IsVisible) return;

        // 页面本身不再滚动，只有右侧皮肤库独立滚动；切换分区不会改变整页滚动偏移，
        // 左侧分区卡片保持原位。
        await SectionTransition.PlayAsync(leaving, entering, forward: info);
    }
    private void Reauthenticate_Click(object? sender, RoutedEventArgs e) { if (_account is { } account) ReauthenticateRequested?.Invoke(this, account.Type); }
    private void Back_Click(object? sender, RoutedEventArgs e) => BackRequested?.Invoke(this, EventArgs.Empty);
    private void ReleaseImages()
    {
        ++_revision; ++_previewRevision;
        Find<Skin3DView>("PlayerPreview").Release();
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
