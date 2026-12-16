using Avalonia.Controls;
namespace Starcloud.App.Views;
using System.Reflection;
using Avalonia;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Starcloud.App.Services;
using Starcloud.App.Views.Dialogs;
using Starcloud.App.Views.Plugins;
using Starcloud.Stellaria.Kernel;
using Starcloud.Core.Plugins;
using Starcloud.Core.Services;

public partial class PluginsPage : UserControl
{
    private readonly bool _followSharedBinding;
    private bool _attached;
    public PluginsPageModel Model { get; private set; }
    public PluginsPage() : this(CreateDefaultBackend(), true) { }
    public PluginsPage(PluginsPageBackend backend) : this(backend, false) { }
    private PluginsPage(PluginsPageBackend backend, bool followSharedBinding)
    {
        AvaloniaXamlLoader.Load(this);
        _followSharedBinding = followSharedBinding;
        Model = new(backend, new HttpPluginMarketSource(), followSharedBinding ? AppServices.Instance.SettingsStore : null);
        DataContext = Model;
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
        await RefreshWithRetryAsync();
    }
    private void Page_Detached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        _attached = false; Unsubscribe();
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
    private async void Refresh_Click(object? sender, RoutedEventArgs e) => await RefreshWithRetryAsync();

    /// <summary>读取插件列表失败时弹模态错误框，用户点「重试」就地重跑，不再在页面里留一条红色横幅。</summary>
    private async Task RefreshWithRetryAsync()
    {
        await Model.RefreshAsync();
        if (!Model.RefreshFailed) return;
        if (await ErrorDialog.ShowForAsync(this, "读取插件列表失败", Model.RefreshError))
            await RefreshWithRetryAsync();
    }

    /// <summary>插件市场拉取失败同样走模态重试。</summary>
    private async Task LoadMarketWithRetryAsync()
    {
        await Model.LoadMarketAsync();
        await PromptMarketRetryAsync();
    }

