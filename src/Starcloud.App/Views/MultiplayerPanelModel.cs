using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Starcloud.Core.Services;
using Starcloud.Core.Services.Multiplayer;

namespace Starcloud.App.Views;

/// <summary>联机页数据（好友页「联机」Tab）：提供方 / 核心 / 中继 / 端口 / 邀请地址 / 日志。</summary>
public sealed class MultiplayerPanelModel : ObservableObject, IDisposable
{
    private readonly MultiplayerService _mp;
    private readonly Func<LauncherSettings> _settings;
    private readonly Func<Task> _persist;
    private readonly CancellationTokenSource _lifetime = new();
    private bool _disposed;

    public ObservableCollection<MultiplayerProviderRow> Providers { get; } = [];
    public ObservableCollection<RedstoneRelay> Relays { get; } = [];

    private MultiplayerProviderRow? _selectedProvider;
    public MultiplayerProviderRow? SelectedProvider
    {
        get => _selectedProvider;
        set
        {
            if (!SetProperty(ref _selectedProvider, value) || value is null) return;
            _ = SwitchProviderAsync(value);
        }
    }

    private RedstoneRelay? _selectedRelay;
    public RedstoneRelay? SelectedRelay
    {
        get => _selectedRelay;
        set
        {
            if (!SetProperty(ref _selectedRelay, value) || value is null) return;
            _settings().MultiplayerRelay = value.Host;
            _ = _persist();
        }
    }

    private string _portText = "25565";
    public string PortText
    {
        get => _portText;
        set => SetProperty(ref _portText, value);
    }

    private string _phaseText = "未联机";
    public string PhaseText { get => _phaseText; private set => SetProperty(ref _phaseText, value); }

    private string _coreText = "未安装";
    public string CoreText { get => _coreText; private set => SetProperty(ref _coreText, value); }

    private string _endpoint = "";
    public string Endpoint
    {
        get => _endpoint;
        private set { if (SetProperty(ref _endpoint, value)) OnPropertyChanged(nameof(HasEndpoint)); }
    }
    public bool HasEndpoint => Endpoint.Length > 0;

    private string _error = "";
    public string Error
    {
        get => _error;
        private set
        {
            if (!SetProperty(ref _error, value)) return;
            OnPropertyChanged(nameof(HasError));
            // 错误统一走框架层 Toast，面板里不再留行内红字。
            if (value.Length > 0)
                Starcloud.App.Views.Controls.Toast.Show(value, Starcloud.App.Views.Controls.ToastKind.Error);
        }
    }
    public bool HasError => Error.Length > 0;

    private string _status = "";
    public string Status
    {
        get => _status;
        private set
        {
            if (!SetProperty(ref _status, value)) return;
            OnPropertyChanged(nameof(HasStatus));
        }
    }
    public bool HasStatus => Status.Length > 0;

    private string _logs = "";
    public string Logs { get => _logs; private set => SetProperty(ref _logs, value); }

    private bool _busy;
    public bool Busy
    {
        get => _busy;
        private set
        {
            if (!SetProperty(ref _busy, value)) return;
            RaiseActions();
        }
    }

    private bool _sessionRunning;
    public bool SessionRunning
    {
        get => _sessionRunning;
        private set { if (SetProperty(ref _sessionRunning, value)) RaiseActions(); }
    }

    private bool _coreInstalled;
    public bool CoreInstalled
    {
        get => _coreInstalled;
        private set { if (SetProperty(ref _coreInstalled, value)) RaiseActions(); }
    }

    public bool SupportsJoin => SelectedProvider?.SupportsJoin ?? true;
    public bool IsRedstone => SelectedProvider?.Id == "redstone";
    public bool CanHost => !Busy && CoreInstalled && (!IsRedstone || SelectedRelay is not null) && !SessionRunning;
    public bool CanStop => !Busy && SessionRunning;
    public bool CanJoin => CanHost && SupportsJoin;
    public bool CanInstall => !Busy && !CoreInstalled;

    public MultiplayerPanelModel(MultiplayerService mp, Func<LauncherSettings> settings, Func<Task> persist)
    {
        _mp = mp;
        _settings = settings;
        _persist = persist;
    }

    public async Task InitializeAsync()
    {
        var activeId = _mp.Active.Id;
        Providers.Clear();
        foreach (var info in _mp.Providers)
        {
            Providers.Add(new MultiplayerProviderRow(info));
        }
        _selectedProvider = Providers.FirstOrDefault(p => p.Id == activeId) ?? Providers.FirstOrDefault();
        OnPropertyChanged(nameof(SelectedProvider));
        PortText = _settings().MultiplayerHostPort.ToString();
        _mp.Changed += OnChanged;
        _mp.StartPolling();
        await RefreshAsync();
        await RefreshRelaysAsync();
    }

    private void OnChanged(MultiplayerSnapshot snap) =>
        Dispatcher.UIThread.Post(() => Apply(snap));

    public async Task RefreshAsync()
    {
        try
        {
            var snap = await _mp.RefreshAsync(_lifetime.Token);
            Apply(snap);
            Logs = await _mp.FetchLogsAsync(_lifetime.Token);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Error = ex.Message;
        }
    }

    private void Apply(MultiplayerSnapshot snap)
    {
        PhaseText = PhaseLabel(snap.State.Phase);
        Endpoint = snap.State.Address ?? snap.State.Room ?? "";
        CoreText = snap.Core.Installed
            ? (string.IsNullOrWhiteSpace(snap.Core.Version) ? "已就绪" : $"已就绪 v{snap.Core.Version}")
            : "未安装";
        CoreInstalled = snap.Core.Installed;
        SessionRunning = snap.State.Phase is not MultiplayerPhase.Idle and not MultiplayerPhase.Failed;
        Error = snap.LastError ?? snap.State.Error ?? "";
        RaiseActions();
    }

