using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Starcloud.Stellaria.Kernel;

namespace Starcloud.App.Views;

/// <summary>Presentation state for the plugins page; runtime data always comes from the supplied shared instances.</summary>
public sealed class PluginsPageModel : ObservableObject
{
    private bool _busy, _refreshing, _showDisclaimer, _isError;
    private string _status = "", _warnings = "", _planText = "";
    private int _refreshGeneration;
    public PluginsPageBackend Backend { get; }
    public ObservableCollection<PluginsPageKernelRow> KernelRows { get; } = [];
    public ObservableCollection<PluginsPageInstalled> Rows { get; } = [];
    public ObservableCollection<PluginsPagePanel> Panels { get; } = [];
    public bool IsBusy { get => _busy; private set { if (SetProperty(ref _busy, value)) OnPropertyChanged(nameof(CanInteract)); } }
    public bool CanInteract => !IsBusy;
    public bool IsRefreshing { get => _refreshing; private set { if (SetProperty(ref _refreshing, value)) OnPropertyChanged(nameof(IsEmpty)); } }
    public bool IsEmpty => !IsRefreshing && Rows.Count == 0;
    public bool IsKernelEmpty => KernelRows.Count == 0;
    public bool HasPanels => Panels.Count > 0;
    public bool ShowDisclaimer { get => _showDisclaimer; private set => SetProperty(ref _showDisclaimer, value); }
    public bool IsError { get => _isError; private set => SetProperty(ref _isError, value); }
    public string Status { get => _status; private set { if (SetProperty(ref _status, value)) OnPropertyChanged(nameof(HasStatus)); } }
    public bool HasStatus => !string.IsNullOrWhiteSpace(Status);
    public string Warnings { get => _warnings; private set { if (SetProperty(ref _warnings, value)) OnPropertyChanged(nameof(HasWarnings)); } }
    public bool HasWarnings => !string.IsNullOrWhiteSpace(Warnings);
    public bool HasAvailabilityWarning => Backend.Runtime?.Kernel is null || !Backend.HostAvailable;
    public string AvailabilityWarning => Backend.Runtime?.Kernel is null
        ? Backend.HostAvailable ? "内核运行状态暂不可用。已安装插件的运行状态来自当前插件宿主。"
            : "内核运行状态暂不可用，插件启停与卸载暂不可用。已安装列表来自本地插件文件。"
        : "插件启停与卸载暂不可用。内核状态与本地已安装列表仍可查看。";
    public string KernelSummary => Backend.Runtime?.Kernel is null
        ? $"运行实例未接入 · 内核 {KernelVersion.Kernel}"
        : $"共 {KernelRows.Count} 个 · 内核 {KernelVersion.Kernel}";
    public string KernelEmptyText => Backend.Runtime?.Kernel is null ? "当前无法读取内核插件运行状态" : "内核当前没有登记插件";
    public string PlanText { get => _planText; private set { if (SetProperty(ref _planText, value)) OnPropertyChanged(nameof(HasPlanText)); } }
    public bool HasPlanText => !string.IsNullOrWhiteSpace(PlanText);

    public PluginsPageModel(PluginsPageBackend backend) => Backend = backend;

    public async Task RefreshAsync()
    {
        var generation = ++_refreshGeneration;
        IsRefreshing = true;
        try
        {
            var snapshot = await Task.Run(Backend.Scan);
            if (generation != _refreshGeneration) return;
            KernelRows.Clear();
            foreach (var row in snapshot.KernelRows) KernelRows.Add(row);
            Rows.Clear();
            foreach (var row in snapshot.Plugins) Rows.Add(row);
            Panels.Clear();
            foreach (var panel in snapshot.Panels) Panels.Add(panel);
            OnPropertyChanged(nameof(HasPanels));
            ShowDisclaimer = snapshot.ShowDisclaimer;
            PlanText = snapshot.PlanText;
            Warnings = string.Join(Environment.NewLine, snapshot.Warnings);
        }
        catch (Exception ex)
        {
            if (generation != _refreshGeneration) return;
            KernelRows.Clear(); Rows.Clear();
            Warnings = $"无法读取插件信息：{ex.Message}";
        }
        finally
        {
            if (generation == _refreshGeneration)
            {
                IsRefreshing = false;
                OnPropertyChanged(nameof(IsEmpty));
                OnPropertyChanged(nameof(IsKernelEmpty));
                OnPropertyChanged(nameof(KernelSummary));
            }
        }
    }

    public async Task RunAsync(Func<Task<string?>> operation)
    {
        if (IsBusy) return;
        IsBusy = true; Status = ""; IsError = false;
        try { Status = await operation() ?? ""; }
        catch (OperationCanceledException) { Status = "操作已取消。"; }
        catch (Exception ex) { IsError = true; Status = ex.Message; }
        finally { IsBusy = false; await RefreshAsync(); }
    }

    public Task DismissDisclaimerAsync() => RunAsync(async () =>
    { await Backend.MarkDisclaimerShownAsync(); return null; });
}
