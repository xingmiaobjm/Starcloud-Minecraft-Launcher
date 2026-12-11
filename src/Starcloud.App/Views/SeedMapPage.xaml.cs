using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Starcloud.App.Views.Controls;
using Starcloud.Core.Services;
using Starcloud.SeedMap;

namespace Starcloud.App.Views;

/// <summary>
/// 桌面种子地图：默认走进程内 Cubiomes + Avalonia/Skia 直绘。
/// 旧的 NativeWebView + 本地回环 HTTP 实现保留在 STARCLOUD_SEEDMAP_LEGACY_WEBVIEW=1 后面兜底。
/// </summary>
public partial class SeedMapPage : UserControl
{
    private readonly NativeWebView _web;
    private readonly Border _errorPanel;
    private readonly TextBlock _errorText;
    private readonly ContentControl _mapHost;
    private readonly Border _hudPanel;
    private readonly TextBlock _hudText;
    private readonly TextBox _seedBox;
    private readonly ComboBox _versionBox;
    private readonly ComboBox _dimBox;
    private readonly CheckBox _structureBox;
    private readonly CheckBox _slimeBox;
    private readonly TextBlock _statusText;
    private readonly TextBlock _zoomText;
    private readonly TextBlock _capabilityText;
    private readonly Button _applySeedButton;
    private readonly Button _zoomInButton;
    private readonly Button _zoomOutButton;
    private readonly Button _legacyButton;

    private SeedMapCanvas? _map;
    private SeedMapServer? _server;
    private bool _started;
    private bool _nativeReady;

    public SeedMapPage()
    {
        AvaloniaXamlLoader.Load(this);
        _web = this.FindControl<NativeWebView>("Web")!;
        _errorPanel = this.FindControl<Border>("ErrorPanel")!;
        _errorText = this.FindControl<TextBlock>("ErrorText")!;
        _mapHost = this.FindControl<ContentControl>("MapHost")!;
        _hudPanel = this.FindControl<Border>("HudPanel")!;
        _hudText = this.FindControl<TextBlock>("HudText")!;
        _seedBox = this.FindControl<TextBox>("SeedBox")!;
        _versionBox = this.FindControl<ComboBox>("VersionBox")!;
        _dimBox = this.FindControl<ComboBox>("DimBox")!;
        _structureBox = this.FindControl<CheckBox>("StructureBox")!;
        _slimeBox = this.FindControl<CheckBox>("SlimeBox")!;
        _statusText = this.FindControl<TextBlock>("StatusText")!;
        _zoomText = this.FindControl<TextBlock>("ZoomText")!;
        _capabilityText = this.FindControl<TextBlock>("CapabilityText")!;
        _applySeedButton = this.FindControl<Button>("ApplySeedButton")!;
        _zoomInButton = this.FindControl<Button>("ZoomInButton")!;
        _zoomOutButton = this.FindControl<Button>("ZoomOutButton")!;
        _legacyButton = this.FindControl<Button>("LegacyButton")!;

        BuildVersionItems();
        BuildDimensionItems();
        WireEvents();

        Loaded += (_, _) => Start();
        Unloaded += (_, _) => Stop();
    }

    private static bool UseLegacyWebView =>
        string.Equals(
            Environment.GetEnvironmentVariable("STARCLOUD_SEEDMAP_LEGACY_WEBVIEW"),
            "1",
            StringComparison.OrdinalIgnoreCase);

    private void BuildVersionItems()
    {
        foreach (var entry in SeedMapVersionTable.Entries)
        {
            _versionBox.Items.Add(new ComboBoxItem
            {
                Content = entry.Label,
                Tag = entry,
                IsEnabled = entry.Supported,
            });
        }

        var index = 0;
        for (var i = 0; i < SeedMapVersionTable.Entries.Count; i++)
        {
            if (ReferenceEquals(SeedMapVersionTable.Entries[i], SeedMapVersionTable.Default))
            {
                index = i;
                break;
            }
        }
        _versionBox.SelectedIndex = index;
    }

    private void BuildDimensionItems()
    {
        _dimBox.Items.Add(new ComboBoxItem { Content = "主世界", Tag = 0 });
        _dimBox.Items.Add(new ComboBoxItem { Content = "下界", Tag = -1 });
        _dimBox.Items.Add(new ComboBoxItem { Content = "末地", Tag = 1 });
        _dimBox.SelectedIndex = 0;
    }

