using Avalonia.Controls;
namespace Starcloud.App.Views;
using System.Reflection;
using Avalonia;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Starcloud.App.Views.Dialogs;
using Starcloud.App.Views.Plugins;
using Starcloud.Stellaria.Kernel;
using Starcloud.Core.Plugins;
using Starcloud.Core.Services;

public partial class PluginsPage : UserControl
{
    private readonly bool _followSharedBinding;
    private readonly DispatcherTimer _refreshTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private bool _attached;
    public PluginsPageModel Model { get; private set; }
    public PluginsPage() : this(CreateDefaultBackend(), true) { }
    public PluginsPage(PluginsPageBackend backend) : this(backend, false) { }
    private PluginsPage(PluginsPageBackend backend, bool followSharedBinding)
    {
        AvaloniaXamlLoader.Load(this);
        _followSharedBinding = followSharedBinding;
        Model = new(backend); DataContext = Model;
        _refreshTimer.Tick += (_, _) => QueueRefresh();
        AttachedToVisualTree += Page_Attached;
        DetachedFromVisualTree += Page_Detached;
    }
    private static PluginsPageBackend CreateDefaultBackend()
    {
        var version = typeof(PluginsPage).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0.4.0";
        return new(LauncherPaths.DataDir, version, PluginsPageRuntimeBinding.Current);
    }
    /// <summary>打开声明式插件面板：宿主解析数据、插件动作走 PluginHost.InvokeAction（带权限校验）。</summary>
    private async void ViewPanel_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: PluginsPagePanel panel } || panel.Root is null) return;
        if (TopLevel.GetTopLevel(this) is not Window owner) return;

        var host = Model.Backend.Runtime?.Host;
        var renderer = new PluginViewRenderer(new PluginViewContext
        {
            Resolve = _ => "",
            Invoke = action => { _ = host?.InvokeAction(panel.PluginId, action.Api, action.ArgsJson); },
        });

        var window = new Window
        {
            Title = string.IsNullOrWhiteSpace(panel.Title) ? panel.PluginId : panel.Title,
            Width = 560,
            Height = 520,
            Content = new ScrollViewer { Content = renderer.Render(panel.Root), Padding = new Thickness(16) },
        };
        await window.ShowDialog(owner);
    }

    private async void Page_Attached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        _attached = true;
        if (_followSharedBinding && !ReferenceEquals(Model.Backend.Runtime, PluginsPageRuntimeBinding.Current))
        { Model = new(CreateDefaultBackend()); DataContext = Model; }
        Subscribe();
        if (_followSharedBinding) PluginsPageRuntimeBinding.Changed += Binding_Changed;
        _refreshTimer.Start();
        await Model.RefreshAsync();
    }
    private void Page_Detached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        _attached = false; _refreshTimer.Stop(); Unsubscribe();
        if (_followSharedBinding) PluginsPageRuntimeBinding.Changed -= Binding_Changed;
        // The application owns both hosts; hiding the page never stops plugins.
    }
    private void Subscribe()
    {
        if (Model.Backend.Runtime?.Kernel is { } kernel) kernel.PluginChanged += Kernel_Changed;
        if (Model.Backend.Runtime?.Host is { } host) host.ContributionsChanged += QueueRefresh;
    }
    private void Unsubscribe()
    {
        if (Model.Backend.Runtime?.Kernel is { } kernel) kernel.PluginChanged -= Kernel_Changed;
        if (Model.Backend.Runtime?.Host is { } host) host.ContributionsChanged -= QueueRefresh;
    }
    private void Kernel_Changed(PluginRuntime runtime) => QueueRefresh();
    private void QueueRefresh() => Dispatcher.UIThread.Post(async () =>
    { if (_attached && !Model.IsBusy && !Model.IsRefreshing) await Model.RefreshAsync(); });
    private void Binding_Changed() => Dispatcher.UIThread.Post(async () =>
    {
        if (!_attached || Model.IsBusy || !_followSharedBinding) return;
        Unsubscribe(); Model = new(CreateDefaultBackend()); DataContext = Model; Subscribe();
        await Model.RefreshAsync();
    });
    private async Task RunAsync(Func<Task<string?>> action)
    {
        await Model.RunAsync(action);
        if (_followSharedBinding && !ReferenceEquals(Model.Backend.Runtime, PluginsPageRuntimeBinding.Current)) Binding_Changed();
    }
    private async void Install_Click(object? sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        var window = OwnerWindow();
        if (!window.StorageProvider.CanOpen) throw new InvalidOperationException("当前平台无法打开文件选择器。");
        var files = await window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        { Title = "安装插件", AllowMultiple = false, FileTypeFilter = [new FilePickerFileType("Starcloud 插件包") { Patterns = ["*.mclplug", "*.zip"] }] });
        if (files.Count == 0) return null;
        var path = files[0].TryGetLocalPath() ?? throw new InvalidOperationException("请选择本地插件包。");
        var name = await Model.Backend.InstallAsync(path);
        return $"插件已安装：{name}。打开开关后才会启用。";
    });
    private async void PluginToggle_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not ToggleSwitch { Tag: PluginsPageInstalled plugin } toggle) return;
        var enabled = toggle.IsChecked == true;
        if (enabled == plugin.Enabled) return;
        await RunAsync(async () =>
        {
            var changed = await Model.Backend.SetEnabledAsync(plugin, enabled, () => ConfirmAsync(
                $"加载第三方插件「{plugin.Name}」？",
                $"该插件由第三方（{plugin.Manifest.Author}）独立开发，启动器本体不对插件内容、合法性负责。\n\n声明的权限：{PluginsPageInstalled.DescribePermissions(plugin.Manifest)}\n\n插件无权修改游戏认证、UUID 与登录校验逻辑。确定启用吗？",
                "我已知晓风险，启用"));
            return changed ? enabled ? $"插件已启用：{plugin.Name}" : $"插件已停用：{plugin.Name}" : null;
        });
    }
    private async void Uninstall_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: PluginsPageInstalled plugin }) return;
        await RunAsync(async () => await Model.Backend.UninstallAsync(plugin, () => ConfirmAsync(
            $"卸载插件「{plugin.Name}」？", "插件文件与启用状态将被删除，此操作不可撤销。", "卸载"))
            ? $"插件已卸载：{plugin.Name}" : null);
    }
    private async void DismissDisclaimer_Click(object? sender, RoutedEventArgs e) => await Model.DismissDisclaimerAsync();
    private Window OwnerWindow() => TopLevel.GetTopLevel(this) as Window ?? throw new InvalidOperationException("当前页面没有可用于显示确认窗口的主窗口。");
    private async Task<bool> ConfirmAsync(string title, string message, string confirm)
    {
        var dialog = new ThemedDialog
        { Title = title, Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, MaxWidth = 520, Margin = new Thickness(20) },
          PrimaryButtonText = confirm, CloseButtonText = "取消", DefaultButton = DialogButton.Close };
        return await dialog.ShowAsync(OwnerWindow()) == DialogResult.Primary;
    }
}
