using System.Collections.ObjectModel;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using Starcloud.App.Services.Contracts;
using Starcloud.Core.Plugins.Market;
using Starcloud.Stellaria.Kernel;

namespace Starcloud.App.Views;

/// <summary>Presentation state for the plugins page; runtime data always comes from the supplied shared instances.</summary>
public sealed class PluginsPageModel : ObservableObject
{
    private static readonly string[] MarketGroupOrder = ["应用插件", "开发者工具", "实用工具"];
    private readonly IPluginMarketSource _market;
    private readonly ISettingsStore? _settings;
    private readonly List<PluginMarketSource> _marketSources = [];
    private readonly List<PluginsPageItem> _items = [];
    private readonly List<PluginsMarketEntry> _marketEntries = [];
    private bool _busy, _refreshing, _showDisclaimer, _isError, _refreshFailed, _isMarketOpen;
    private bool _marketLoading, _marketLoaded, _marketHasError;
    private string _status = "", _warnings = "", _planText = "", _refreshError = "", _marketError = "", _marketUpdatedText = "";
    private string _scope = "all", _marketScope = "all", _marketSourceFilter = "all";
    private string _searchText = "", _marketSearchText = "";
    private int _refreshGeneration, _marketGeneration;
    private string _refreshSignature = "";
    private string? _detailId;
    public PluginsPageBackend Backend { get; }
    public IPluginMarketSource MarketSource => _market;
    public ObservableCollection<PluginsPageKernelRow> KernelRows { get; } = [];
    public ObservableCollection<PluginsPageRow> Rows { get; } = [];
    public ObservableCollection<PluginsPageGroup> Groups { get; } = [];
    public ObservableCollection<PluginsMarketGroup> MarketGroups { get; } = [];
    public string MinKernelText => $"最小内核版本 {KernelVersion.Kernel} · 插件 API {KernelVersion.ApiVersion}";
    public ObservableCollection<PluginsPagePanel> Panels { get; } = [];
    public bool IsBusy { get => _busy; private set { if (SetProperty(ref _busy, value)) OnPropertyChanged(nameof(CanInteract)); } }
    public bool CanInteract => !IsBusy;
    public bool IsRefreshing
    {
        get => _refreshing;
        private set
        {
            if (!SetProperty(ref _refreshing, value)) return;
            OnPropertyChanged(nameof(IsEmpty));
            OnPropertyChanged(nameof(IsInitialLoading));
            OnPropertyChanged(nameof(IsFilteredEmpty));
            OnPropertyChanged(nameof(IsMarketEmpty));
        }
    }
    public bool IsEmpty => !IsRefreshing && _items.Count == 0;
    /// <summary>首次加载且还没有任何行时显示骨架屏；后续刷新保留现有内容，只走顶部细进度条。</summary>
    public bool IsInitialLoading => IsRefreshing && _items.Count == 0 && !RefreshFailed;
    public bool IsKernelEmpty => KernelRows.Count == 0;
    public bool HasPanels => Panels.Count > 0;
    public bool ShowDisclaimer { get => _showDisclaimer; private set => SetProperty(ref _showDisclaimer, value); }
    public bool IsError { get => _isError; private set => SetProperty(ref _isError, value); }
    public string Status
    {
        get => _status;
        private set
        {
            if (!SetProperty(ref _status, value)) return;
            OnPropertyChanged(nameof(HasStatus));
            // 操作结果统一走框架层 Toast，页面里不再保留会挤占布局的横幅。
            if (value.Length > 0)
            {
                Starcloud.App.Ui.Controls.Toast.Show(value,
                    IsError ? Starcloud.App.Ui.Controls.ToastKind.Error : Starcloud.App.Ui.Controls.ToastKind.Normal);
            }
        }
    }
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
        : $"共 {Rows.Count} 个 · 内核 {KernelVersion.Kernel}";
    public string KernelEmptyText => Backend.Runtime?.Kernel is null ? "当前无法读取内核插件运行状态" : "内核当前没有登记插件";
    public string PlanText { get => _planText; private set { if (SetProperty(ref _planText, value)) OnPropertyChanged(nameof(HasPlanText)); } }
    public bool HasPlanText => !string.IsNullOrWhiteSpace(PlanText);
    public bool RefreshFailed { get => _refreshFailed; private set => SetProperty(ref _refreshFailed, value); }
    public string RefreshError { get => _refreshError; private set => SetProperty(ref _refreshError, value); }

    /// <summary>插件页与插件市场共用同一份页面视图；市场是页面内的一层，不是独立路由。</summary>
    public bool IsMarketOpen
    {
        get => _isMarketOpen;
        private set
        {
            if (!SetProperty(ref _isMarketOpen, value)) return;
            OnPropertyChanged(nameof(IsPluginsViewOpen));
            OnPropertyChanged(nameof(IsListViewOpen));
        }
    }
    public bool IsPluginsViewOpen => !IsMarketOpen;

