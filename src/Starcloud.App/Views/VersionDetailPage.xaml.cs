using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Starcloud.App.Services;
using Starcloud.App.Services.Contracts;
using Starcloud.App.Shell;
using Starcloud.App.ViewModels;
using Starcloud.App.Views.Controls;
using Starcloud.App.Views.Dialogs;
using Starcloud.Core.Services;
using global::Stellaria.Controls.Controls;

namespace Starcloud.App.Views;

public partial class VersionDetailPage : UserControl
{
    private LocalVersionItem? _item;
    private record EnvRow(Panel Container, TextBox Name, TextBox Value);
    private readonly List<EnvRow> _envRows = new();
    private LauncherSettings? _settings;
    private VersionProfile? _profile;
    private string _gameRoot = "";
    private bool _ready, _loading, _saving, _working, _polling, _loadedSuccessfully;
    private int _generation, _contentGeneration;
    private CancellationTokenSource? _contentCancellation;
    private IReadOnlyList<VersionDetailContentEntry> _contentEntries = [];
    private readonly Dictionary<string, UpdateCheckResult> _contentUpdates = new(PlatformInfo.PathComparer);
    private readonly DispatcherTimer _runningTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly IVersionDetailServices _services;
    private T Named<T>(string name) where T : Control => this.FindControl<T>(name)!;

    public VersionDetailPage() : this(new AppVersionDetailServices(AppServices.Instance)) { }

    public VersionDetailPage(IVersionDetailServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        AvaloniaXamlLoader.Load(this);
        _ready = true; // XAML can raise SelectionChanged before subsequent named elements exist.
        InitializeSettingsInteractions();
        InitializeAutoSave();
        SetSection(0);
        _runningTimer.Tick += async (_, _) => await RefreshRunningAsync();
        AttachedToVisualTree += async (_, _) => { _runningTimer.Start(); await EnsureJavaCandidatesAsync(); };
        DetachedFromVisualTree += (_, _) =>
        {
            _runningTimer.Stop();
            ++_generation;
            CancelContent();
            CancelJavaScan();
        };
    }

    public Task OpenAsync(string versionId) => OpenCoreAsync(versionId, null);
    public Task OpenAsync(LocalVersionItem item) => OpenCoreAsync(item.Id, item);
    public string? CurrentVersionId => !_loading && _loadedSuccessfully ? _item?.Id : null;

    private async Task OpenCoreAsync(string versionId, LocalVersionItem? suppliedItem)
    {
        if (_autoSaveSession is not null && !await FlushAutoSaveAsync()) return;
        BeginAutoSaveLoad();
        CancelJavaScan();
        var generation = ++_generation;
        _loading = true; _loadedSuccessfully = false; _item = null; _profile = null; CancelContent(); UpdateAvailability();
        try
        {
            await _services.EnsureInitializedAsync();
            if (generation != _generation) return;
            var item = suppliedItem ?? LauncherUi.State.InstalledVersions.FirstOrDefault(v => v.Id == versionId)
                ?? throw new InvalidOperationException($"未找到已安装版本 {versionId}。");
            var profile = await _services.VersionManagement.ReadProfileAsync(item);
            if (generation != _generation) return;
            await DisplayAsync(item, profile, _services.Settings, generation);
            if (generation == _generation) _loadedSuccessfully = true;
        }
        catch (Exception error)
        {
            if (generation == _generation) Named<TextBlock>("StatusText").Text = $"加载失败：{error.Message}";
        }
        finally
        {
            if (generation == _generation)
            {
                _loading = false;
                UpdateAvailability();
                if (_loadedSuccessfully) CompleteAutoSaveLoad();
            }
        }
        await EnsureJavaCandidatesAsync();
    }

    private async Task DisplayAsync(LocalVersionItem item, VersionProfile profile, LauncherSettings settings, int generation)
    {
        _item = item; _settings = settings; _profile = profile;
        _contentEntries = [];
        _contentUpdates.Clear();
        Named<StackPanel>("BackupRows").Children.Clear();
        Named<TextBlock>("BackupStatus").Text = "";
        Named<TextBlock>("BackupHint").Text = "";
        _gameRoot = InstanceLayout.GameRoot(item.RootDirectory, item.Id, InstanceLayout.IsIsolated(profile, settings), profile);
        Named<TextBlock>("VersionTitle").Text = item.Id;
        Named<Image>("IconImage").Source = item.Icon;
        Named<Image>("IconImage").IsVisible = item.Icon is not null;
        Named<TextBlock>("IconFallback").IsVisible = item.Icon is null;
        UpdateHeader(profile);
        Named<TextBlock>("GameRootText").Text = _gameRoot;
        Named<TextBlock>("LastPlayedText").Text = item.LastPlayedText;
        Named<TextBox>("CategoryInput").Text = profile.Category;
        Named<TextBox>("NoteInput").Text = profile.Note;
        Named<RadioButtons>("IsolationInput").SelectedIndex = profile.Isolation switch { "shared" => 1, "isolated" => 2, _ => 0 };
        Named<TextBox>("GameDirectoryInput").Text = profile.GameDirectory;
        Named<RadioButtons>("MemoryModeInput").SelectedIndex = VersionDetailProfileEdit.ModeIndex(profile.MemoryMode, profile.MemoryMaxMb is not null);
        InitializeMemory(profile, settings);
        Named<RadioButtons>("JavaModeInput").SelectedIndex = VersionDetailProfileEdit.ModeIndex(profile.JavaMode, profile.JavaPath is not null);
        InitializeJava(profile);
        Named<RadioButtons>("WindowModeInput").SelectedIndex = VersionDetailProfileEdit.ModeIndex(profile.WindowMode, profile.WindowWidth is not null);
        Named<NumberBox>("WidthInput").Value = profile.WindowWidth ?? settings.DefaultWindowWidth ?? 1280;
        Named<NumberBox>("HeightInput").Value = profile.WindowHeight ?? settings.DefaultWindowHeight ?? 720;
        Named<RadioButtons>("FullscreenInput").SelectedIndex = profile.Fullscreen switch { true => 1, false => 2, _ => 0 };
        InitializeLanguage(profile.LanguageOverride);
        Named<TextBox>("ServerInput").Text = profile.ServerAddress;
        InitializeEnvironmentPanel(profile.EnvVars);
        Named<TextBox>("PreCommandInput").Text = profile.PreLaunchCommand;
        Named<TextBox>("PostCommandInput").Text = profile.PostLaunchCommand;
        Named<TextBox>("JvmArgumentsInput").Text = string.Join(Environment.NewLine, profile.ExtraJvmArgs);
        Named<TextBox>("GameArgumentsInput").Text = string.Join(Environment.NewLine, profile.ExtraGameArgs);
        Named<TextBlock>("StatusText").Text = item.MetadataError ?? "";
        Named<TextBlock>("ConflictText").Text = "";
        Named<ListBox>("NavList").SelectedIndex = 0; SetSection(0);
        Named<ListBox>("ContentCategories").SelectedIndex = 0;
        UpdateModes();
        Named<ListBox>("VersionFiles").ItemsSource = null;
        var files = await Task.Run(() => Directory.EnumerateFiles(item.VersionDirectory).OrderBy(Path.GetFileName, StringComparer.CurrentCultureIgnoreCase)
            .Take(200).Select(path => { var file = new FileInfo(path); return $"{file.Name}    {file.Length / 1024d:N1} KB"; }).ToArray());
        if (generation != _generation) return;
        Named<ListBox>("VersionFiles").ItemsSource = files;
        await RefreshRunningAsync();
    }

