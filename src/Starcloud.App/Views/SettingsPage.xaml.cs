using Starcloud.App.Services;
using Starcloud.App.Services.Contracts;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Starcloud.App.Views;

public partial class SettingsPage : UserControl
{
    private readonly ISettingsStore _settings;
    private readonly IJavaRuntimeService _java;
    private readonly ISettingsEffects _effects;
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private readonly Avalonia.Threading.DispatcherTimer _sliderTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private readonly Dictionary<string, Action<Starcloud.Core.Services.LauncherSettings>> _sliderChanges = [];
    private bool _ready, _hooked, _wallpapersLoaded, _xamlLoaded;
    private int _loadRevision;
    private readonly List<Avalonia.Media.Imaging.Bitmap> _wallpaperImages = [];
    private T Control<T>(string name) where T : Avalonia.Controls.Control => this.FindControl<T>(name)!;

    public SettingsPage() : this(AppServices.Instance.SettingsStore,
        AppServices.Instance.JavaRuntimes, AppServices.Instance.SettingsEffects) { }

    public SettingsPage(ISettingsStore settings, IJavaRuntimeService java, ISettingsEffects effects)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _java = java ?? throw new ArgumentNullException(nameof(java));
        _effects = effects ?? throw new ArgumentNullException(nameof(effects));
        InitializeComponent();
        _xamlLoaded = true;
        Loaded += async (_, _) => await LoadAsync();
        Unloaded += async (_, _) => { _ready = false; _loadRevision++; await FlushSlidersAsync(); };
        _sliderTimer.Tick += async (_, _) => await FlushSlidersAsync();
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }

    private async Task LoadAsync()
    {
        var revision = ++_loadRevision;
        _ready = false;
        try
        {
            var s = await _settings.ReadAsync();
            if (revision != _loadRevision) return;
            BindCombo("LogIntensityBox", s.LogIntensity.ToString(), (x, v) => x.LogIntensity = int.Parse(v));
            BindCombo("ThemeCombo", s.Theme, (x, v) => x.Theme = v);
            BindCombo("MotionCombo", s.UiMotionLevel, (x, v) => { x.UiMotionLevel = v; x.UiAnimations = v == "minimal" ? "off" : "on"; });
            BindCombo("AnimationSpeedCombo", s.UiAnimationSpeed.ToString(), (x, v) => x.UiAnimationSpeed = int.Parse(v));
            BindCombo("LanguageCombo", s.UiLanguage, (x, v) => x.UiLanguage = v);
            BindCombo("HomeModeCombo", s.HomeVersionCardMode, (x, v) => x.HomeVersionCardMode = v, refresh: true);
            BindCombo("BackgroundCombo", s.BackgroundMode, (x, v) => x.BackgroundMode = v);
            BindCombo("DownloadSourceCombo", s.DownloadSource, (x, v) => x.DownloadSource = v);
            BindCombo("ProxyModeCombo", s.DownloadProxyMode, (x, v) => x.DownloadProxyMode = v, proxy: true);
            BindToggle("WalkToggle", s.AccountWalkAnimation, (x, v) => x.AccountWalkAnimation = v);
            BindToggle("EmbeddedLoginToggle", s.MicrosoftLoginEmbedded, (x, v) => x.MicrosoftLoginEmbedded = v);
            BindToggle("AutoUpdateToggle", s.AutoUpdateEnabled, (x, v) => x.AutoUpdateEnabled = v);
            BindToggle("AutoRetryToggle", s.LaunchAutoRetry, (x, v) => x.LaunchAutoRetry = v);
            BindToggle("GameLogToggle", s.ShowGameLogOnLaunch, (x, v) => x.ShowGameLogOnLaunch = v);
            BindToggle("IsolationToggle", s.VersionIsolated, (x, v) => x.VersionIsolated = v);
            BindToggle("TokenPersistToggle", s.MicrosoftTokenPersist, (x, v) => x.MicrosoftTokenPersist = v);
            BindToggle("FullscreenToggle", s.DefaultFullscreen, (x, v) => x.DefaultFullscreen = v);
            BindToggle("BuiltinJvmToggle", s.UseBuiltinJvmArgs, (x, v) => x.UseBuiltinJvmArgs = v);
            BindToggle("ResourceCacheToggle", s.ResourceCacheEnabled, (x, v) => x.ResourceCacheEnabled = v);
            BindToggle("ModDependenciesToggle", s.AutoInstallModDependencies, (x, v) => x.AutoInstallModDependencies = v);
            BindToggle("DeviceLinkToggle", s.DeviceLinkEnabled, (x, v) => x.DeviceLinkEnabled = v);
            BindToggle("P2pToggle", s.P2pDownloadEnabled, (x, v) => x.P2pDownloadEnabled = v);
            BindToggle("P2pCrossToggle", s.DeviceP2PCrossAccount, (x, v) => x.DeviceP2PCrossAccount = v);
            BindNumber("WindowWidthBox", s.DefaultWindowWidth ?? 854, (x, v) => x.DefaultWindowWidth = v);
            BindNumber("WindowHeightBox", s.DefaultWindowHeight ?? 480, (x, v) => x.DefaultWindowHeight = v);
            BindNumber("ConcurrencyBox", s.DownloadConcurrency, (x, v) => x.DownloadConcurrency = v);
            BindNumber("RetriesBox", s.DownloadMaxRetries, (x, v) => x.DownloadMaxRetries = v);
            BindText("JvmArgsBox", string.Join(Environment.NewLine, s.ExtraJvmArgs ?? []), (x, v) => x.ExtraJvmArgs = v.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList());
            BindText("JavaPathBox", s.JavaExecutable ?? "", (x, v) => { if (v.Length > 0 && !File.Exists(v)) throw new ArgumentException("Java 可执行文件不存在。"); x.JavaExecutable = v.Length == 0 ? null : v; });
            BindText("CustomMirrorBox", s.DownloadCustomMirrorUrl ?? "", (x, v) => { ValidateUrl(v, false); x.DownloadCustomMirrorUrl = v; });
            BindText("ProxyUrlBox", s.DownloadProxyUrl ?? "", (x, v) => { ValidateUrl(v, true); x.DownloadProxyUrl = v; }, proxy: true);
            BindText("DeviceNameBox", s.DeviceName, (x, v) => x.DeviceName = v);
            var physicalGb = Math.Max(1, (int)(Starcloud.Core.Services.SystemMemory.Snapshot().TotalMb / 1024));
            Control<Slider>("MemorySlider").Maximum = Math.Max(physicalGb, Math.Ceiling(s.DefaultMaxMemoryMb / 1024d));
            BindSlider("MemorySlider", Math.Max(1, s.DefaultMaxMemoryMb / 1024d), (x, v) => { x.DefaultMaxMemoryMb = (int)Math.Round(v) * 1024; x.DefaultMinMemoryMb = Math.Min(x.DefaultMinMemoryMb, Math.Max(512, x.DefaultMaxMemoryMb / 4)); });
            Control<TextBlock>("MemoryHint").Text = $"本机物理内存 {physicalGb} GB，推荐约 {Math.Max(1, Starcloud.Core.Services.SystemMemory.AutoMaxMb() / 1024)} GB。";
            BindSlider("BlurSlider", s.BackgroundBlurRadius, (x, v) => x.BackgroundBlurRadius = Math.Clamp(v, 0, 64));
            BindSlider("OpacitySlider", s.BackgroundImageOpacity, (x, v) => x.BackgroundImageOpacity = Math.Clamp(v, 0.2, 1));
            // 拖动滑条 = 切换到手动浓度：自动关掉「跟随主题」，否则写进来的值会被主题默认值压住（表现为滑条无效）。
            BindSlider("MaskSlider", s.BackgroundMaskOpacity ?? 0.5, (x, v) =>
            {
                x.BackgroundMaskOpacity = Math.Clamp(v, 0, 1);
                if (x.BackgroundFollowTheme)
                {
                    x.BackgroundFollowTheme = false;
                    Control<CheckBox>("MaskFollowCheck").IsChecked = false;
                }
            }, preview: v => (TopLevel.GetTopLevel(this) as Starcloud.App.MainWindow)?.PreviewAcrylicVeil(v));
            // 卡片不透明度：默认 100%（实心卡片），往下调变毛玻璃卡片；拖动即时预览。
            BindSlider("CardOpacitySlider", s.CardSurfaceOpacity ?? 1.0,
                (x, v) => x.CardSurfaceOpacity = Math.Clamp(v, 0.4, 1),
                preview: v => (TopLevel.GetTopLevel(this) as Starcloud.App.MainWindow)?.PreviewCardSurfaceOpacity(v));
            var follow = Control<CheckBox>("MaskFollowCheck");
            follow.IsChecked = s.BackgroundFollowTheme;
            if (!_hooked) follow.IsCheckedChanged += async (_, _) => { if (_ready) { var value = follow.IsChecked == true; await SaveAsync(x => { x.BackgroundFollowTheme = value; if (value) x.BackgroundMaskOpacity = null; }); } };
            FillWallpapers(s.BackgroundBuiltinId);
            Control<TextBlock>("ImagePathText").Text = s.BackgroundImagePath ?? "";
            _hooked = true;
            _ready = true;
            Control<StackPanel>("SettingsSections").IsEnabled = true;
            UpdateBackgroundVisibility();
            UpdateSliderLabels();
            ShowError(null);
        }
        catch (Exception ex) { if (revision == _loadRevision) ShowError($"设置无法加载，原文件已保留：{ex.Message}"); }
    }

    private void BindCombo(string name, string? value, Action<Starcloud.Core.Services.LauncherSettings, string> update, bool refresh = false, bool proxy = false)
    {
        var box = Control<ComboBox>(name);
        box.SelectedItem = box.Items.OfType<ComboBoxItem>().FirstOrDefault(i => i.Tag?.ToString() == value) ?? box.Items.OfType<ComboBoxItem>().FirstOrDefault();
        if (_hooked) return;
        box.SelectionChanged += async (_, _) =>
        {
            if (!_ready || box.SelectedItem is not ComboBoxItem item) return;
            var chosen = item.Tag?.ToString() ?? "";
            if (name == "BackgroundCombo") UpdateBackgroundVisibility();
            await SaveAsync(s => update(s, chosen), refresh, proxy);
        };
    }
    private void BindToggle(string name, bool value, Action<Starcloud.Core.Services.LauncherSettings, bool> update)
    {
        var toggle = Control<ToggleSwitch>(name);
        toggle.IsChecked = value;
        if (_hooked) return;
        toggle.IsCheckedChanged += async (_, _) => { if (_ready) { var chosen = toggle.IsChecked == true; await SaveAsync(s => update(s, chosen)); } };
    }
    private void BindNumber(string name, int value, Action<Starcloud.Core.Services.LauncherSettings, int> update)
    {
        var box = Control<NumericUpDown>(name);
        box.Value = Math.Clamp(value, (int)box.Minimum, (int)box.Maximum);
        if (_hooked) return;
        box.ValueChanged += async (_, _) => { if (_ready && box.Value is { } number) { var chosen = decimal.ToInt32(number); await SaveAsync(s => update(s, chosen)); } };
    }
    private void BindText(string name, string value, Action<Starcloud.Core.Services.LauncherSettings, string> update, bool proxy = false)
    {
        var box = Control<TextBox>(name);
        box.Text = value;
        if (_hooked) return;
        box.LostFocus += async (_, _) => { if (_ready) { var chosen = box.Text?.Trim() ?? ""; await SaveAsync(s => update(s, chosen), proxy: proxy); } };
    }
    private void BindSlider(string name, double value, Action<Starcloud.Core.Services.LauncherSettings, double> update, Action<double>? preview = null)
    {
        var slider = Control<Slider>(name);
        slider.Value = value;
        if (_hooked) return;
        slider.PropertyChanged += (_, e) =>
        {
            if (!_ready || e.Property != Avalonia.Controls.Primitives.RangeBase.ValueProperty) return;
            var chosen = slider.Value;
            preview?.Invoke(chosen); // 拖动即时预览，不等防抖落盘
            _sliderChanges[name] = s => update(s, chosen);
            UpdateSliderLabels();
            _sliderTimer.Stop();
            _sliderTimer.Start();
        };
    }
    private async Task FlushSlidersAsync()
    {
        _sliderTimer.Stop();
        if (_sliderChanges.Count == 0) return;
        var updates = _sliderChanges.Values.ToArray();
        _sliderChanges.Clear();
        await SaveAsync(s => { foreach (var update in updates) update(s); });
    }
    private async Task SaveAsync(Action<Starcloud.Core.Services.LauncherSettings> update, bool refresh = false, bool proxy = false)
    {
        await _saveGate.WaitAsync();
        try
        {
            await _settings.UpdateAsync(update);
            _effects.Apply(await _settings.ReadAsync(), proxy);
            if (refresh) await LauncherUi.State.RefreshAsync();
            ShowError(null);
        }
        catch (Exception ex) { ShowError($"设置未能应用：{ex.Message}"); }
        finally { _saveGate.Release(); }
    }
    private static void ValidateUrl(string value, bool proxy)
    {
        if (value.Length == 0) return;
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || !(uri.Scheme is "http" or "https" || proxy && uri.Scheme is "socks4" or "socks5"))
            throw new ArgumentException(proxy ? "请输入有效的 HTTP/HTTPS/SOCKS 代理地址。" : "请输入有效的 HTTP/HTTPS 镜像地址。");
    }
    private void ShowError(string? message) { Control<TextBlock>("SettingsError").Text = message; Control<TextBlock>("SettingsError").IsVisible = !string.IsNullOrEmpty(message); }
    private void Category_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_xamlLoaded) return;
        if (sender is not ListBox { SelectedItem: ListBoxItem item }) return;
        foreach (var category in new[] { "General", "Game", "Java", "Download", "Cross" })
            if (this.FindControl<StackPanel>("Section" + category) is { } section) section.IsVisible = item.Tag?.ToString() == category;
        if (this.FindControl<ScrollViewer>("SectionScroll") is { } scroll) scroll.Offset = default;
    }
    private void UpdateBackgroundVisibility()
    {
        var mode = (Control<ComboBox>("BackgroundCombo").SelectedItem as ComboBoxItem)?.Tag?.ToString();
        Control<ListBox>("WallpaperList").IsVisible = mode == "builtin";
        Control<StackPanel>("LocalImagePanel").IsVisible = mode == "file";
    }
    private void UpdateSliderLabels()
    {
        Control<TextBlock>("MemoryText").Text = $"{Control<Slider>("MemorySlider").Value:F0} GB";
        Control<TextBlock>("BlurText").Text = $"{Control<Slider>("BlurSlider").Value:F0} px";
        Control<TextBlock>("OpacityText").Text = $"{Control<Slider>("OpacitySlider").Value:P0}";
        Control<TextBlock>("CardOpacityText").Text = $"{Control<Slider>("CardOpacitySlider").Value:P0}";
    }
    private void FillWallpapers(string? selected)
    {
        var list = Control<ListBox>("WallpaperList");
        if (!_wallpapersLoaded)
        {
            foreach (var wallpaper in Starcloud.App.Services.AppearanceService.Wallpapers)
            {
                using var stream = Avalonia.Platform.AssetLoader.Open(new Uri($"avares://Starcloud.App/Assets/Wallpapers/{wallpaper.FileName}"));
                var image = new Avalonia.Media.Imaging.Bitmap(stream);
                _wallpaperImages.Add(image);
                var panel = new StackPanel { Width = 128, Spacing = 4 };
                panel.Children.Add(new Image { Source = image, Height = 72, Stretch = Avalonia.Media.Stretch.UniformToFill });
                panel.Children.Add(new TextBlock { Text = wallpaper.Name, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center, FontSize = 12 });
                list.Items.Add(new ListBoxItem { Tag = wallpaper.Id, Content = panel });
            }
            _wallpapersLoaded = true;
        }
        list.SelectedItem = list.Items.OfType<ListBoxItem>().FirstOrDefault(i => i.Tag?.ToString() == selected);
    }
    private async void Wallpaper_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_ready || Control<ListBox>("WallpaperList").SelectedItem is not ListBoxItem item) return;
        var id = item.Tag?.ToString();
        await SaveAsync(s => s.BackgroundBuiltinId = id);
    }
    private async void PickImage_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        var provider = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (provider is null) { ShowError("当前平台无法打开文件选择器。"); return; }
        try
        {
            var files = await provider.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions { Title = "选择背景图片", AllowMultiple = false, FileTypeFilter = [Avalonia.Platform.Storage.FilePickerFileTypes.ImageAll] });
            var file = files.FirstOrDefault();
            if (file is null) return;
            if (!file.Path.IsFile) throw new InvalidOperationException("请选择本地图片文件。");
            var path = file.Path.LocalPath;
            using (var check = new Avalonia.Media.Imaging.Bitmap(path)) { }
            await SaveAsync(s => s.BackgroundImagePath = path);
            Control<TextBlock>("ImagePathText").Text = (await _settings.ReadAsync()).BackgroundImagePath ?? "";
        }
        catch (Exception ex) { ShowError($"图片无法使用：{ex.Message}"); }
    }
    private sealed record JavaChoice(Starcloud.Core.Services.JavaRuntime Runtime) { public override string ToString() => $"Java {Runtime.MajorVersion} · {Runtime.Executable}"; }
    private async void ScanJava_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        var button = Control<Button>("ScanJavaButton");
        button.IsEnabled = false;
        try
        {
            var runtimes = await _java.ListRuntimesAsync();
            var combo = Control<ComboBox>("JavaRuntimeCombo");
            combo.ItemsSource = runtimes.Select(r => new JavaChoice(r)).ToArray();
            combo.IsVisible = runtimes.Count > 0;
            Control<TextBlock>("JavaStatus").Text = runtimes.Count == 0 ? "没有发现本机 Java。启动时仍会尝试由 Core 自动选择。" : $"发现 {runtimes.Count} 个真实 Java 运行时。";
        }
        catch (Exception ex) { Control<TextBlock>("JavaStatus").Text = $"扫描 Java 失败：{ex.Message}"; }
        finally { button.IsEnabled = true; }
    }
    private async void JavaRuntime_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_ready || (sender as ComboBox)?.SelectedItem is not JavaChoice choice) return;
        var path = choice.Runtime.Executable;
        await SaveAsync(s => s.JavaExecutable = path);
        Control<TextBox>("JavaPathBox").Text = (await _settings.ReadAsync()).JavaExecutable ?? "";
    }
}