    /// <summary>列表页；打开详情或市场时让位，详情复用同一块右侧面板。</summary>
    public PluginsPageDetail? Detail { get; private set; }
    public bool IsDetailOpen => Detail is not null;
    public bool IsListViewOpen => !IsMarketOpen && !IsDetailOpen;

    public string SearchText { get => _searchText; set { if (SetProperty(ref _searchText, value)) RebuildGroups(); } }
    public string MarketSearchText { get => _marketSearchText; set { if (SetProperty(ref _marketSearchText, value)) RebuildMarket(); } }
    public bool IsScopeAll => _scope == "all";
    public bool IsScopeInstalled => _scope == "installed";
    public bool IsScopeBuiltin => _scope == "builtin";
    public bool IsMarketScopeAll => _marketScope == "all";
    public bool IsMarketScopeOfficial => _marketScope == "official";
    public bool IsMarketScopeCommunity => _marketScope == "community";
    public int TotalCount => _items.Count;
    public int InstalledCount => _items.Count(i => !i.Row.IsBuiltin);
    public int BuiltinCount => _items.Count(i => i.Row.IsBuiltin);
    public bool HasSearch => !string.IsNullOrWhiteSpace(SearchText);
    public bool IsFilteredEmpty => !IsRefreshing && _items.Count > 0 && Groups.Count == 0;
    /// <summary>没有第三方插件时，在“内置”之前保留一个“已安装 0”的上下文和入口。</summary>
    public bool ShowInstalledEmpty => !IsRefreshing && IsScopeAll && !HasSearch && TotalCount > 0 && InstalledCount == 0;
    public string EmptyTitle => HasSearch ? "没有匹配的插件"
        : IsScopeInstalled ? "还没有安装第三方插件" : "没有可显示的插件";
    public string EmptyHint => HasSearch ? "换个关键词，或清除筛选后再试。"
        : IsScopeInstalled ? "安装 .mclplug 或 .scplug 插件包后，会出现在这里。"
        : "添加插件包，或到插件市场查看云端插件。";

    // ── 云端插件市场 ──
    public bool IsMarketLoading
    {
        get => _marketLoading;
        private set
        {
            if (!SetProperty(ref _marketLoading, value)) return;
            OnPropertyChanged(nameof(IsMarketSkeletonVisible));
            OnPropertyChanged(nameof(IsMarketContentVisible));
            OnPropertyChanged(nameof(IsMarketEmpty));
        }
    }
    public bool HasMarketError => _marketHasError;
    public string MarketError { get => _marketError; private set { if (SetProperty(ref _marketError, value)) NotifyMarketState(); } }
    public string MarketUpdatedText { get => _marketUpdatedText; private set { if (SetProperty(ref _marketUpdatedText, value)) OnPropertyChanged(nameof(MarketStatusText)); } }
    public string MarketStatusText => _marketEntries.Count == 0
        ? "云端目录"
        : string.IsNullOrWhiteSpace(MarketUpdatedText) ? $"{_marketEntries.Count} 个" : $"{_marketEntries.Count} 个 · {MarketUpdatedText}";
    public int MarketTotalCount => SourceFilteredEntries().Count();
    public int MarketOfficialCount => SourceFilteredEntries().Count(e => e.Official);
    public int MarketCommunityCount => SourceFilteredEntries().Count(e => !e.Official);