    private void WireEvents()
    {
        _applySeedButton.Click += (_, _) => ApplyModel();
        _seedBox.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            ApplyModel();
            e.Handled = true;
        };

        _versionBox.SelectionChanged += (_, _) => ApplyModel();
        _dimBox.SelectionChanged += (_, _) => ApplyModel();

        _zoomInButton.Click += (_, _) =>
        {
            _map?.ZoomIn();
            UpdateZoomLabel();
        };
        _zoomOutButton.Click += (_, _) =>
        {
            _map?.ZoomOut();
            UpdateZoomLabel();
        };

        _structureBox.IsCheckedChanged += (_, _) =>
            _map?.SetStructures(_structureBox.IsChecked == true);
        _slimeBox.IsCheckedChanged += (_, _) =>
            _map?.SetSlime(_slimeBox.IsChecked == true);
    }

    private void Start()
    {
        if (_started) return;
        _started = true;

        try
        {
            var library = ResolveNativeLibrary();
            if (library is null)
            {
                ShowFatal("缺少种子地图引擎（Assets/SeedMap/win-x64/seedmap.dll 或 linux-x64/libseedmap.so）。\n" +
                          "请重新安装完整版本，或检查安全软件是否拦截了该文件。");
                return;
            }

            SeedMapNative.Configure(library);
            _nativeReady = true;
            _legacyButton.IsVisible = true;

            if (UseLegacyWebView)
            {
                StartLegacy();
                return;
            }

            ApplyModel();
        }
        catch (Exception ex)
        {
            ShowFatal("种子地图启动失败：" + ex.Message);
        }
    }

    private void Legacy_Click(object? sender, RoutedEventArgs e) =>
        StartLegacy("已手动切换到兼容 WebView。");

    private void StartLegacy(string? reason = null)
    {
        try
        {
            var previous = _server;
            _server = null;
            if (previous is not null) _ = previous.DisposeAsync().AsTask();

            TearDownMap();
            _nativeReady = false;
            _errorPanel.IsVisible = false;
            _hudPanel.IsVisible = false;
            _mapHost.IsVisible = false;
            _legacyButton.IsVisible = false;

            var server = new SeedMapServer(m => LauncherLog.Write("seedmap", m));
            _server = server;
            _web.Source = new Uri(server.BaseUrl);
            _web.IsVisible = true;
            _statusText.Text = reason is null ? "兼容模式：WebView" : "原生渲染不可用，已回退到兼容 WebView";
            if (reason is not null) LauncherLog.Write("seedmap", reason);
        }
        catch (Exception ex)
        {
            ShowFatal("兼容 WebView 启动失败：" + ex.Message);
        }
    }

    private void ApplyModel()
    {
        // 构造期会触发 ComboBox.SelectionChanged，此时还没有 Loaded，也没有配置原生库。
        if (!_started || !_nativeReady) return;
        try { ApplyModelCore(); }
        catch (Exception ex)
        {
            // 原生 Skia 绘制失败（驱动 / 字体 / 画布尺寸异常）时保留可用的兼容路径。
            LauncherLog.Write("seedmap", "原生渲染失败：" + ex);
            StartLegacy("原生渲染失败，已回退到兼容 WebView：" + ex.Message);
        }
    }

    private void ApplyModelCore()
    {
        var entry = SelectedVersion();
        if (entry is null)
        {
            ShowFatal("无法识别所选版本。");
            return;
        }

        if (!entry.Supported)
        {
            ShowUnsupported(entry);
            return;
        }

        HideError();
        var map = EnsureMap();
        UpdateCapabilityUi(entry);

        var seed = SeedMapRenderer.ParseSeed(_seedBox.Text ?? "0");
        var dim = SelectedDimension();
        map.SetStructures(_structureBox.IsChecked == true);
        map.SetSlime(_slimeBox.IsChecked == true);
        map.SetModel(seed, entry.CubiomesId!.Value, dim, entry.Capabilities);

        // 先把模型设好再挂进可视化树，避免先用默认种子空跑一轮瓦片。
        if (_mapHost.Content is null) _mapHost.Content = map.CreateHost();
        _mapHost.IsVisible = true;
        _web.IsVisible = false;
        _hudPanel.IsVisible = true;

        UpdateZoomLabel();
        _statusText.Text = $"已加载 · {entry.Label}";
    }

    private SeedMapCanvas EnsureMap()
    {
        if (_map is not null) return _map;

        _map = new SeedMapCanvas(message => LauncherLog.Write("seedmap", message));
        _map.StatusChanged += text =>
        {
            if (_map is not null) _statusText.Text = text;
        };
        _map.HudChanged += text =>
        {
            _hudText.Text = text;
            _hudPanel.IsVisible = true;
        };
        _map.ZoomChanged += _ => UpdateZoomLabel();

        return _map;
    }

    private void TearDownMap()
    {
        var map = _map;
        _map = null;
        _mapHost.Content = null;
        _hudPanel.IsVisible = false;
        map?.Dispose();
    }

    private SeedMapVersionEntry? SelectedVersion() =>
        (_versionBox.SelectedItem as ComboBoxItem)?.Tag as SeedMapVersionEntry;

    private int SelectedDimension() =>
        (_dimBox.SelectedItem as ComboBoxItem)?.Tag is int dim ? dim : 0;

    private void ShowUnsupported(SeedMapVersionEntry entry)
    {
        TearDownMap();
        _structureBox.IsEnabled = false;
        _slimeBox.IsEnabled = false;
        _dimBox.IsEnabled = false;
        _capabilityText.Text = "能力：无";
        _statusText.Text = "该版本不受支持";
        _errorText.Text =
            $"{entry.LauncherId} 暂不支持：{entry.UnsupportedReason}。\n" +
            "Cubiomes 只能安全生成到 1.21 Winter Drop；为避免画出错误地形，该版本已置灰。";
        _errorPanel.IsVisible = true;
    }

    private void ShowFatal(string message)
    {
        TearDownMap();
        _errorText.Text = message;
        _errorPanel.IsVisible = true;
        _statusText.Text = "不可用";
        _hudPanel.IsVisible = false;
        _web.IsVisible = false;
    }

    private void HideError() => _errorPanel.IsVisible = false;

    private void UpdateCapabilityUi(SeedMapVersionEntry entry)
    {
        var capabilities = entry.Capabilities;
        _structureBox.IsEnabled = capabilities.Has(SeedMapCapabilities.Structures);
        _slimeBox.IsEnabled = capabilities.Has(SeedMapCapabilities.SlimeChunks) &&
                              SelectedDimension() == 0;
        _dimBox.IsEnabled = capabilities.Has(SeedMapCapabilities.Dimensions);

        var parts = new List<string>();
        if (capabilities.Has(SeedMapCapabilities.Terrain)) parts.Add("地形");
        if (capabilities.Has(SeedMapCapabilities.Structures)) parts.Add("结构");
        if (capabilities.Has(SeedMapCapabilities.SlimeChunks)) parts.Add("史莱姆");
        if (capabilities.Has(SeedMapCapabilities.Dimensions)) parts.Add("维度");
        if (capabilities.Has(SeedMapCapabilities.Ore)) parts.Add("矿石");
        if (capabilities.Has(SeedMapCapabilities.Underground)) parts.Add("地下");

        var text = parts.Count == 0 ? "能力：无" : "能力：" + string.Join(" · ", parts);
        if (!capabilities.Has(SeedMapCapabilities.Ore) &&
            !capabilities.Has(SeedMapCapabilities.Underground))
            text += "（矿石/地下未提供）";
        _capabilityText.Text = text;
    }

    private void UpdateZoomLabel()
    {
        _zoomText.Text = $"{_map?.Bpp ?? 4} 方块/像素";
    }

    private static string? ResolveNativeLibrary()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "Assets", "SeedMap");
        var windows = Path.Combine(root, "win-x64", "seedmap.dll");
        if (File.Exists(windows)) return windows;

        var linux = Path.Combine(root, "linux-x64", "libseedmap.so");
        if (File.Exists(linux)) return linux;

        return null;
    }

    private void Stop()
    {
        _started = false;
        _nativeReady = false;
        TearDownMap();

        var server = _server;
        _server = null;
        if (server is not null) _ = server.DisposeAsync().AsTask();

        _web.IsVisible = false;
        _legacyButton.IsVisible = false;
    }
}
