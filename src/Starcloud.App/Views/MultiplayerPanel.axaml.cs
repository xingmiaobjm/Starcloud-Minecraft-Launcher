using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Starcloud.App.Services;

namespace Starcloud.App.Views;

/// <summary>好友页「联机」Tab：提供方 / 核心 / 中继 / 端口 / 邀请地址 / 日志。</summary>
public partial class MultiplayerPanel : UserControl
{
    private MultiplayerPanelModel? _model;

    public MultiplayerPanel()
    {
        AvaloniaXamlLoader.Load(this);
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private async void OnLoaded(object? sender, RoutedEventArgs e)
    {
        if (_model is not null) return;
        try
        {
            var services = AppServices.Instance;
            await services.InitializeCoreAsync();
            _model = new MultiplayerPanelModel(services.Multiplayer, () => services.Settings,
                () => services.UpdateSettingsAsync(_ => { }));
            DataContext = _model;
            await _model.InitializeAsync();
        }
        catch (Exception ex)
        {
            LauncherUi.State.ReportError($"联机服务初始化失败：{ex.Message}");
        }
    }

    private void OnUnloaded(object? sender, RoutedEventArgs e)
    {
        _model?.Dispose();
        _model = null;
        DataContext = null;
    }

    private async void InstallCore_Click(object? sender, RoutedEventArgs e)
    {
        if (_model is not null) await _model.InstallCoreAsync();
    }

    private async void RefreshRelays_Click(object? sender, RoutedEventArgs e)
    {
        if (_model is not null) await _model.RefreshRelaysAsync();
    }

    private async void Host_Click(object? sender, RoutedEventArgs e)
    {
        if (_model is not null) await _model.HostAsync();
    }

    private async void Stop_Click(object? sender, RoutedEventArgs e)
    {
        if (_model is not null) await _model.StopAsync();
    }

    private async void Join_Click(object? sender, RoutedEventArgs e)
    {
        if (_model is null) return;
        var box = this.FindControl<TextBox>("JoinRoomBox");
        await _model.JoinAsync(box?.Text ?? "");
    }

    private async void RefreshLogs_Click(object? sender, RoutedEventArgs e)
    {
        if (_model is not null) await _model.RefreshAsync();
    }

    private async void CopyEndpoint_Click(object? sender, RoutedEventArgs e)
    {
        if (_model is null || !_model.HasEndpoint) return;
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null)
        {
            LauncherUi.State.ReportError("系统剪贴板不可用。");
            return;
        }
        await clipboard.SetTextAsync(_model.Endpoint);
        _model.Notify("已复制邀请地址");
    }
}