    /// <summary>当前仓库筛选下的条目；计数徽标与列表使用同一范围，切换仓库后数字同步收缩。</summary>
    private IEnumerable<PluginsMarketEntry> SourceFilteredEntries() => _marketSourceFilter == "all"
        ? _marketEntries
        : _marketEntries.Where(e => string.Equals(e.SourceId, _marketSourceFilter, StringComparison.Ordinal));
    public ObservableCollection<PluginsMarketSourceOption> MarketSourceOptions { get; } = [];
    public string MarketSourceFilter => _marketSourceFilter;
    public PluginsMarketSourceOption? SelectedMarketSource
    {
        get => MarketSourceOptions.FirstOrDefault(o => o.Id == _marketSourceFilter) ?? MarketSourceOptions.FirstOrDefault();
        set
        {
            var id = value?.Id ?? "all";
            if (_marketSourceFilter == id) return;
            _marketSourceFilter = id;
            OnPropertyChanged();
            OnPropertyChanged(nameof(MarketSourceFilter));
            OnPropertyChanged(nameof(MarketHasFilter));
            OnPropertyChanged(nameof(MarketEmptyTitle));
            OnPropertyChanged(nameof(MarketEmptyHint));
            RebuildMarket();
        }
    }
    public bool HasEnabledMarketSource => _marketSources.Any(s => s.Enabled);
    public bool MarketHasSearch => !string.IsNullOrWhiteSpace(MarketSearchText);
    public bool MarketHasFilter => MarketHasSearch || _marketScope != "all" || _marketSourceFilter != "all";
    public bool IsMarketSkeletonVisible => IsMarketLoading && _marketEntries.Count == 0;
    public bool IsMarketErrorBlocking => HasMarketError && _marketEntries.Count == 0;
    public bool IsMarketEmpty => !IsMarketLoading && !HasMarketError && MarketGroups.Count == 0;
    public bool IsMarketContentVisible => !IsMarketLoading && !IsMarketErrorBlocking && !IsMarketEmpty;
    public string MarketEmptyTitle => MarketHasSearch || _marketScope != "all" || _marketSourceFilter != "all"
        ? "没有匹配的插件"
        : !HasEnabledMarketSource ? "没有启用的插件仓库" : "云端还没有上架插件";
    public string MarketEmptyHint => MarketHasSearch || _marketScope != "all" || _marketSourceFilter != "all"
        ? "换个关键词，或清除筛选后再试。"
        : !HasEnabledMarketSource ? "到“管理仓库”中启用至少一个仓库，或添加新的插件仓库。"
        : "市场只展示云端登记的插件；内置插件不会出现在这里。";

    public PluginsPageModel(PluginsPageBackend backend) : this(backend, new HttpPluginMarketSource(), null) { }

    public PluginsPageModel(PluginsPageBackend backend, IPluginMarketSource market) : this(backend, market, null) { }

    public PluginsPageModel(PluginsPageBackend backend, IPluginMarketSource market, ISettingsStore? settings)
    {
        Backend = backend;
        _market = market;
        _settings = settings;
    }

    private ISettingsStore SettingsStore => _settings ?? Starcloud.App.Services.AppServices.Instance.SettingsStore;

    public async Task RefreshAsync()
    {
        var generation = ++_refreshGeneration;
        IsRefreshing = true;
        try
        {
            var snapshot = await Task.Run(Backend.Scan);
            if (generation != _refreshGeneration) return;
            // 列表没变化时不重建控件树：切回插件页仍会做一次扫描，但不再整页重排。
            var signature = BuildSignature(snapshot);
            if (signature != _refreshSignature || _items.Count == 0)
            {
                _refreshSignature = signature;
                KernelRows.Clear();
                foreach (var row in snapshot.KernelRows) KernelRows.Add(row);
                var expanded = _items.Where(i => i.IsExpanded)
                    .Select(i => i.Row.Id).ToHashSet(StringComparer.Ordinal);
                Rows.Clear();
                foreach (var row in snapshot.Rows) Rows.Add(row);
                _items.Clear();
                _items.AddRange(snapshot.Rows.Select(row => new PluginsPageItem(row) { IsExpanded = expanded.Contains(row.Id) }));
                RebuildGroups();
                NotifyCounts();
                Panels.Clear();
                foreach (var panel in snapshot.Panels) Panels.Add(panel);
                OnPropertyChanged(nameof(HasPanels));
                ShowDisclaimer = snapshot.ShowDisclaimer;
                PlanText = snapshot.PlanText;
                Warnings = string.Join(Environment.NewLine, snapshot.Warnings);
            }
            ApplyInstalledVersions();
            SyncDetail();
            RefreshFailed = false; RefreshError = "";
        }
        catch (Exception ex)
        {
            if (generation != _refreshGeneration) return;
            KernelRows.Clear(); Rows.Clear(); Groups.Clear(); _items.Clear();
            RefreshFailed = true; RefreshError = ex.Message;
            Warnings = $"无法读取插件信息：{ex.Message}";
            NotifyCounts();
        }
        finally
        {
            if (generation == _refreshGeneration)
            {
                IsRefreshing = false;
                OnPropertyChanged(nameof(IsEmpty));
                OnPropertyChanged(nameof(IsFilteredEmpty));
                OnPropertyChanged(nameof(ShowInstalledEmpty));
                OnPropertyChanged(nameof(IsInitialLoading));
                OnPropertyChanged(nameof(IsKernelEmpty));
                OnPropertyChanged(nameof(KernelSummary));
            }
        }
    }