    private static string PhaseLabel(MultiplayerPhase phase) => phase switch
    {
        MultiplayerPhase.Idle => "未联机",
        MultiplayerPhase.HostScanning => "正在扫描局域网世界",
        MultiplayerPhase.HostStarting => "正在启动隧道",
        MultiplayerPhase.HostReady => "已创建房间",
        MultiplayerPhase.GuestConnecting => "正在连接房主",
        MultiplayerPhase.GuestEntering => "正在进入",
        MultiplayerPhase.GuestReady => "已进入虚拟局域网",
        _ => "联机失败",
    };

    private void RaiseActions()
    {
        OnPropertyChanged(nameof(SupportsJoin));
        OnPropertyChanged(nameof(IsRedstone));
        OnPropertyChanged(nameof(CanHost));
        OnPropertyChanged(nameof(CanStop));
        OnPropertyChanged(nameof(CanJoin));
        OnPropertyChanged(nameof(CanInstall));
    }

    private async Task SwitchProviderAsync(MultiplayerProviderRow row)
    {
        if (Busy) return;
        try
        {
            if (_mp.Active.Id != row.Id)
            {
                if (SessionRunning) await _mp.StopAsync(_lifetime.Token);
                _mp.SelectProvider(row.Id);
            }
            RaiseActions();
            await RefreshAsync();
            await RefreshRelaysAsync();
        }
        catch (Exception ex)
        {
            Error = ex.Message;
        }
    }

    public void Notify(string text) => Status = text;

    public async Task RefreshRelaysAsync()
    {
        if (!IsRedstone) return;
        try
        {
            if (_mp.Active is not RedstoneMultiplayerProvider red) return;
            var relays = await red.FetchRelaysAsync(_lifetime.Token);
            Relays.Clear();
            foreach (var relay in relays) Relays.Add(relay);
            var wanted = _settings().MultiplayerRelay;
            SelectedRelay = Relays.FirstOrDefault(r => r.Host == wanted) ?? Relays.FirstOrDefault();
            if (SelectedRelay is null) Error = "官方当前没有可用中继，请稍后再试";
        }
        catch (Exception ex)
        {
            Error = $"中继列表获取失败：{ex.Message}";
        }
    }

    public async Task InstallCoreAsync()
    {
        if (Busy) return;
        Busy = true;
        Status = "正在下载联机内核…";
        try
        {
            var progress = new Progress<MultiplayerProgress>(p =>
                Dispatcher.UIThread.Post(() => Status = p.Total is > 0
                    ? $"{p.Stage} {p.Bytes * 100 / p.Total.Value}%"
                    : p.Stage));
            await _mp.InstallCoreAsync(progress, _lifetime.Token);
            Status = "联机内核安装完成";
            await RefreshAsync();
        }
        catch (OperationCanceledException)
        {
            Status = "已取消";
        }
        catch (Exception ex)
        {
            Error = ex.Message;
        }
        finally
        {
            Busy = false;
        }
    }

    public async Task HostAsync()
    {
        if (Busy) return;
        if (!int.TryParse(PortText.Trim(), out var port) || port is <= 0 or > 65535)
        {
            Error = "本地游戏端口无效（1-65535）";
            return;
        }
        Busy = true;
        Error = "";
        Status = "正在创建房间…";
        try
        {
            _settings().MultiplayerHostPort = port;
            await _persist();
            if (_mp.Active is RedstoneMultiplayerProvider red)
            {
                if (SelectedRelay is null)
                {
                    Error = "请先选择一个中继节点";
                    return;
                }
                await red.HostAsync(_mp.Nickname, [SelectedRelay.Host], _lifetime.Token);
            }
            else
            {
                await _mp.HostAsync(_lifetime.Token);
            }
            Status = "";
            await RefreshAsync();
            Logs = await _mp.FetchLogsAsync(_lifetime.Token);
        }
        catch (Exception ex)
        {
            Error = ex.Message;
        }
        finally
        {
            Busy = false;
        }
    }

    public async Task JoinAsync(string room)
    {
        if (Busy || string.IsNullOrWhiteSpace(room)) return;
        Busy = true;
        Error = "";
        try
        {
            await _mp.JoinAsync(room, _lifetime.Token);
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            Error = ex.Message;
        }
        finally
        {
            Busy = false;
        }
    }

    public async Task StopAsync()
    {
        if (Busy) return;
        Busy = true;
        Status = "正在停止联机…";
        try
        {
            await _mp.StopAsync(_lifetime.Token);
            Status = "";
            Endpoint = "";
            Logs = await _mp.FetchLogsAsync(_lifetime.Token);
        }
        catch (Exception ex)
        {
            Error = ex.Message;
        }
        finally
        {
            Busy = false;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _mp.Changed -= OnChanged;
        _mp.StopPolling();
        _lifetime.Cancel();
        _lifetime.Dispose();
    }
}

public sealed class MultiplayerProviderRow(MultiplayerProviderInfo info)
{
    public string Id { get; } = info.Id;
    public string DisplayName { get; } = info.DisplayName;
    public string Vendor { get; } = info.Vendor;
    public bool SupportsJoin { get; } = info.SupportsJoin;
    public string Display => Vendor.Length > 0 && Vendor != DisplayName ? $"{DisplayName}（{Vendor}）" : DisplayName;
    public override string ToString() => Display;
}