    private async Task PromptMarketRetryAsync()
    {
        if (!Model.HasMarketError) return;
        if (await ErrorDialog.ShowForAsync(this, "插件市场加载失败", Model.MarketError))
            await LoadMarketWithRetryAsync();
    }
    private async void Install_Click(object? sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        var window = OwnerWindow();
        if (!window.StorageProvider.CanOpen) throw new InvalidOperationException("当前平台无法打开文件选择器。");
        var files = await window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "安装插件",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Starcloud 插件包") { Patterns = ["*.mclplug", "*.netplug", "*.scplug", "*.hmplug", "*.zip"] },
            ],
        });
        if (files.Count == 0) return null;
        var path = files[0].TryGetLocalPath() ?? throw new InvalidOperationException("请选择本地插件包。");
        var name = await Model.Backend.InstallAsync(path);
        return $"插件已安装：{name}。打开开关后才会启用。";
    });
    private async void PluginToggle_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not ToggleSwitch { Tag: PluginsPageItem item } toggle) return;
        var enabled = toggle.IsChecked == true;
        if (enabled == item.Row.ToggleChecked) return;
        await SetEnabledAsync(item, enabled);
    }

    private async void DetailToggle_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: PluginsPageItem item }) return;
        await SetEnabledAsync(item, !item.Row.ToggleChecked);
    }

    private async Task SetEnabledAsync(PluginsPageItem item, bool enabled)
    {
        var plugin = item.Row;
        await RunAsync(async () =>
        {
            var permissions = plugin.Candidate?.CodeManifest is { } manifest
                ? PluginsPageInstalled.DescribePermissions(manifest)
                : plugin.PermissionsText;
            // .netplug 会在启动器进程里执行本机代码，风险说明必须比脚本插件更直白。
            var nativeCode = plugin.Candidate?.Origin == PluginOrigin.Dotnet
                ? "\n\n这是 .NET 程序集插件：启用后其代码将在启动器进程内执行，请只安装你信任来源的插件包。"
                : "";
            var changed = await Model.Backend.SetEnabledAsync(plugin, enabled, () => ConfirmAsync(
                $"加载第三方插件「{plugin.Name}」？",
                $"该插件由第三方独立开发，启动器本体不对插件内容、合法性负责。\n\n声明的权限：{permissions}{nativeCode}\n\n插件无权修改游戏认证、UUID 与登录校验逻辑。确定启用吗？",
                "我已知晓风险，启用"));
            return changed ? enabled ? $"插件已启用：{plugin.Name}" : $"插件已停用：{plugin.Name}" : null;
        });
    }
    private void Row_Click(object? sender, RoutedEventArgs e)
    {
        if (ItemFrom(sender) is { } item) Model.OpenDetail(item);
    }
    private void Details_Click(object? sender, RoutedEventArgs e)
    {
        if (ItemFrom(sender) is { } item) Model.OpenDetail(item);
    }
    private void CloseDetail_Click(object? sender, RoutedEventArgs e) => Model.CloseDetail();
    private async void OpenMarket_Click(object? sender, RoutedEventArgs e)
    {
        await Model.OpenMarketAsync();
        await PromptMarketRetryAsync();
    }
    private async void RefreshMarket_Click(object? sender, RoutedEventArgs e) => await LoadMarketWithRetryAsync();
    private async void ManageMarketSources_Click(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        var current = await Model.ReadMarketSourcesAsync();
        var edited = await MarketSourcesDialog.ShowAsync(owner, current);
        if (edited is null) return;
        await Model.SaveMarketSourcesAsync(edited);
    }
    private void CloseMarket_Click(object? sender, RoutedEventArgs e) => Model.CloseMarket();
    private void Scope_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string scope }) Model.SetScope(scope);
    }
    private void MarketScope_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string scope }) Model.SetMarketScope(scope);
    }
    private void ResetFilters_Click(object? sender, RoutedEventArgs e) => Model.ResetFilters();
    private void ResetMarketFilters_Click(object? sender, RoutedEventArgs e) => Model.ResetMarketFilters();
    /// <summary>市场卡片里的“管理”回到列表并展开同一个已安装插件，不复制第二套详情视图。</summary>
    private void MarketManage_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: PluginsMarketEntry entry }) Model.RevealInstalled(entry.Id);
    }

    /// <summary>云端目录只提供下载地址；安装仍走本地插件安装器，校验清单、完整性与签名。</summary>
    private async void InstallMarket_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: PluginsMarketEntry entry } || !entry.CanInstall) return;
        var confirmed = await ConfirmAsync(
            $"安装云端插件「{entry.Name}」？",
            $"来源：{entry.TrustText}\n作者：{entry.AuthorText}\n版本：{entry.VersionText} · 大小：{entry.SizeText}\n声明的权限：{entry.PermissionsText}\n\n插件包从云端下载后会校验 SHA-256（若市场提供）、插件清单与签名。安装后默认不启用。",
            "下载并安装");
        if (!confirmed) return;

        await RunAsync(async () =>
        {
            string? path = null;
            try
            {
                path = await Model.MarketSource.DownloadAsync(entry);
                var name = await Model.Backend.InstallAsync(path);
                return $"插件已安装：{name}。在插件页打开开关后才会启用。";
            }
            finally
            {
                if (path is not null)
                    try { File.Delete(path); } catch { }
            }
        });
    }
    private async void Uninstall_Click(object? sender, RoutedEventArgs e)
    {
        if (ItemFrom(sender) is not { } item) return;
        var plugin = item.Row;
        await RunAsync(async () => await Model.Backend.UninstallAsync(plugin, () => ConfirmAsync(
            $"卸载插件「{plugin.Name}」？", "插件文件与启用状态将被删除，此操作不可撤销。", "卸载"))
            ? $"插件已卸载：{plugin.Name}" : null);
    }

    /// <summary>菜单在弹出层里，DataContext 可能不随视觉树继承；Tag 与 DataContext 都试一遍。</summary>
    private static PluginsPageItem? ItemFrom(object? sender) => sender switch
    {
        Button { Tag: PluginsPageItem item } => item,
        MenuItem { Tag: PluginsPageItem item } => item,
        MenuItem { DataContext: PluginsPageItem item } => item,
        _ => null,
    };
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