    /// <summary>扫描结果的可见状态指纹；相同则不重建列表，避免每次切页都整页重排。</summary>
    private static string BuildSignature(PluginsPageSnapshot snapshot)
    {
        var sb = new StringBuilder(512);
        foreach (var row in snapshot.KernelRows)
            sb.Append("k:").Append(row.Id).Append('|').Append(row.Name).Append('|').Append(row.Version).Append('|')
              .Append(row.KindText).Append('|').Append(row.Detail).Append('|').Append(row.StateText).Append('\n');
        foreach (var row in snapshot.Rows)
            sb.Append("r:").Append(row.Id).Append('|').Append(row.Name).Append('|').Append(row.Version).Append('|')
              .Append(row.Description).Append('|').Append(row.KindText).Append('|').Append(row.Official).Append('|')
              .Append(row.Trusted).Append('|').Append(row.IsBuiltin).Append('|').Append(row.Selected).Append('|')
              .Append(row.CanToggle).Append('|').Append(row.CanUninstall).Append('|').Append(row.Enabled).Append('|')
              .Append(row.ConfiguredEnabled).Append('|').Append(row.Error).Append('|')
              .Append(row.Installed?.Version).Append('|').Append(row.Installed?.StateText).Append('\n');
        foreach (var panel in snapshot.Panels)
            sb.Append("p:").Append(panel.PluginId).Append('|').Append(panel.Title).Append('|').Append(panel.Error).Append('\n');
        sb.Append("d:").Append(snapshot.ShowDisclaimer).Append('|').Append(snapshot.PlanText).Append('|')
          .Append(string.Join("\n", snapshot.Warnings));
        return sb.ToString();
    }

    /// <summary>打开单个插件详情：复用右侧面板，不新增路由，也不复制列表数据。</summary>
    public void OpenDetail(PluginsPageItem item)
    {
        _detailId = item.Row.Id;
        Detail = new PluginsPageDetail(item);
        OnPropertyChanged(nameof(Detail));
        OnPropertyChanged(nameof(IsDetailOpen));
        OnPropertyChanged(nameof(IsListViewOpen));
    }

    public void CloseDetail()
    {
        if (_detailId is null && Detail is null) return;
        _detailId = null;
        Detail = null;
        OnPropertyChanged(nameof(Detail));
        OnPropertyChanged(nameof(IsDetailOpen));
        OnPropertyChanged(nameof(IsListViewOpen));
    }

    /// <summary>刷新后把详情重新绑定到最新扫描结果；插件被卸载则自动退回列表。</summary>
    private void SyncDetail()
    {
        if (_detailId is null) return;
        var item = _items.FirstOrDefault(i => string.Equals(i.Row.Id, _detailId, StringComparison.Ordinal));
        if (item is null)
        {
            CloseDetail();
            return;
        }
        Detail = new PluginsPageDetail(item);
        OnPropertyChanged(nameof(Detail));
    }

    public async Task OpenMarketAsync()
    {
        CloseDetail();
        IsMarketOpen = true;
        if (!_marketLoaded) await LoadMarketAsync();
    }

    public void CloseMarket() => IsMarketOpen = false;

    /// <summary>显式刷新云端目录；不做定时轮询，也不在页面挂载时预取。</summary>
    public async Task LoadMarketAsync()
    {
        var generation = ++_marketGeneration;
        IsMarketLoading = true;
        _marketHasError = false;
        MarketError = "";
        try
        {
            var sources = await ReadMarketSourcesAsync();
            ApplyMarketSources(sources, rebuildOptions: true);
            var result = await _market.FetchAsync(sources);
            if (generation != _marketGeneration) return;

            var builtinIds = _items.Where(i => i.Row.IsBuiltin)
                .Select(i => i.Row.Id).ToHashSet(StringComparer.Ordinal);
            _marketEntries.Clear();
            foreach (var entry in result.Entries)
            {
                // 市场只展示云端插件；即使云端误登记了内置 id，也不在这里出现。
                if (builtinIds.Contains(entry.Id)) continue;
                _marketEntries.Add(entry);
            }

            if (result.Failures.Count > 0)
            {
                var names = string.Join("、", result.Failures.Select(f => f.SourceName));
                if (result.Sources.Count > 0 && result.Failures.Count >= result.Sources.Count && result.Entries.Count == 0)
                {
                    _marketHasError = true;
                    MarketError = $"所有插件仓库都加载失败：{DescribeFailures(result.Failures)}";
                    Starcloud.App.Ui.Controls.Toast.Show($"插件仓库加载失败：{names}",
                        Starcloud.App.Ui.Controls.ToastKind.Error);
                }
                else
                {
                    // 单源失败不影响其它源，顶部 Toast 汇总失败源名。
                    Starcloud.App.Ui.Controls.Toast.Show($"部分仓库加载失败：{names}",
                        Starcloud.App.Ui.Controls.ToastKind.Error);
                }
            }

            _marketLoaded = true;
            MarketUpdatedText = $"更新于 {DateTime.Now:HH:mm}";
            ApplyInstalledVersions();
            RebuildMarket();
            NotifyMarketCounts();
        }
        catch (Exception ex)
        {
            if (generation != _marketGeneration) return;
            _marketHasError = true;
            MarketError = ex.Message;
            NotifyMarketState();
        }
        finally
        {
            if (generation == _marketGeneration)
            {
                IsMarketLoading = false;
                NotifyMarketState();
            }
        }
    }

