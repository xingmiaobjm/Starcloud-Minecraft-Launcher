using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Starcloud.App.Services.Contracts;
using Starcloud.App.Views.Controls;
using Starcloud.Core.Services;
using global::Stellaria.Controls.Controls;

namespace Starcloud.App.Views;

public partial class VersionDetailPage
{
    private bool _memoryEdited, _updatingJava, _browsingJava;
    private CancellationTokenSource? _javaCancellation;
    private string? _javaOverride;
    private (long TotalMb, long UsedMb) _memorySnapshot;
    private int _javaScanGeneration = -1;
    private sealed record JavaChoice(string Path, string Label)
    { public override string ToString() => Label; }
    private sealed record LanguageChoice(string? Code, string Label)
    { public override string ToString() => Label; }

    private void InitializeLanguage(string? code)
    {
        var choices = new List<LanguageChoice>
        {
            new(null, "跟随全局"), new("zh_CN", "简体中文（zh_CN）"), new("zh_TW", "繁體中文（zh_TW）"),
            new("en_US", "English（en_US）"), new("ja_JP", "日本語（ja_JP）"),
        };
        if (code is not null && !choices.Any(choice => choice.Code == code)) choices.Add(new(code, code));
        Named<ComboBox>("LanguageInput").ItemsSource = choices;
        Named<ComboBox>("LanguageInput").SelectedItem = choices.First(choice => choice.Code == code);
    }