    private void UpdateHeader(VersionProfile profile)
    {
        Named<TextBlock>("CategoryBadgeText").Text = profile.Category;
        Named<Border>("CategoryBadge").IsVisible = !string.IsNullOrWhiteSpace(profile.Category);
        Named<Border>("IsolatedBadge").IsVisible = _settings is not null && InstanceLayout.IsIsolated(profile, _settings);
    }

    private int _sectionIndex = -1;
    private void SetSection(int index)
    {
        if (!_ready) return;
        var names = new[] { "SecOverview", "SecContent", "SecSettings", "SecArgs", "SecBackup" };
        if (index < 0 || index >= names.Length) return;
        var previous = _sectionIndex;
        _sectionIndex = index;
        var entering = Named<StackPanel>(names[index]);
        var leaving = previous >= 0 && previous < names.Length && previous != index
            ? Named<StackPanel>(names[previous])
            : null;

        for (var i = 0; i < names.Length; i++)
            if (i != index && (leaving is null || i != previous))
                Named<StackPanel>(names[i]).IsVisible = false;

        Named<ScrollViewer>("DetailScroll").Offset = new Vector(0, 0);

        if (leaving is null) entering.IsVisible = true;
        else _ = SectionTransition.PlayAsync(leaving, entering, forward: index > previous);
    }
    private async void Nav_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_ready || !ReferenceEquals(e.Source, sender)) return;
        var index = Named<ListBox>("NavList").SelectedIndex; SetSection(index);
        if (index == 1 && !_loading) await RefreshContentAsync();
        else if (index == 4 && !_loading) RefreshBackups();
    }
    private async void Category_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    { if (_ready && !_loading && ReferenceEquals(e.Source, sender)) { _contentUpdates.Clear(); await RefreshContentAsync(); } }
    private async void Mode_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_ready || _loading) return;
        if (ReferenceEquals(sender, Named<RadioButtons>("MemoryModeInput")) && Named<RadioButtons>("MemoryModeInput").SelectedIndex == 2) _memoryEdited = true;
        UpdateModes();
        await EnsureJavaCandidatesAsync();
    }
    private void UpdateModes()
    {
        Named<StackPanel>("MemoryManualPanel").IsVisible = Named<RadioButtons>("MemoryModeInput").SelectedIndex == 2;
        Named<Grid>("JavaManualPanel").IsVisible = Named<RadioButtons>("JavaModeInput").SelectedIndex == 2;
        Named<StackPanel>("WindowManualPanel").IsVisible = Named<RadioButtons>("WindowModeInput").SelectedIndex == 2;
        UpdateSettingHints();
        UpdateGameRootPreview();
    }
    private void UpdateGameRootPreview()
    {
        if (_item is not { } item || _settings is null) return;
        var isolated = Named<RadioButtons>("IsolationInput").SelectedIndex switch { 1 => false, 2 => true, _ => _settings.VersionIsolated };
        var custom = Named<TextBox>("GameDirectoryInput").Text;
        var preview = new VersionProfile { GameDirectory = custom };
        Named<TextBlock>("GameRootPreview").Text = $"游戏目录：{InstanceLayout.GameRoot(item.RootDirectory, item.Id, isolated, preview)}";
        Named<TextBlock>("GameDirectoryHint").Text = string.IsNullOrWhiteSpace(custom)
            ? "留空则按上面的隔离模式使用默认目录。"
            : "自定义目录已启用：内容、存档、投影与启动都以该目录为根；相对路径基于 .minecraft。";
    }
    private void UpdateAvailability()
    {
        if (!_ready) return;
        var available = _loadedSuccessfully && _item is not null && !_loading && !_saving && !_working;
        Named<StackPanel>("Editor").IsEnabled = available;
        Named<Button>("ChangeIconButton").IsEnabled = available;
        Named<Button>("VerifyButton").IsEnabled = available;
        Named<Button>("LaunchButton").IsEnabled = available && LauncherUi.State.CanEdit && LauncherUi.State.SelectedAccount is not null && _item?.MetadataError is null;
        Named<Button>("DeleteButton").IsEnabled = available && !Named<Border>("RunningBadge").IsVisible;
        Named<Button>("RenameButton").IsEnabled = available && LauncherUi.State.CanEdit && !Named<Border>("RunningBadge").IsVisible;
        Named<Button>("CopyButton").IsEnabled = available && LauncherUi.State.CanEdit && !Named<Border>("RunningBadge").IsVisible;
        Named<Button>("ExportPackButton").IsEnabled = available && !Named<Border>("RunningBadge").IsVisible;
    }
    private async Task RefreshRunningAsync()
    {
        if (_polling || _item is not { } item) return;
        _polling = true; var generation = _generation;
        try
        {
            var running = await Task.Run(() => GameSessionGuard.IsVersionAlive(item.RootDirectory, item.Id));
            if (generation != _generation) return;
            if (running && _profile is not null && Named<RadioButtons>("IsolationInput").SelectedIndex != IsolationIndex(_profile.Isolation))
            {
                var persisted = await _services.VersionManagement.ReadProfileAsync(item);
                if (generation != _generation) return;
                _profile.Isolation = persisted.Isolation;
                var wasLoading = _loading;
                _loading = true;
                try { Named<RadioButtons>("IsolationInput").SelectedIndex = IsolationIndex(persisted.Isolation); }
                finally { _loading = wasLoading; }
                UpdateModes();
                Named<TextBlock>("StatusText").Text = "游戏已开始运行，隔离选项已恢复为保存值；其他修改将保留。";
                QueueAutoSave();
            }
            Named<Border>("RunningBadge").IsVisible = running; Named<Border>("RunningBanner").IsVisible = running;
            Named<RadioButtons>("IsolationInput").IsEnabled = !running;
            Named<Button>("IsolationReset").IsEnabled = !running;
            UpdateAvailability();
        }
        finally { _polling = false; }
    }

    private void CancelContent()
    {
        ++_contentGeneration;
        _contentCancellation?.Cancel(); _contentCancellation?.Dispose(); _contentCancellation = null;
    }
    private async Task RefreshContentAsync()
    {
        if (_item is null || _loading || _saving || _working) return;
        CancelContent();
        var cancellation = _contentCancellation = new CancellationTokenSource();
        var ct = cancellation.Token; var generation = _generation; var contentGeneration = _contentGeneration;
        var root = _gameRoot; var category = Named<ListBox>("ContentCategories").SelectedIndex;
        Named<StackPanel>("ContentRows").Children.Clear();
        Named<TextBlock>("ConflictText").Text = "";
        Named<TextBlock>("ContentHint").Text = "正在读取本地内容…";
        Named<TextBlock>("ContentPath").Text = category == VersionDetailContent.Datapacks
            ? Path.Combine(root, "saves", "*", "datapacks")
            : VersionDetailContent.DirectoryFor(root, category);
        try
        {
            var entries = await Task.Run(() => VersionDetailContent.Read(root, category, ct), ct);
            if (generation != _generation || contentGeneration != _contentGeneration) return;
            _contentEntries = entries;
            Named<TextBlock>("ContentHint").Text = entries.Count == 0
                ? category == VersionDetailContent.Datapacks
                    ? "此版本还没有世界数据包；进入一次世界后会在 saves/<世界>/datapacks 下生成目录。"
                    : "此分类暂无内容。"
                : $"共 {entries.Count} 项" + (entries.Count > 500 ? "，显示前 500 项；其余请打开目录查看。" : "");
            var running = Named<Border>("RunningBadge").IsVisible;
            foreach (var entry in entries.Take(500))
            {
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 12, Margin = new Thickness(0, 4) };
                var text = new StackPanel { Spacing = 4 };
                text.Children.Add(new TextBlock { Text = entry.Name, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis });
                var detail = new TextBlock { Text = entry.Detail, TextWrapping = TextWrapping.Wrap }; detail.Classes.Add("hint"); text.Children.Add(detail);
                _contentUpdates.TryGetValue(entry.Path, out var update);
                if (update is not null)
                    text.Children.Add(new TextBlock { Text = $"可更新：{update.CurrentVersion} → {update.LatestVersion}", FontSize = 12, TextWrapping = TextWrapping.Wrap });
                row.Children.Add(text);
                if (entry.CanToggle || update is not null)
                {
                    var actions = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 6 };
                    if (update is not null)
                    {
                        var apply = new Button { Content = "更新", VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, IsEnabled = !running };
                        Avalonia.Automation.AutomationProperties.SetName(apply, $"更新 {entry.Name} 到 {update.LatestVersion}");
                        apply.Click += async (_, _) => await ApplyUpdateAsync(entry);
                        actions.Children.Add(apply);
                    }
                    if (entry.CanToggle)
                    {
                        var toggle = new Button { Content = entry.Disabled ? "启用" : "停用", VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
                        toggle.IsEnabled = !running;
                        Avalonia.Automation.AutomationProperties.SetName(toggle, $"{toggle.Content} {entry.Name}");
                        toggle.Click += async (_, _) => await ToggleAsync(entry, root, category);
                        var delete = new Button { Content = "删除", VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, IsEnabled = toggle.IsEnabled };
                        Avalonia.Automation.AutomationProperties.SetName(delete, $"删除 {Path.GetFileName(entry.Path)}");
                        delete.Click += async (_, _) => await DeleteContentAsync(entry, root, category, generation, contentGeneration);
                        actions.Children.Add(toggle);
                        actions.Children.Add(delete);
                    }
                    Grid.SetColumn(actions, 1); row.Children.Add(actions);
                }
                Named<StackPanel>("ContentRows").Children.Add(row);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        { if (generation == _generation && contentGeneration == _contentGeneration) Named<TextBlock>("ContentHint").Text = $"内容读取失败：{error.Message}"; }
    }
    private async Task ToggleAsync(VersionDetailContentEntry entry, string root, int category)
    {
        if (_working || _saving || _item is not { } item || _settings is null) return;
        var settings = _settings; var generation = _generation; _working = true; UpdateAvailability();
        try
        {
            await Task.Run(() => VersionDetailContent.Toggle(item, settings, root, category, entry));
            if (generation == _generation) Named<TextBlock>("StatusText").Text = $"{entry.Name} 已{(entry.Disabled ? "启用" : "停用")}。";
        }
        catch (Exception error) { if (generation == _generation) Named<TextBlock>("StatusText").Text = $"内容修改失败：{error.Message}"; }
        finally { _working = false; UpdateAvailability(); }
        if (generation == _generation) await RefreshContentAsync();
    }
    private async void Conflict_Click(object? sender, RoutedEventArgs e)
    {
        if (_working || _saving || _item is null) return;
        var generation = _generation; var root = _gameRoot; _working = true; UpdateAvailability();
        try
        {
            var report = await new ModConflictService().ScanAsync(root);
            if (generation == _generation) Named<TextBlock>("ConflictText").Text = $"已扫描 {report.ScannedCount} 个启用的模组。" + (report.Conflicts.Count == 0 ? "未发现冲突。" : Environment.NewLine + string.Join(Environment.NewLine, report.Conflicts.Select(c => $"{c.Kind}：{c.Detail}\n{c.Suggestion}")));
        }
        catch (Exception error) { if (generation == _generation) Named<TextBlock>("ConflictText").Text = $"冲突扫描失败：{error.Message}"; }
        finally { _working = false; UpdateAvailability(); }
    }
    private async void RefreshContent_Click(object? sender, RoutedEventArgs e) => await RefreshContentAsync();
    private async void CheckUpdates_Click(object? sender, RoutedEventArgs e)
    {
        if (!_ready || _working || _saving || _loading || _item is not { } item) return;
        if (Named<ListBox>("ContentCategories").SelectedIndex != 0)
        {
            Named<TextBlock>("ContentHint").Text = "更新检查仅支持模组分类。";
            return;
        }
        if (_contentEntries.Count == 0)
        {
            Named<TextBlock>("ContentHint").Text = "此分类暂无模组。";
            return;
        }
        CancelContent();
        var cancellation = _contentCancellation = new CancellationTokenSource();
        var ct = cancellation.Token;
        var generation = _generation; var contentGeneration = _contentGeneration;
        var entries = _contentEntries.ToArray();
        _working = true; UpdateAvailability();
        _contentUpdates.Clear();
        var done = 0;
        Named<TextBlock>("ContentHint").Text = $"正在检查 {entries.Length} 个模组的更新…";
        try
        {
            using var gate = new SemaphoreSlim(4);
            var results = new System.Collections.Concurrent.ConcurrentDictionary<string, UpdateCheckResult>(PlatformInfo.PathComparer);
            await Task.WhenAll(entries.Select(async entry =>
            {
                await gate.WaitAsync(ct);
                try
                {
                    var result = await _services.CheckContentUpdateAsync(entry.Path, item.BaseVersion, item.Loader, ct);
                    if (result is not null) results[entry.Path] = result;
                }
                catch (OperationCanceledException) { throw; }
                catch { /* 单个文件检查失败不阻塞其它文件 */ }
                finally
                {
                    gate.Release();
                    var count = Interlocked.Increment(ref done);
                    if (generation == _generation && contentGeneration == _contentGeneration)
                        Named<TextBlock>("ContentHint").Text = $"正在检查更新… {count}/{entries.Length}";
                }
            }));
            if (generation != _generation || contentGeneration != _contentGeneration) return;
            foreach (var pair in results) _contentUpdates[pair.Key] = pair.Value;
            Named<TextBlock>("ContentHint").Text = _contentUpdates.Count == 0
                ? $"已检查 {entries.Length} 个模组，均为最新或无法识别来源。"
                : $"发现 {_contentUpdates.Count} 个可更新模组。";
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (generation == _generation && contentGeneration == _contentGeneration)
                Named<TextBlock>("ContentHint").Text = $"检查更新失败：{error.Message}";
        }
        finally { _working = false; UpdateAvailability(); }
        if (generation == _generation && contentGeneration == _contentGeneration) await RefreshContentAsync();
    }
    private async void ExportPack_Click(object? sender, RoutedEventArgs e)
    {
        if (_item is not { } item || _settings is null || _working || _saving || _loading) return;
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        var loader = _services.DetectLoader(item.Id);
        var dialog = new ModPackExportDialog(
            _services.Exports, _gameRoot, item.Id,
            GameVersionFilter.OrNull(item.BaseVersion) ?? loader.McVersion ?? "",
            ExportDependencies(loader.Kind, loader.LoaderVersion));
        var result = await dialog.ShowAsync(owner);
        if (result == DialogResult.Primary && dialog.OutputPath is { } path)
            Named<TextBlock>("StatusText").Text = $"已导出整合包：{path}"
                + (dialog.Result is { } export ? $"（{export.DownloadableFiles} 个下载项，{export.OverriddenFiles} 个内置文件）" : "");
    }
    private static IReadOnlyDictionary<string, string> ExportDependencies(string? kind, string? loaderVersion)
    {
        if (string.IsNullOrWhiteSpace(kind) || string.IsNullOrWhiteSpace(loaderVersion)) return new Dictionary<string, string>();
        var key = kind.ToLowerInvariant() switch
        {
            "fabric" or "legacyfabric" or "ornithe" or "babric" => "fabric-loader",
            "quilt" => "quilt-loader",
            "forge" or "cleanroom" => "forge",
            "neoforge" => "neoforge",
            _ => null,
        };
        return key is null ? new Dictionary<string, string>() : new Dictionary<string, string> { [key] = loaderVersion };
    }
    private async void CreateBackup_Click(object? sender, RoutedEventArgs e)
    {
        if (_item is not { } item || _settings is null || _working || _saving || _loading) return;
        var dirs = new List<string>();
        if (Named<CheckBox>("BackupVersionCheck").IsChecked == true) dirs.Add("version");
        if (Named<CheckBox>("BackupModsCheck").IsChecked == true) dirs.Add("mods");
        if (Named<CheckBox>("BackupConfigCheck").IsChecked == true) dirs.Add("config");
        if (Named<CheckBox>("BackupResourcePacksCheck").IsChecked == true) dirs.Add("resourcepacks");
        if (Named<CheckBox>("BackupShaderPacksCheck").IsChecked == true) dirs.Add("shaderpacks");
        var includeSaves = Named<CheckBox>("BackupSavesCheck").IsChecked == true;
        if (dirs.Count == 0 && !includeSaves)
        {
            Named<TextBlock>("BackupStatus").Text = "至少选择一项备份内容。";
            return;
        }
        var isolated = InstanceLayout.IsIsolated(new InstanceSettingsStore(item.RootDirectory).Get(item.Id), _settings);
        var name = Named<TextBox>("BackupNameInput").Text?.Trim();
        if (string.IsNullOrWhiteSpace(name)) name = "手动备份";
        var generation = _generation;
        _working = true; UpdateAvailability();
        try
        {
            Named<TextBlock>("BackupStatus").Text = "正在备份…";
            var progress = new Progress<string>(text => { if (generation == _generation) Named<TextBlock>("BackupStatus").Text = text; });
            var entry = await _services.Backups.BackupAsync(
                item.RootDirectory, new VersionBackupRequest(item.Id, isolated, name, dirs, includeSaves), progress);
            if (generation != _generation) return;
            Named<TextBlock>("BackupStatus").Text = $"已创建备份「{entry.Name}」（{FormatSize(entry.SizeBytes)}，{entry.FileCount} 个文件）。";
            Named<TextBox>("BackupNameInput").Text = "";
            RefreshBackups();
        }
        catch (Exception error) { if (generation == _generation) Named<TextBlock>("BackupStatus").Text = $"备份失败：{error.Message}"; }
        finally { _working = false; UpdateAvailability(); }
    }
    private void RefreshBackups_Click(object? sender, RoutedEventArgs e) => RefreshBackups();
    private void RefreshBackups()
    {
        if (!_ready || _item is not { } item) return;
        Named<StackPanel>("BackupRows").Children.Clear();
        IReadOnlyList<BackupEntry> entries;
        try { entries = _services.Backups.List(item.RootDirectory, item.Id); }
        catch (Exception error) { Named<TextBlock>("BackupHint").Text = $"读取备份失败：{error.Message}"; return; }
        Named<TextBlock>("BackupHint").Text = entries.Count == 0 ? "此版本暂无备份。" : $"共 {entries.Count} 个备份，按时间倒序。";
        var running = Named<Border>("RunningBadge").IsVisible;
        foreach (var entry in entries)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 12, Margin = new Thickness(0, 4) };
            var text = new StackPanel { Spacing = 4 };
            text.Children.Add(new TextBlock { Text = entry.Name, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis });
            var detail = new TextBlock
            {
                Text = $"{entry.CreatedAt:yyyy-MM-dd HH:mm} · {FormatSize(entry.SizeBytes)} · {entry.FileCount} 个文件 · {string.Join("、", entry.Includes)}",
                TextWrapping = TextWrapping.Wrap,
            };
            detail.Classes.Add("hint");
            text.Children.Add(detail);
            row.Children.Add(text);
            var actions = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 6 };
            var restore = new Button { Content = "回档", VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, IsEnabled = !running };
            Avalonia.Automation.AutomationProperties.SetName(restore, $"回档到 {entry.Name}");
            restore.Click += async (_, _) => await RestoreBackupAsync(entry);
            var delete = new Button { Content = "删除", VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, IsEnabled = !running };
            Avalonia.Automation.AutomationProperties.SetName(delete, $"删除备份 {entry.Name}");
            delete.Click += async (_, _) => await DeleteBackupAsync(entry);
            actions.Children.Add(restore);
            actions.Children.Add(delete);
            Grid.SetColumn(actions, 1); row.Children.Add(actions);
            Named<StackPanel>("BackupRows").Children.Add(row);
        }
    }
    private async Task RestoreBackupAsync(BackupEntry entry)
    {
        if (_item is not { } item || _settings is null || _working || _saving || _loading) return;
        if (Named<Border>("RunningBadge").IsVisible)
        {
            Named<TextBlock>("BackupStatus").Text = "游戏正在运行，请关闭后再回档。";
            return;
        }
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        var confirm = new ThemedDialog
        {
            Title = "回档",
            Content = $"将把「{entry.Name}」的内容覆盖回当前版本，覆盖前会自动备份当前状态。确定继续吗？",
            PrimaryButtonText = "回档", CloseButtonText = "取消", DefaultButton = DialogButton.Primary,
        };
        if (await confirm.ShowAsync(owner) != DialogResult.Primary) return;
        var generation = _generation;
        _working = true; UpdateAvailability();
        try
        {
            Named<TextBlock>("BackupStatus").Text = "正在回档…";
            var isolated = InstanceLayout.IsIsolated(new InstanceSettingsStore(item.RootDirectory).Get(item.Id), _settings);
            var progress = new Progress<string>(text => { if (generation == _generation) Named<TextBlock>("BackupStatus").Text = text; });
            await _services.Backups.RestoreAsync(item.RootDirectory, entry, isolated, progress);
            if (generation != _generation) return;
            Named<TextBlock>("BackupStatus").Text = $"已回档到「{entry.Name}」。";
            RefreshBackups();
        }
        catch (Exception error) { if (generation == _generation) Named<TextBlock>("BackupStatus").Text = $"回档失败：{error.Message}"; }
        finally { _working = false; UpdateAvailability(); }
    }
    private async Task DeleteBackupAsync(BackupEntry entry)
    {
        if (_item is not { } item || _working || _saving || _loading) return;
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        var confirm = new ThemedDialog
        {
            Title = "删除备份",
            Content = $"删除备份「{entry.Name}」？备份文件与索引条目都会移除，此操作不可撤销。",
            PrimaryButtonText = "删除", CloseButtonText = "取消", DefaultButton = DialogButton.Close,
        };
        if (await confirm.ShowAsync(owner) != DialogResult.Primary) return;
        try
        {
            _services.Backups.Delete(item.RootDirectory, entry.Id);
            Named<TextBlock>("BackupStatus").Text = $"已删除备份「{entry.Name}」。";
            RefreshBackups();
        }
        catch (Exception error) { Named<TextBlock>("BackupStatus").Text = $"删除备份失败：{error.Message}"; }
    }
    private static string FormatSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
        return unit == 0 ? $"{bytes} B" : $"{value:0.#} {units[unit]}";
    }
    private async Task ApplyUpdateAsync(VersionDetailContentEntry entry)
    {
        if (_working || _saving || _item is not { } item || _settings is null) return;
        if (!_contentUpdates.TryGetValue(entry.Path, out var update)) return;
        if (Named<Border>("RunningBadge").IsVisible)
        {
            Named<TextBlock>("StatusText").Text = "游戏正在运行，请关闭后再更新模组。";
            return;
        }
        var generation = _generation;
        _working = true; UpdateAvailability();
        try
        {
            Named<TextBlock>("StatusText").Text = $"正在更新 {entry.Name}…";
            VersionDetailContent.EnsureRootUnchanged(item, _settings, _gameRoot);
            var result = await _services.ApplyContentUpdateAsync(item.Id, entry.Path, update, CancellationToken.None);
            if (generation != _generation) return;
            _contentUpdates.Remove(entry.Path);
            Named<TextBlock>("StatusText").Text = $"{entry.Name} 已更新到 {result.LatestVersion}。";
        }
        catch (Exception error) { if (generation == _generation) Named<TextBlock>("StatusText").Text = $"更新失败：{error.Message}"; }
        finally { _working = false; UpdateAvailability(); }
        if (generation == _generation) await RefreshContentAsync();
    }
    private void Back_Click(object? sender, RoutedEventArgs e) => LauncherUi.State.RequestNavigation("versions");
    private void Download_Click(object? sender, RoutedEventArgs e) => LauncherUi.State.RequestNavigation("download");
    private async void Verify_Click(object? sender, RoutedEventArgs e)
    {
        if (_item is not { } item || _working || _saving || _loading || TopLevel.GetTopLevel(this) is not Window owner) return;
        var generation = _generation;
        _working = true; UpdateAvailability();
        try
        {
            Named<TextBlock>("StatusText").Text = "正在验证游戏文件…";
            var report = await _services.VersionManagement.CheckFilesAsync(item);
            if (generation != _generation) return;
            string? message = report.MissingParentVersion is { } parent ? $"缺少继承版本 {parent}，请先在下载页安装该版本。"
                : report.VersionJsonBroken && !report.CanAutoRestoreJson ? "版本 JSON 缺失或损坏且无法自动恢复，请到下载页重新安装。"
                : !report.NeedsRepair ? "一切正常，未发现缺失或损坏的文件。" : null;
            Named<TextBlock>("StatusText").Text = "";
            if (message is not null)
            {
                await new ThemedDialog { Title = "验证文件", Content = message, CloseButtonText = "确定" }.ShowAsync(owner);
                return;
            }
            var count = report.Issues.Count + (report.VersionJsonBroken ? 1 : 0);
            var confirm = new ThemedDialog { Title = "验证文件", Content = $"发现 {count} 个缺失或损坏的文件，立即补全吗？", PrimaryButtonText = "立即补全", CloseButtonText = "取消", DefaultButton = DialogButton.Primary };
            if (await confirm.ShowAsync(owner) != DialogResult.Primary || generation != _generation) return;
            using var cancellation = new CancellationTokenSource();
            var bar = new ProgressBar { Minimum = 0, Maximum = 100, IsIndeterminate = true };
            var step = new TextBlock { Text = "正在准备…" };
            var panel = new StackPanel { Spacing = 8, Children = { bar, step } };
            var dialog = new ThemedDialog { Title = "正在补全缺失文件", Content = panel, CloseButtonText = "取消" };
            var busy = true;
            dialog.Closing += (_, args) => { if (busy) { args.Cancel = true; cancellation.Cancel(); step.Text = "正在取消…"; } };
            var shown = dialog.ShowAsync(owner);
            var progress = new Progress<BatchProgress>(p => { bar.IsIndeterminate = false; bar.Value = p.Percentage; step.Text = $"{p.DoneFiles}/{p.TotalFiles}（{p.Percentage}%）"; });
            try { await _services.VersionManagement.RepairFilesAsync(item, progress, cancellation.Token); }
            finally { busy = false; dialog.Close(); await shown; }
            if (generation == _generation)
                await new ThemedDialog { Title = "验证文件", Content = "补全完成，文件已恢复完整。", CloseButtonText = "确定" }.ShowAsync(owner);
        }
        catch (OperationCanceledException) { if (generation == _generation) Named<TextBlock>("StatusText").Text = "已取消补全。"; }
        catch (Exception error)
        {
            if (generation == _generation)
            {
                var message = error is PreflightException failure ? string.Join("\n", failure.FailedFiles.Take(5).Select(f => $"• {f.Path}：{f.Reason}")) : error.Message;
                Named<TextBlock>("StatusText").Text = "";
                await new ThemedDialog { Title = "验证或补全失败", Content = message, CloseButtonText = "确定" }.ShowAsync(owner);
            }
        }
        finally { _working = false; UpdateAvailability(); }
    }
    private async void ChangeIcon_Click(object? sender, RoutedEventArgs e)
    {
        if (_item is not { } item || _loading || _saving || _working || TopLevel.GetTopLevel(this) is not { } top) return;
        var generation = _generation;
        _working = true; UpdateAvailability();
        string? createdPath = null;
        var created = false;
        var saved = false;
        try
        {
            var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "选择版本图标", AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("图片") { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.bmp", "*.ico"] }]
            });
            if (files.Count == 0 || generation != _generation) return;
            await using var input = await files[0].OpenReadAsync();
            using var data = new MemoryStream();
            var buffer = new byte[81920];
            int count;
            while ((count = await input.ReadAsync(buffer)) != 0)
            {
                if (data.Length + count > 10 * 1024 * 1024) throw new InvalidOperationException("图片不能超过 10 MB。");
                await data.WriteAsync(buffer.AsMemory(0, count));
            }
            data.Position = 0;
            using (var image = Bitmap.DecodeToWidth(data, 96)) { }
            if (generation != _generation) return;
            var directory = Path.Combine(item.RootDirectory, "starcloud", "icons");
            Directory.CreateDirectory(directory);
            var extension = Path.GetExtension(files[0].Name).ToLowerInvariant();
            if (extension is not (".png" or ".jpg" or ".jpeg" or ".bmp" or ".ico")) throw new InvalidOperationException("不支持此图片格式。");
            var name = $"{Guid.NewGuid():N}{extension}";
            createdPath = Path.Combine(directory, name);
            data.Position = 0;
            await using (var output = new FileStream(createdPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                await data.CopyToAsync(output);
            }
            if (generation != _generation) return;
            await _services.VersionManagement.UpdateProfileAsync(item, profile => profile.IconPath = name);
            saved = true;
            if (generation != _generation) return;
            // PCL 互认：同时写一份 <版本目录>/PCL/Logo.png（PCL 检测到该文件即视为自定义图标），
            // 双方任一侧设置图标，另一边都能直接读到。互认副本失败不阻断本次设置。
            string? interopNote = null;
            try
            {
                var pclDirectory = Path.Combine(item.VersionDirectory, "PCL");
                Directory.CreateDirectory(pclDirectory);
                data.Position = 0;
                using var logo = Bitmap.DecodeToWidth(data, 96);
                logo.Save(Path.Combine(pclDirectory, "Logo.png"));
            }
            catch (Exception interopError) { interopNote = $"（PCL 图标副本写入失败：{interopError.Message}）"; }
            if (generation != _generation) return;
            using var iconStream = File.OpenRead(createdPath);
            Named<Image>("IconImage").Source = Bitmap.DecodeToWidth(iconStream, 96);
            Named<Image>("IconImage").IsVisible = true;
            Named<TextBlock>("IconFallback").IsVisible = false;
            Named<TextBlock>("StatusText").Text = "版本图标已更新。" + interopNote;
            try { await LauncherUi.State.RefreshAsync(); }
            catch (Exception error) { if (generation == _generation) Named<TextBlock>("StatusText").Text = $"图标已保存；列表刷新失败：{error.Message}"; }
        }
        catch (Exception error) { if (generation == _generation) Named<TextBlock>("StatusText").Text = $"更换图标失败：{error.Message}"; }
        finally
        {
            if (!saved && created && createdPath is not null) { try { File.Delete(createdPath); } catch { } }
            _working = false; UpdateAvailability();
        }
    }
    private void Delete_Click(object? sender, RoutedEventArgs e)
    { if (_item is { } item && !_working && !_saving) LauncherUi.State.RequestDelete(item); }
    private async void Folder_Click(object? sender, RoutedEventArgs e)
    {
        if (_item is not { } item) return;
        var kind = (sender as Button)?.Tag as string;
        var path = kind switch { "saves" or "mods" or "screenshots" => Path.Combine(_gameRoot, kind), "content" => VersionDetailContent.OpenDirectoryFor(_gameRoot, Named<ListBox>("ContentCategories").SelectedIndex), "backups" => InstanceLayout.BackupRoot(item.RootDirectory), _ => item.VersionDirectory };
        await LocalVersionRow.OpenDirectoryAsync(path);
    }
    private async void Launch_Click(object? sender, RoutedEventArgs e)
    {
        if (_item is not { } item || _saving || _working || _loading) return;
        if (!await FlushAutoSaveAsync()) return;
        await LauncherUi.State.LaunchVersionAsync(item);
        await RefreshRunningAsync();
    }

    private VersionDetailProfileEdit ReadEdit() => new()
    {
        Category = Named<TextBox>("CategoryInput").Text, Note = Named<TextBox>("NoteInput").Text,
        Isolation = Named<RadioButtons>("IsolationInput").SelectedIndex switch { 1 => "shared", 2 => "isolated", _ => null },
        GameDirectory = Named<TextBox>("GameDirectoryInput").Text,
        MemoryMode = VersionDetailProfileEdit.Mode(Named<RadioButtons>("MemoryModeInput").SelectedIndex),
        MinimumMemory = _memoryEdited ? 512 : _profile?.MemoryMinMb ?? 512,
        MaximumMemory = _memoryEdited ? Named<Slider>("MaximumMemorySlider").Value * 1024 : _profile?.MemoryMaxMb ?? Named<Slider>("MaximumMemorySlider").Value * 1024,
        JavaMode = VersionDetailProfileEdit.Mode(Named<RadioButtons>("JavaModeInput").SelectedIndex), JavaPath = _javaOverride,
        WindowMode = VersionDetailProfileEdit.Mode(Named<RadioButtons>("WindowModeInput").SelectedIndex), Width = Named<NumberBox>("WidthInput").Value, Height = Named<NumberBox>("HeightInput").Value,
        Fullscreen = Named<RadioButtons>("FullscreenInput").SelectedIndex switch { 1 => true, 2 => false, _ => (bool?)null },
        Language = (Named<ComboBox>("LanguageInput").SelectedItem as LanguageChoice)?.Code, Server = Named<TextBox>("ServerInput").Text, EnvironmentVariables = SerializeEnv(),
        PreCommand = Named<TextBox>("PreCommandInput").Text, PostCommand = Named<TextBox>("PostCommandInput").Text,
        JvmArguments = Named<TextBox>("JvmArgumentsInput").Text, GameArguments = Named<TextBox>("GameArgumentsInput").Text,
    };
        // ── Environment Variables Dynamic Panel ──
    
    private void InitializeEnvironmentPanel(Dictionary<string, string> envVars)
    {
        var panel = Named<StackPanel>("EnvironmentPanel");
        panel.Children.Clear();
        _envRows.Clear();
        
        foreach (var pair in envVars)
        {
            AddEnvRow(pair.Key, pair.Value, focus: false);
        }
    }
    
    private void AddEnvRow(string name, string value, bool focus)
    {
        var nameBox = new TextBox
        {
            Text = name,
            PlaceholderText = "名称",
            Width = 200,
            FontSize = 13,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
        };
        
        var valueBox = new TextBox
        {
            Text = value,
            PlaceholderText = "值",
            Width = 360,
            FontSize = 13,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
        };
        
        var delButton = new Button
        {
            Classes = { "subtle" },
            Content = new TextBlock { FontFamily = this.FindResource("ScIconFont") as FontFamily, Text = "\uEAA5", FontSize = 12 },
            Padding = new Thickness(8, 4),
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
        };
        
        var container = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            Spacing = 8
        };
        container.Children.Add(nameBox);
        container.Children.Add(valueBox);
        container.Children.Add(delButton);
        
        delButton.Tag = container;
        delButton.Click += RemoveEnvRow_Click;
        nameBox.TextChanged += Env_TextChanged;
        valueBox.TextChanged += Env_TextChanged;
        
        _envRows.Add(new EnvRow(container, nameBox, valueBox));
        Named<StackPanel>("EnvironmentPanel").Children.Add(container);
        
        if (focus)
        {
            Dispatcher.UIThread.Post(() => nameBox.Focus());
        }
    }
    
    private void EnvironmentAdd_Click(object? sender, RoutedEventArgs e)
    {
        AddEnvRow("", "", focus: true);
        QueueAutoSave();
    }
    
    private void RemoveEnvRow_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not Panel container) return;
        var row = _envRows.FirstOrDefault(r => r.Container == container);
        if (row is null) return;
        _envRows.Remove(row);
        Named<StackPanel>("EnvironmentPanel").Children.Remove(container);
        if (!_loading) QueueAutoSave();
        ReadEnv();
    }
    
    private void Env_TextChanged(object? sender, TextChangedEventArgs e)
    {
        if (_loading) return;
        ReadEnv();
        QueueAutoSave();
    }
    
    private Dictionary<string, string> ReadEnv()
    {
        var dict = new Dictionary<string, string>(StringComparer.Ordinal);
        var invalid = new List<string>();
        var dupes = new List<string>();
        
        foreach (var row in _envRows)
        {
            var name = row.Name.Text?.Trim() ?? "";
            var val = row.Value.Text ?? "";
            
            if (string.IsNullOrWhiteSpace(name))
            {
                if (!string.IsNullOrWhiteSpace(val)) invalid.Add("空名称");
                continue;
            }
            
            if (name.Contains('=')) { invalid.Add($"{name}（名称不能含等号）"); continue; }
            if (dict.ContainsKey(name)) { dupes.Add(name); continue; }
            dict[name] = val;
        }
        
        var warning = Named<TextBlock>("EnvironmentWarning");
        if (invalid.Count > 0 || dupes.Count > 0)
        {
            var msg = "";
            if (invalid.Count > 0) msg += "无效变量：" + string.Join(", ", invalid) + "。";
            if (dupes.Count > 0) msg += "重复名称：" + string.Join(", ", dupes) + "。";
            warning.Text = msg;
            warning.IsVisible = true;
        }
        else
        {
            warning.IsVisible = false;
        }
        
        return dict;
    }
    
    private string SerializeEnv()
    {
        var dict = ReadEnv();
        return string.Join(Environment.NewLine, dict.Select(pair => $"{pair.Key}={pair.Value}"));
    }

        public Task<bool> SaveAsync() => FlushAutoSaveAsync();
}
    