    private static string DescribeFailures(IReadOnlyList<MarketSourceFailure> failures) =>
        string.Join("；", failures.Select(f => $"{f.SourceName}：{f.Message}"));

    public async Task<IReadOnlyList<PluginMarketSource>> ReadMarketSourcesAsync()
    {
        try
        {
            var settings = await SettingsStore.ReadAsync();
            return PluginMarketSourceDefaults.Effective(settings.PluginMarketSources)
                .Select(s => s.Clone())
                .ToList();
        }
        catch (Exception ex)
        {
            Starcloud.Core.Services.LauncherLog.Write("plugins", $"读取插件市场仓库配置失败：{ex.Message}");
            return [PluginMarketSourceDefaults.CreateOfficial()];
        }
    }

    /// <summary>保存仓库配置（名称、地址、启用状态）并立即刷新仓库下拉与市场目录。</summary>
    public async Task<bool> SaveMarketSourcesAsync(IReadOnlyList<PluginMarketSource> sources)
    {
        var normalized = PluginMarketSourceDefaults.Effective(sources)
            .Select(s => PluginMarketSourceDefaults.Sanitize(s.Clone()))
            .ToList();
        try
        {
            await SettingsStore.UpdateAsync(settings =>
                settings.PluginMarketSources = normalized.Select(s => s.Clone()).ToList());
        }
        catch (Exception ex)
        {
            Starcloud.App.Ui.Controls.Toast.Show($"保存仓库配置失败：{ex.Message}",
                Starcloud.App.Ui.Controls.ToastKind.Error);
            return false;
        }
        ApplyMarketSources(normalized, rebuildOptions: true);
        _marketLoaded = false;
        Starcloud.App.Ui.Controls.Toast.Show("插件仓库已保存");
        if (IsMarketOpen) await LoadMarketAsync();
        return true;
    }

    private void ApplyMarketSources(IReadOnlyList<PluginMarketSource> sources, bool rebuildOptions)
    {
        _marketSources.Clear();
        _marketSources.AddRange(sources.Select(s => PluginMarketSourceDefaults.Sanitize(s.Clone())));
        if (rebuildOptions) RebuildMarketSourceOptions();
        OnPropertyChanged(nameof(HasEnabledMarketSource));
        OnPropertyChanged(nameof(MarketEmptyTitle));
        OnPropertyChanged(nameof(MarketEmptyHint));
    }

    private void RebuildMarketSourceOptions()
    {
        MarketSourceOptions.Clear();
        MarketSourceOptions.Add(new PluginsMarketSourceOption("all", "全部仓库"));
        foreach (var source in _marketSources.Where(s => s.Enabled).GroupBy(s => s.Id).Select(g => g.First()))
            MarketSourceOptions.Add(new PluginsMarketSourceOption(source.Id, source.Name));
        if (!MarketSourceOptions.Any(o => o.Id == _marketSourceFilter))
            _marketSourceFilter = "all";
        OnPropertyChanged(nameof(SelectedMarketSource));
        OnPropertyChanged(nameof(MarketSourceFilter));
        OnPropertyChanged(nameof(MarketHasFilter));
        OnPropertyChanged(nameof(MarketEmptyTitle));
        OnPropertyChanged(nameof(MarketEmptyHint));
    }

    public void SetScope(string scope)
    {
        if (_scope == scope) return;
        _scope = scope;
        OnPropertyChanged(nameof(IsScopeAll));
        OnPropertyChanged(nameof(IsScopeInstalled));
        OnPropertyChanged(nameof(IsScopeBuiltin));
        OnPropertyChanged(nameof(EmptyTitle));
        OnPropertyChanged(nameof(EmptyHint));
        RebuildGroups();
    }

    public void SetMarketScope(string scope)
    {
        if (_marketScope == scope) return;
        _marketScope = scope;
        OnPropertyChanged(nameof(IsMarketScopeAll));
        OnPropertyChanged(nameof(IsMarketScopeOfficial));
        OnPropertyChanged(nameof(IsMarketScopeCommunity));
        OnPropertyChanged(nameof(MarketHasFilter));
        OnPropertyChanged(nameof(MarketEmptyTitle));
        OnPropertyChanged(nameof(MarketEmptyHint));
        RebuildMarket();
    }