    private void Language_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_ready || _loading) return;
        UpdateSettingHints();
        QueueAutoSave();
    }

    private void InitializeSettingsInteractions()
    {
        Named<Slider>("MaximumMemorySlider").PropertyChanged += (_, args) =>
        {
            if (args.Property != Slider.ValueProperty || _loading || !_ready) return;
            _memoryEdited = true;
            UpdateSettingHints();
        };
        Named<TextBox>("GameDirectoryInput").PropertyChanged += (_, args) =>
        {
            if (args.Property == TextBox.TextProperty) UpdateGameRootPreview();
        };
    }

    private bool _browsingGameDirectory;

    private async void GameDirectoryBrowse_Click(object? sender, RoutedEventArgs e)
    {
        if (_browsingGameDirectory || _working || _saving || _loading || _item is null || TopLevel.GetTopLevel(this) is not { } top) return;
        var generation = _generation;
        _browsingGameDirectory = true;
        try
        {
            var folders = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "选择实例游戏目录",
                AllowMultiple = false,
            });
            if (generation != _generation || folders.Count == 0) return;
            var path = folders[0].TryGetLocalPath();
            if (string.IsNullOrWhiteSpace(path)) throw new InvalidOperationException("请选择本机文件夹。");
            Named<TextBox>("GameDirectoryInput").Text = path;
            UpdateGameRootPreview();
        }
        catch (Exception error)
        {
            if (generation == _generation) Named<TextBlock>("StatusText").Text = $"选择游戏目录失败：{error.Message}";
        }
        finally { _browsingGameDirectory = false; }
    }

    private void GameDirectoryClear_Click(object? sender, RoutedEventArgs e)
    {
        if (_loading || _saving || _working) return;
        Named<TextBox>("GameDirectoryInput").Text = "";
        UpdateGameRootPreview();
    }

    private void InitializeMemory(VersionProfile profile, LauncherSettings settings)
    {
        _memorySnapshot = SystemMemory.Snapshot(); // One snapshot per open, never a polling timer.
        var slider = Named<Slider>("MaximumMemorySlider");
        slider.Maximum = Math.Max(1, Math.Ceiling(_memorySnapshot.TotalMb / 1024d));
        slider.Value = Math.Clamp((profile.MemoryMaxMb ?? settings.DefaultMaxMemoryMb) / 1024d, 1, slider.Maximum);
        _memoryEdited = false; // Preserve older non-GB overrides until the user moves the slider.
    }

    private void InitializeJava(VersionProfile profile)
    {
        _javaOverride = profile.JavaPath;
        _javaScanGeneration = -1;
        _updatingJava = true;
        try
        {
            var combo = Named<ComboBox>("JavaCandidates");
            var choices = _javaOverride is null ? Array.Empty<JavaChoice>() : new[] { new JavaChoice(_javaOverride, _javaOverride) };
            combo.ItemsSource = choices;
            combo.SelectedItem = choices.FirstOrDefault();
        }
        finally { _updatingJava = false; }
    }

    private void UpdateSettingHints()
    {
        foreach (var (input, reset) in new[] { ("IsolationInput", "IsolationReset"), ("MemoryModeInput", "MemoryReset"), ("JavaModeInput", "JavaReset"), ("WindowModeInput", "WindowReset") })
            Named<Button>(reset).IsVisible = Named<RadioButtons>(input).SelectedIndex > 0;
        var memoryMode = Named<RadioButtons>("MemoryModeInput").SelectedIndex;
        var automatic = MemoryAdvisor.SuggestMaxMb(_memorySnapshot.TotalMb, 0, false);
        var allocated = memoryMode switch
        {
            1 => automatic,
            2 => _memoryEdited ? (long)(Named<Slider>("MaximumMemorySlider").Value * 1024) : _profile?.MemoryMaxMb ?? (long)(Named<Slider>("MaximumMemorySlider").Value * 1024),
            _ => _settings?.DefaultMaxMemoryMb ?? 4096,
        };
        Named<TextBlock>("MaximumMemoryText").Text = Gb(allocated);
        Named<TextBlock>("MemoryAutoHint").Text = $"物理内存 {Gb(_memorySnapshot.TotalMb)}，建议分配 {Gb(automatic)}。";
        Named<TextBlock>("AutoMemoryText").IsVisible = memoryMode == 1;
        Named<TextBlock>("AutoMemoryText").Text = $"自动：按物理内存分配约 {Gb(automatic)}。";
        var scale = _memorySnapshot.TotalMb > 0 ? 260d / _memorySnapshot.TotalMb : 0;
        Named<Border>("MemoryAllocationBar").Width = Math.Clamp(allocated * scale, 0, 260);
        Named<Border>("MemoryUsedBar").Width = Math.Clamp(_memorySnapshot.UsedMb * scale, 0, 260);
        Named<TextBlock>("MemoryUsageText").Text = $"已使用 {Gb(_memorySnapshot.UsedMb)} / 总 {Gb(_memorySnapshot.TotalMb)}　·　本版本分配 {Gb(allocated)}";
        Named<TextBlock>("JavaHintText").Text = Named<RadioButtons>("JavaModeInput").SelectedIndex switch
        {
            1 => "自动：按该版本 JSON 推荐的主版本匹配本机 Java。",
            2 => _javaOverride is null ? "自定义：未选择，将自动匹配可用 Java。" : $"已为这个版本指定 Java：{_javaOverride}",
            _ => $"当前跟随全局：{_settings?.JavaExecutable ?? "自动匹配可用 Java"}",
        };
        Named<TextBlock>("WindowHintText").Text = Named<RadioButtons>("WindowModeInput").SelectedIndex switch
        {
            1 => "自动：854 × 480 窗口化。",
            2 => "自定义窗口尺寸；下次启动生效。",
            _ => $"当前跟随全局：{_settings?.DefaultWindowWidth ?? 854} × {_settings?.DefaultWindowHeight ?? 480}",
        };
        var language = (Named<ComboBox>("LanguageInput").SelectedItem as LanguageChoice)?.Code;
        Named<Button>("LanguageReset").IsVisible = language is not null;
        Named<TextBlock>("LanguageHintText").Text = language is null ? $"当前跟随全局：{_settings?.Language ?? "zh_CN"}"
            : "已覆盖全局语言；启动前会写入该版本的 options.txt。";
    }

    private static string Gb(long megabytes) => $"{megabytes / 1024d:0.#} GB";
    private static int IsolationIndex(string? isolation) => isolation switch { "shared" => 1, "isolated" => 2, _ => 0 };

    private void ResetMode_Click(object? sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag as string == "language")
        {
            Named<ComboBox>("LanguageInput").SetCurrentValue(ComboBox.SelectedIndexProperty, 0);
            return;
        }
        var input = ((sender as Button)?.Tag as string) switch
        { "isolation" => "IsolationInput", "memory" => "MemoryModeInput", "java" => "JavaModeInput", _ => "WindowModeInput" };
        Named<RadioButtons>(input).SetCurrentValue(RadioButtons.SelectedIndexProperty, 0);
    }

    private void CancelJavaScan()
    {
        _javaCancellation?.Cancel();
        _javaCancellation?.Dispose();
        _javaCancellation = null;
        _javaScanGeneration = -1;
    }

    private async Task EnsureJavaCandidatesAsync()
    {
        if (_loading || Named<RadioButtons>("JavaModeInput").SelectedIndex != 2 || _javaScanGeneration == _generation || TopLevel.GetTopLevel(this) is null) return;
        var generation = _generation;
        _javaScanGeneration = generation;
        var cancellation = new CancellationTokenSource();
        _javaCancellation = cancellation;
        try
        {
            var runtimes = await _services.Java.ListRuntimesAsync(cancellation.Token, officialRuntimeDir: _item?.RootDirectory);
            if (generation != _generation || TopLevel.GetTopLevel(this) is null) return;
            var choices = runtimes.Select(runtime => new JavaChoice(runtime.Executable, $"Java {runtime.MajorVersion} · {runtime.Executable}")).ToList();
            if (_javaOverride is not null && !choices.Any(choice => PlatformInfo.PathComparer.Equals(choice.Path, _javaOverride)))
                choices.Insert(0, new JavaChoice(_javaOverride, _javaOverride));
            _updatingJava = true;
            try
            {
                var combo = Named<ComboBox>("JavaCandidates");
                combo.ItemsSource = choices;
                combo.SelectedItem = choices.FirstOrDefault(choice => PlatformInfo.PathComparer.Equals(choice.Path, _javaOverride));
            }
            finally { _updatingJava = false; }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (generation == _generation) Named<TextBlock>("JavaHintText").Text = $"搜索 Java 失败：{error.Message}，可使用浏览选择。";
        }
        finally
        {
            if (ReferenceEquals(_javaCancellation, cancellation)) _javaCancellation = null;
            cancellation.Dispose();
        }
    }

    private void JavaCandidates_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_ready || _loading || _updatingJava || Named<ComboBox>("JavaCandidates").SelectedItem is not JavaChoice choice) return;
        _javaOverride = choice.Path;
        UpdateSettingHints();
        QueueAutoSave();
    }

    private async void JavaBrowse_Click(object? sender, RoutedEventArgs e)
    {
        if (_browsingJava || _working || _saving || _loading || _item is null || TopLevel.GetTopLevel(this) is not { } top) return;
        var generation = _generation;
        _browsingJava = true;
        try
        {
            var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "选择 Java 可执行文件", AllowMultiple = false });
            if (generation != _generation || files.Count == 0) return;
            var path = files[0].TryGetLocalPath() ?? throw new InvalidOperationException("请选择本机 Java 文件。");
            if (await JavaService.ProbeAsync(path) is not { } runtime) throw new InvalidOperationException("无法识别此 Java 运行时。");
            if (generation != _generation) return;
            _javaOverride = runtime.Executable;
            _updatingJava = true;
            try
            {
                var choice = new JavaChoice(runtime.Executable, $"Java {runtime.MajorVersion} · {runtime.Executable}");
                Named<ComboBox>("JavaCandidates").ItemsSource = new[] { choice };
                Named<ComboBox>("JavaCandidates").SelectedItem = choice;
            }
            finally { _updatingJava = false; }
            UpdateSettingHints();
            QueueAutoSave();
        }
        catch (Exception error) { if (generation == _generation) Named<TextBlock>("JavaHintText").Text = $"选择 Java 失败：{error.Message}"; }
        finally { _browsingJava = false; }
    }

    private async void Rename_Click(object? sender, RoutedEventArgs e) => await OperateVersionAsync(copy: false);
    private async void Copy_Click(object? sender, RoutedEventArgs e) => await OperateVersionAsync(copy: true);

    private async Task OperateVersionAsync(bool copy)
    {
        if (_item is not { } item || _loading || _working || _saving) return;
        if (!await FlushAutoSaveAsync()) return;
        var generation = _generation;
        _working = true; UpdateAvailability();
        try
        {
            bool Current() => generation == _generation && ReferenceEquals(_item, item);
            var id = copy ? await LocalVersionRow.CopyVersionAsync(this, item, Current) : await LocalVersionRow.RenameVersionAsync(this, item, Current);
            if (!copy && id is null && Current() && !Directory.Exists(item.VersionDirectory))
            {
                // A rename can commit on disk before a later settings/list refresh fails.
                // Never retain a writable session targeting the retired profile key.
                BeginAutoSaveLoad();
                _item = null; _profile = null; _loadedSuccessfully = false;
                Named<TextBlock>("StatusText").Text = "版本目录已移动，请返回版本列表刷新后重新打开。";
            }
            if (!copy && id is not null && Current())
            {
                // The old ID has moved. Its edits were flushed before the operation.
                BeginAutoSaveLoad();
                _working = false;
                await OpenAsync(id);
            }
        }
        finally { _working = false; UpdateAvailability(); }
    }
}
