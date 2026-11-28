using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Starcloud.Core.Services;
using Starcloud.SeedMap;

namespace Starcloud.App.Views;

/// <summary>
/// 桌面种子地图：Cubiomes 原生引擎 + 本地回环 HTTP + NativeWebView。
/// 引擎 win-x64 随安装包放在 Assets/SeedMap/win-x64/seedmap.dll。
/// 本工程的 XAML 是运行时加载（AvaloniaXamlLoader），控件用 FindControl 取。
/// </summary>
public partial class SeedMapPage : UserControl
{
    private readonly NativeWebView _web;
    private readonly Border _errorPanel;
    private readonly TextBlock _errorText;
    private SeedMapServer? _server;

    public SeedMapPage()
    {
        AvaloniaXamlLoader.Load(this);
        _web = this.FindControl<NativeWebView>("Web")!;
        _errorPanel = this.FindControl<Border>("ErrorPanel")!;
        _errorText = this.FindControl<TextBlock>("ErrorText")!;

        Loaded += (_, _) => Start();
        Unloaded += async (_, _) => await StopAsync();
    }

    private void Start()
    {
        try
        {
            var dll = Path.Combine(AppContext.BaseDirectory,
                "Assets", "SeedMap", "win-x64", "seedmap.dll");
            if (!File.Exists(dll))
            {
                ShowError("缺少种子地图引擎（Assets/SeedMap/win-x64/seedmap.dll）。\n" +
                          "请重新安装完整版本，或检查安全软件是否拦截了该文件。");
                return;
            }

            SeedMapNative.Configure(dll);
            _server = new SeedMapServer(m => LauncherLog.Write("seedmap", m));
            _web.Source = new Uri(_server.BaseUrl);
            _web.IsVisible = true;
            _errorPanel.IsVisible = false;
        }
        catch (Exception ex)
        {
            ShowError("种子地图启动失败：" + ex.Message);
        }
    }

    private void ShowError(string text)
    {
        _errorText.Text = text;
        _errorPanel.IsVisible = true;
        _web.IsVisible = false;
    }

    private async Task StopAsync()
    {
        var server = _server;
        _server = null;
        if (server is null) return;
        try { await server.DisposeAsync(); } catch { }
    }
}