    public void ResetFilters()
    {
        _searchText = "";
        _scope = "all";
        OnPropertyChanged(nameof(SearchText));
        OnPropertyChanged(nameof(IsScopeAll));
        OnPropertyChanged(nameof(IsScopeInstalled));
        OnPropertyChanged(nameof(IsScopeBuiltin));
        OnPropertyChanged(nameof(HasSearch));
        OnPropertyChanged(nameof(EmptyTitle));
        OnPropertyChanged(nameof(EmptyHint));
        RebuildGroups();
    }

    public void ResetMarketFilters()
    {
        _marketSearchText = "";
        _marketScope = "all";
        _marketSourceFilter = "all";
        OnPropertyChanged(nameof(MarketSearchText));
        OnPropertyChanged(nameof(SelectedMarketSource));
        OnPropertyChanged(nameof(MarketSourceFilter));
        OnPropertyChanged(nameof(IsMarketScopeAll));
        OnPropertyChanged(nameof(IsMarketScopeOfficial));
        OnPropertyChanged(nameof(IsMarketScopeCommunity));
        OnPropertyChanged(nameof(MarketHasSearch));
        OnPropertyChanged(nameof(MarketHasFilter));
        OnPropertyChanged(nameof(MarketEmptyTitle));
        OnPropertyChanged(nameof(MarketEmptyHint));
        RebuildMarket();
    }

    /// <summary>“管理”回到插件页并打开同一个已安装插件的详情。</summary>
    public bool RevealInstalled(string id)
    {
        var item = _items.FirstOrDefault(i => !i.Row.IsBuiltin && string.Equals(i.Row.Id, id, StringComparison.Ordinal));
        if (item is null) return false;
        ResetFilters();
        CloseMarket();
        OpenDetail(item);
        return true;
    }

    private void RebuildGroups()
    {
        Groups.Clear();
        var filtered = Filter(_items, _scope, _searchText).ToArray();
        AddGroup("已安装", filtered.Where(i => !i.Row.IsBuiltin));
        AddGroup("内置", filtered.Where(i => i.Row.IsBuiltin));
        OnPropertyChanged(nameof(HasSearch));
        OnPropertyChanged(nameof(EmptyTitle));
        OnPropertyChanged(nameof(EmptyHint));
        OnPropertyChanged(nameof(IsFilteredEmpty));
        OnPropertyChanged(nameof(ShowInstalledEmpty));
    }

    private void RebuildMarket()
    {
        MarketGroups.Clear();
        var query = _marketEntries.AsEnumerable();
        if (_marketScope == "official") query = query.Where(e => e.Official);
        else if (_marketScope == "community") query = query.Where(e => !e.Official);
        if (_marketSourceFilter != "all")
            query = query.Where(e => string.Equals(e.SourceId, _marketSourceFilter, StringComparison.Ordinal));
        if (!string.IsNullOrWhiteSpace(_marketSearchText))
        {
            var term = _marketSearchText.Trim();
            query = query.Where(e =>
                e.Name.Contains(term, StringComparison.CurrentCultureIgnoreCase) ||
                e.Description.Contains(term, StringComparison.CurrentCultureIgnoreCase) ||
                e.Author.Contains(term, StringComparison.CurrentCultureIgnoreCase) ||
                e.Id.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                e.Category.Contains(term, StringComparison.CurrentCultureIgnoreCase));
        }
        var filtered = query.ToArray();
        foreach (var title in MarketGroupOrder)
        {
            var rows = filtered.Where(e => e.CategoryTitle == title).ToArray();
            if (rows.Length > 0) MarketGroups.Add(new PluginsMarketGroup(title, rows));
        }
        OnPropertyChanged(nameof(MarketTotalCount));
        OnPropertyChanged(nameof(MarketOfficialCount));
        OnPropertyChanged(nameof(MarketCommunityCount));
        OnPropertyChanged(nameof(MarketHasSearch));
        OnPropertyChanged(nameof(MarketHasFilter));
        OnPropertyChanged(nameof(MarketEmptyTitle));
        OnPropertyChanged(nameof(MarketEmptyHint));
        OnPropertyChanged(nameof(IsMarketEmpty));
        OnPropertyChanged(nameof(IsMarketContentVisible));
    }

    private void ApplyInstalledVersions()
    {
        if (_marketEntries.Count == 0) return;
        var installed = _items
            .Where(i => !i.Row.IsBuiltin)
            .GroupBy(i => i.Row.Id, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().Row.Version, StringComparer.Ordinal);
        foreach (var entry in _marketEntries)
            entry.SetInstalledVersion(installed.GetValueOrDefault(entry.Id));
    }

