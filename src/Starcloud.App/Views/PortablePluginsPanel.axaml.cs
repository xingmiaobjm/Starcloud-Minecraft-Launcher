using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using Starcloud.App.Services;
using Starcloud.Core.Plugins.Portable;

namespace Starcloud.App.Views;

/// <summary>插件页「跨端插件」区：安装 .scplug、启用/停用、渲染声明式面板并执行动作。</summary>
public partial class PortablePluginsPanel : UserControl
{
    private PortablePluginsModel? _model;
    private PortablePluginRow? _pendingUninstall;

    public PortablePluginsPanel()
    {
        AvaloniaXamlLoader.Load(this);
        Loaded += OnLoaded;
        Unloaded += (_, _) =>
        {
            _model = null;
            _pendingUninstall = null;
            DataContext = null;
        };
    }

    private void OnLoaded(object? sender, RoutedEventArgs e)
    {
        if (_model is not null) return;
        try
        {
            var version = typeof(AppServices).Assembly.GetName().Version ?? new Version(0, 0, 0);
            var store = new PortablePluginStore(PortableHostPlatform.Windows,
                new Version(version.Major, version.Minor, version.Build));
            _model = new PortablePluginsModel(store, CopyAsync, OpenUrlAsync);
            DataContext = _model;
            _model.Reload();
        }
        catch (Exception ex)
        {
            LauncherUi.State.ReportError($"读取跨端插件失败：{ex.Message}");
        }
    }

    private async Task CopyAsync(string text)
    {
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is not null) await clipboard.SetTextAsync(text);
    }

    private async Task<bool> OpenUrlAsync(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https") return false;
        var top = TopLevel.GetTopLevel(this);
        return top?.Launcher is { } launcher && await launcher.LaunchUriAsync(uri);
    }

    private async void Install_Click(object? sender, RoutedEventArgs e)
    {
        if (_model is null) return;
        var top = TopLevel.GetTopLevel(this);
        if (top?.StorageProvider is null) return;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "选择跨端插件包",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Starcloud 跨端插件") { Patterns = ["*.scplug", "*.hmplug", "*.mclplug", "*.zip"] },
            ],
        });
        var path = files.FirstOrDefault()?.TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(path)) return;
        _pendingUninstall = null;
        await _model.InstallAsync(path);
    }

    private void Uninstall_Click(object? sender, RoutedEventArgs e)
    {
        if (_model is null || sender is not Button { Tag: PortablePluginRow row }) return;
        if (!ReferenceEquals(_pendingUninstall, row))
        {
            _pendingUninstall = row;
            _model.Notify($"再次点击“卸载”确认删除 {row.Manifest.Name}");
            return;
        }
        _pendingUninstall = null;
        _model.Uninstall(row);
    }

    private async void WidgetAction_Click(object? sender, RoutedEventArgs e)
    {
        if (_model is null || sender is not Button { Tag: PortableWidgetRow row }) return;
        await _model.InvokeAsync(row);
    }

    private async void WidgetLink_Click(object? sender, RoutedEventArgs e)
    {
        if (_model is null || sender is not Button { Tag: PortableWidgetRow row }) return;
        await _model.OpenLinkAsync(row);
    }
}