    private static IEnumerable<PluginsPageItem> Filter(IEnumerable<PluginsPageItem> items, string scope, string search)
    {
        var query = items;
        if (scope == "installed") query = query.Where(i => !i.Row.IsBuiltin);
        else if (scope == "builtin") query = query.Where(i => i.Row.IsBuiltin);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(i =>
                i.Row.Name.Contains(term, StringComparison.CurrentCultureIgnoreCase) ||
                i.Row.DescriptionText.Contains(term, StringComparison.CurrentCultureIgnoreCase) ||
                i.Row.Id.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                i.Row.KindText.Contains(term, StringComparison.CurrentCultureIgnoreCase));
        }
        return query;
    }

    private void AddGroup(string title, IEnumerable<PluginsPageItem> items)
    {
        var rows = items.ToArray();
        if (rows.Length > 0) Groups.Add(new PluginsPageGroup(title, rows));
    }

    private void NotifyCounts()
    {
        OnPropertyChanged(nameof(TotalCount));
        OnPropertyChanged(nameof(InstalledCount));
        OnPropertyChanged(nameof(BuiltinCount));
        OnPropertyChanged(nameof(IsFilteredEmpty));
        OnPropertyChanged(nameof(ShowInstalledEmpty));
    }

    private void NotifyMarketCounts()
    {
        OnPropertyChanged(nameof(MarketTotalCount));
        OnPropertyChanged(nameof(MarketOfficialCount));
        OnPropertyChanged(nameof(MarketCommunityCount));
        OnPropertyChanged(nameof(MarketStatusText));
        NotifyMarketState();
    }

    private void NotifyMarketState()
    {
        OnPropertyChanged(nameof(HasMarketError));
        OnPropertyChanged(nameof(IsMarketSkeletonVisible));
        OnPropertyChanged(nameof(IsMarketErrorBlocking));
        OnPropertyChanged(nameof(IsMarketEmpty));
        OnPropertyChanged(nameof(IsMarketContentVisible));
        OnPropertyChanged(nameof(MarketEmptyTitle));
        OnPropertyChanged(nameof(MarketEmptyHint));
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

/// <summary>插件页分组：按来源分内置 / 已安装。</summary>
public sealed class PluginsPageGroup(string title, IEnumerable<PluginsPageItem> items)
{
    public string Title { get; } = title;
    public ObservableCollection<PluginsPageItem> Items { get; } = new(items);
    public string CountText => Items.Count.ToString();
}

/// <summary>市场仓库筛选项：all 代表全部仓库，其余对应配置里的某个仓库。</summary>
public sealed record PluginsMarketSourceOption(string Id, string Name);

/// <summary>市场分组：按云端记录的能力类型分组。</summary>
public sealed class PluginsMarketGroup(string title, IEnumerable<PluginsMarketEntry> items)
{
    public string Title { get; } = title;
    public ObservableCollection<PluginsMarketEntry> Items { get; } = new(items);
    public string CountText => Items.Count.ToString();
}

/// <summary>行视图模型：行上只展开/收起详情，插件数据本身保持只读记录。</summary>
public sealed class PluginsPageItem(PluginsPageRow row) : ObservableObject
{
    public PluginsPageRow Row { get; } = row;
    private bool _isExpanded;
    public bool IsExpanded { get => _isExpanded; set { if (SetProperty(ref _isExpanded, value)) OnPropertyChanged(nameof(IsCollapsed)); } }
    public bool IsCollapsed => !IsExpanded;
    public void Toggle() => IsExpanded = !IsExpanded;
}

/// <summary>插件详情页：一个插件一组只读展示数据，动作仍委托回页面后端。</summary>
public sealed class PluginsPageDetail : ObservableObject
{
    private bool _advancedOpen;

    public PluginsPageDetail(PluginsPageItem item)
    {
        Item = item;
        Sections = BuildSections(item.Row);
    }

    public PluginsPageItem Item { get; }
    public PluginsPageRow Row => Item.Row;

    /// <summary>高级信息折叠状态：只影响详情自己的展开动画，不涉及插件运行态。</summary>
    public bool IsAdvancedOpen
    {
        get => _advancedOpen;
        set
        {
            if (SetProperty(ref _advancedOpen, value))
            {
                OnPropertyChanged(nameof(AdvancedMaxHeight));
                OnPropertyChanged(nameof(AdvancedOpacity));
            }
        }
    }

    public double AdvancedMaxHeight => _advancedOpen ? 480 : 0;
    public double AdvancedOpacity => _advancedOpen ? 1 : 0;

    public string Name => Row.Name;
    public string IconGlyph => Row.IconGlyph;
    public string HeaderDescription => Row.DescriptionText;
    public string Description => Row.Description;
    public bool HasDescription => !string.IsNullOrWhiteSpace(Row.Description);
    public string AuthorText => !string.IsNullOrWhiteSpace(Row.AuthorText)
        ? Row.AuthorText
        : Row.IsBuiltin ? "Starcloud 官方" : "未提供";
    public string CategoryText => Row.KindText;
    public string VersionText => Row.Version;
    public string ApiVersionText => string.IsNullOrWhiteSpace(Row.ApiVersionText) ? "—" : Row.ApiVersionText;
    public string SourceText => Row.SourceText;
    public string TrustText => Row.TrustText;
    public string StateText => Row.StateText;
    public string PermissionsText => Row.PermissionsText;
    public string DomainsText => Row.DomainsText;
    public string DependenciesText => Row.DependenciesText;
    public string PlatformsText => Row.PlatformsText;
    public string DirectoryText => string.IsNullOrWhiteSpace(Row.DirectoryText) ? "随应用分发，无独立目录" : Row.DirectoryText;
    public string Id => Row.Id;
    public bool HasError => Row.HasError;
    public string ErrorText => Row.Error ?? "";

    public bool ShowStateChip => !Row.IsBuiltin;
    public bool ShowBuiltinHint => Row.IsBuiltin;
    public bool ShowVerifiedChip => Row.ShowVerifiedChip;
    public bool ShowToggle => Row.ShowToggle;
    public string ToggleText => Row.ToggleChecked ? "停用" : "启用";
    public bool ShowUninstall => Row.CanUninstall;

    public IReadOnlyList<PluginsDetailSection> Sections { get; }

    public string SectionSummary => Sections.Count == 0 ? "没有声明扩展点" : $"{Sections.Count} 组能力";

    private static IReadOnlyList<PluginsDetailSection> BuildSections(PluginsPageRow row)
    {
        var sections = new List<PluginsDetailSection>();
        if (row.Candidate?.CodeManifest?.Contributes is { } c)
        {
            Add(sections, "界面面板", c.Panels.Select(p => new PluginsDetailEntry(
                string.IsNullOrWhiteSpace(p.Title) ? p.Id : p.Title,
                string.IsNullOrWhiteSpace(p.View) ? p.Id : p.View)));
            Add(sections, "导航入口", c.NavItems.Select(n => new PluginsDetailEntry(
                string.IsNullOrWhiteSpace(n.Title) ? n.Id : n.Title,
                string.IsNullOrWhiteSpace(n.View) ? n.Icon : $"{n.View} · {n.Icon}")));
            Add(sections, "页面挂载", c.Slots.Select(s => new PluginsDetailEntry(
                s.Point, string.IsNullOrWhiteSpace(s.View) ? "声明式视图" : s.View)));
            Add(sections, "版本页区块", c.VersionSections.Select(v => new PluginsDetailEntry(
                string.IsNullOrWhiteSpace(v.Title) ? v.Id : v.Title,
                string.IsNullOrWhiteSpace(v.View) ? v.Id : v.View)));
            Add(sections, "首页卡片", c.HomeCards.Select(v => new PluginsDetailEntry(
                string.IsNullOrWhiteSpace(v.Title) ? v.Id : v.Title,
                string.IsNullOrWhiteSpace(v.View) ? v.Id : v.View)));
            Add(sections, "右键菜单", c.ContextMenu.Select(m => new PluginsDetailEntry(
                string.IsNullOrWhiteSpace(m.Title) ? m.Action : m.Title,
                $"{m.Point} · {m.Action}")));
            if (c.Settings is { } settings)
                sections.Add(new PluginsDetailSection("设置页", [new PluginsDetailEntry("插件设置", settings.Schema)]));
        }

        if (row.Candidate?.PortableManifest is { } portable)
        {
            Add(sections, "界面入口", portable.Entries.Select(e => new PluginsDetailEntry(
                string.IsNullOrWhiteSpace(e.Title) ? e.Id : e.Title,
                $"{e.Type} · {e.Widgets.Count} 个组件")));
        }

        if (!string.IsNullOrWhiteSpace(row.DomainsText) && row.DomainsText != "—")
        {
            Add(sections, "注册领域", row.DomainsText
                .Split('、', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(d => new PluginsDetailEntry(d, "内核领域契约")));
        }
        return sections;
    }

    private static void Add(List<PluginsDetailSection> sections, string title, IEnumerable<PluginsDetailEntry> entries)
    {
        var items = entries.ToArray();
        if (items.Length > 0) sections.Add(new PluginsDetailSection(title, items));
    }
}

public sealed record PluginsDetailEntry(string Title, string Subtitle)
{
    public bool HasSubtitle => !string.IsNullOrWhiteSpace(Subtitle);
}

public sealed record PluginsDetailSection(string Title, IReadOnlyList<PluginsDetailEntry> Items)
{
    public string CountText => Items.Count.ToString();
}
