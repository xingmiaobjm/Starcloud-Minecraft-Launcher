using System.Globalization;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Starcloud.App.Services;
using Starcloud.App.Services.Contracts;
using Starcloud.Core.Services;

namespace Starcloud.App.ViewModels;

/// <summary>UI-thread state shared by Home, Versions and the download completion callback.</summary>
public sealed class LauncherViewModel : ObservableObject
{
    private readonly ISettingsStore _settingsStore;
    private readonly IVersionSnapshotService _snapshots;
    private readonly IVersionManagementService _versionManagement;
    private readonly ILaunchCoordinator _launch;
    private readonly IAppInitialization _appInitialization;
    private readonly IAccountAvatarService _avatars;
    private Task? _initialization;
    private Task? _refresh;
    private bool _restoring;
    private bool _isRefreshing;
    private bool _isLaunching;
    private bool _isWorking;
    private bool _initialized;
    private string _directory = "";
    private string _searchText = "";
    private string _category = "全部";
    private string _homeMode = "installed";
    private string _accountMode = "microsoft";
    private string? _errorText;
    private string? _statusText;
    private double? _launchPercent;
    private LocalVersionItem? _selectedVersion;
    private LocalVersionItem? _pendingDeletion;
    private StoredAccount? _selectedAccount;
    private Bitmap? _accountHead;
    private int _headRevision;
    private string? _activeLaunchId;
    private bool _activeLaunchExited;
    private CancellationTokenSource? _selectionSave;
    private CancellationTokenSource? _launchCancellation;
    private IReadOnlyList<StoredAccount> _accounts = [];
    private IReadOnlyList<LocalVersionItem> _installed = [];
    private IReadOnlyList<LocalVersionItem> _homeVersions = [];
    private IReadOnlyList<LocalVersionItem> _filteredVersions = [];
    private IReadOnlyList<string> _knownDirectories = [];
    private IReadOnlyList<string> _categories = ["全部", "未分类"];
    private IReadOnlyList<StoredAccount> _modeAccounts = [];

    internal LauncherViewModel(
        ISettingsStore settingsStore, IVersionSnapshotService snapshots,
        IVersionManagementService versionManagement, ILaunchCoordinator launch,
        IAppInitialization appInitialization, IAccountAvatarService avatars)
    {
        _settingsStore = settingsStore;
        _snapshots = snapshots;
        _versionManagement = versionManagement;
        _launch = launch;
        _appInitialization = appInitialization;
        _avatars = avatars;
        RefreshCommand = new AsyncRelayCommand(RefreshAsync, () => !IsBusy);
        LaunchCommand = new AsyncRelayCommand(LaunchAsync, () => CanLaunch);
        CancelLaunchCommand = new RelayCommand(() => _launchCancellation?.Cancel(), () => IsLaunching);
        ConfirmDeleteCommand = new AsyncRelayCommand(ConfirmDeleteAsync, () => PendingDeletion is not null && !IsBusy);
        CancelDeleteCommand = new RelayCommand(() => PendingDeletion = null, () => !IsWorking);
        DismissErrorCommand = new RelayCommand(() => ErrorText = null);
        _launch.GameExited += (item, code, log) => Dispatcher.UIThread.Post(async () =>
        {
            if (IsLaunching && item.Id == _activeLaunchId) _activeLaunchExited = true;
            // 启动结果统一走左上角提示条，不再占用启动按钮下方的状态区。
            if (code == 0)
                Starcloud.App.Views.Controls.Toast.Show($"{item.Id} 已退出游戏。");
            else
                ReportError($"{item.Id} 的游戏进程已退出（代码 {code}）。日志：{log}");
            await RefreshCardHistoryAsync(item.RootDirectory);
        });
    }

    public IAsyncRelayCommand RefreshCommand { get; }
    public IAsyncRelayCommand LaunchCommand { get; }
    public IRelayCommand CancelLaunchCommand { get; }
    public IAsyncRelayCommand ConfirmDeleteCommand { get; }
    public IRelayCommand CancelDeleteCommand { get; }
    public IRelayCommand DismissErrorCommand { get; }

    /// <summary>Shell destinations: download (optional context "import"), accounts, version-detail (instance id).</summary>
    public event Action<string, string?>? NavigationRequested;
    public void RequestNavigation(string destination, string? context = null)
    {
        if (NavigationRequested is { } navigate) navigate(destination, context);
        else ErrorText = destination switch
        {
            "accounts" => "账户管理尚未连接到当前窗口，请先在账户页面添加或登录真实账户。",
            "version-detail" => "版本详情尚未连接到当前窗口，可通过右键菜单打开版本目录。",
            _ => "下载页面尚未连接到当前窗口，请使用左侧导航打开下载页。",
        };
    }

    public bool IsInitialized { get => _initialized; private set { if (SetProperty(ref _initialized, value)) NotifyBusy(); } }
    public bool IsRefreshing { get => _isRefreshing; private set { if (SetProperty(ref _isRefreshing, value)) NotifyBusy(); } }
    public bool IsLaunching { get => _isLaunching; private set { if (SetProperty(ref _isLaunching, value)) NotifyBusy(); } }
    public bool IsWorking { get => _isWorking; private set { if (SetProperty(ref _isWorking, value)) NotifyBusy(); } }
    public bool IsBusy => IsRefreshing || IsLaunching || IsWorking;
    public bool CanEdit => IsInitialized && !IsBusy;
    public bool CanLaunch => CanEdit && SelectedVersion is not null && SelectedAccount is not null;
    public string Directory => _directory;
    public IReadOnlyList<string> KnownDirectories => _knownDirectories;
    public IReadOnlyList<string> Categories => _categories;
    public IReadOnlyList<LocalVersionItem> InstalledVersions => _installed;
    public IReadOnlyList<LocalVersionItem> FavoriteCardVersions => _installed.Where(i => i.Favorite)
        .OrderByDescending(i => i.Pinned).ThenBy(i => i.Id, StringComparer.CurrentCultureIgnoreCase).ToArray();
    public IReadOnlyList<LocalVersionItem> RecentCardVersions => _installed.Where(i => i.LastPlayedAt is not null)
        .OrderByDescending(i => i.LastPlayedAt).ToArray();
    public IReadOnlyList<LocalVersionItem> MostPlayedCardVersions => _installed.Where(i => i.PlaySeconds > 0)
        .OrderByDescending(i => i.PlaySeconds).ToArray();
    public IReadOnlyList<LocalVersionItem> HomeVersions => _homeVersions;
    public IReadOnlyList<LocalVersionItem> FilteredVersions => _filteredVersions;
    public IReadOnlyList<StoredAccount> ModeAccounts => _modeAccounts;
    public bool HasMultipleAccounts => ModeAccounts.Count > 1;
    public bool HasAccount => SelectedAccount is not null;
    public string AccountName => SelectedAccount?.Username ?? "尚未添加账户";
    public string AccountInitial => SelectedAccount is { Username.Length: > 0 } account ? account.Username[..1].ToUpperInvariant() : "?";
    public string AccountHint => HasAccount ? "" : _accountMode == "offline" ? "添加离线账户后即可开始单人游戏" : "登录账户后开始游戏";
    public Bitmap? AccountHead { get => _accountHead; private set { if (SetProperty(ref _accountHead, value)) OnPropertyChanged(nameof(HasAccountHead)); } }
    public bool HasAccountHead => AccountHead is not null;
    public string HomeTitle => _homeMode switch { "favorites" => "收藏版本", "pinned" => "置顶版本", _ => "已安装版本" };
    public string HomeCountText => $"({HomeVersions.Count})";
    public string LaunchVersionText => SelectedVersion?.Id ?? "请选择一个版本";
    public string LaunchTitle => IsLaunching ? "准备启动…" : "启动游戏";
    public bool HomeIsEmpty => IsInitialized && !IsRefreshing && HomeVersions.Count == 0;
    public bool VersionsIsEmpty => IsInitialized && !IsRefreshing && FilteredVersions.Count == 0;
    public string HomeEmptyTitle => _installed.Count == 0 ? "还没有已安装的版本" : $"还没有{(_homeMode == "pinned" ? "置顶" : "收藏")}版本";
    public string VersionsEmptyTitle => _installed.Count == 0 ? "还没有已安装的版本" : "没有匹配的版本";
    public string VersionsEmptyHint => _installed.Count == 0
        ? "选择游戏目录，或前往下载页安装 Minecraft。"
        : "试试调整搜索内容或分类筛选。";
    public string? ErrorText { get => _errorText; private set { if (SetProperty(ref _errorText, value)) OnPropertyChanged(nameof(HasError)); } }
    public bool HasError => !string.IsNullOrEmpty(ErrorText);
    public string? StatusText
    {
        get => _statusText;
        private set
        {
            if (!SetProperty(ref _statusText, value)) return;
            OnPropertyChanged(nameof(HasStatus));
            LaunchPercent = TryParsePercent(value);
        }
    }
    public bool HasStatus => !string.IsNullOrEmpty(StatusText);
    /// <summary>启动卡进度条的真实百分比（取自启动协调器回报的进度文案）；null = 当前阶段没有总体百分比，进度条保持不确定态。</summary>
    public double? LaunchPercent
    {
        get => _launchPercent;
        private set
        {
            if (!SetProperty(ref _launchPercent, value)) return;
            OnPropertyChanged(nameof(HasLaunchPercent));
            OnPropertyChanged(nameof(LaunchProgressValue));
            OnPropertyChanged(nameof(LaunchProgressText));
        }
    }
    public bool HasLaunchPercent => _launchPercent is not null;
    public double LaunchProgressValue => _launchPercent ?? 0;
    public string LaunchProgressText => _launchPercent is { } percent ? $"{percent:0}%" : "进行中";
    public string AccountModeLabel => _accountMode switch { "external" => "外置登录", "offline" => "离线登录", _ => "正版登录" };

    public string SearchText
    {
        get => _searchText;
        set { if (SetProperty(ref _searchText, value ?? "")) ApplyFilters(); }
    }
    public string SelectedCategory
    {
        get => _category;
        set { if (value is not null && SetProperty(ref _category, value)) ApplyFilters(); }
    }
    public int AccountModeIndex
    {
        get => _accountMode switch { "external" => 1, "offline" => 2, _ => 0 };
        set
        {
            if (value is < 0 or > 2) return;
            var mode = value switch { 1 => "external", 2 => "offline", _ => "microsoft" };
            if (_accountMode == mode) return;
            _accountMode = mode;
            OnPropertyChanged();
            RebuildAccountSelection();
            if (!_restoring && IsInitialized) _ = PersistAccountAsync();
        }
    }
    public StoredAccount? SelectedAccount
    {
        get => _selectedAccount;
        set
        {
            if (!SetProperty(ref _selectedAccount, value)) return;
            NotifyAccount();
            _ = LoadAccountHeadAsync(value);
            if (!_restoring && IsInitialized && value is not null) _ = PersistAccountAsync();
        }
    }
    public LocalVersionItem? SelectedVersion
    {
        get => _selectedVersion;
        set
        {
            if (value is null || !SetProperty(ref _selectedVersion, value)) return;
            NotifySelection();
            if (!_restoring) _ = PersistSelectionAsync(value);
        }
    }
    public LocalVersionItem? HomeSelection
    {
        get => _selectedVersion is { } selected && HomeVersions.Contains(selected) ? selected : null;
        set { if (value is not null) SelectedVersion = value; }
    }
    public LocalVersionItem? VersionsSelection
    {
        get => _selectedVersion is { } selected && FilteredVersions.Contains(selected) ? selected : null;
        set { if (value is not null) SelectedVersion = value; }
    }
    public LocalVersionItem? PendingDeletion
    {
        get => _pendingDeletion;
        private set
        {
            if (!SetProperty(ref _pendingDeletion, value)) return;
            OnPropertyChanged(nameof(HasPendingDeletion));
            OnPropertyChanged(nameof(DeletionDescription));
            ConfirmDeleteCommand.NotifyCanExecuteChanged();
        }
    }
    public bool HasPendingDeletion => PendingDeletion is not null;
    public string DeletionDescription => PendingDeletion is not { } item ? "" :
        $"将永久删除「{item.Id}」的版本目录{(item.Isolated ? "，包括该实例的存档、模组和配置" : "，共享目录内的存档和模组保留")}。此操作无法撤销。{Environment.NewLine}{Environment.NewLine}{item.VersionDirectory}";
    public void RequestDelete(LocalVersionItem item) { if (!IsBusy) PendingDeletion = item; }
    public void ReportError(string message)
    {
        ErrorText = message;
        Starcloud.App.Views.Controls.Toast.Show(message, Starcloud.App.Views.Controls.ToastKind.Error);
    }

    public Task InitializeAsync() => _initialization ??= RefreshAsync();
    public Task RefreshAsync() => _refresh is { IsCompleted: false } running ? running : _refresh = RefreshCoreAsync();

    private async Task RefreshCoreAsync()
    {
        IsRefreshing = true;
        ErrorText = null;
        try
        {
            _appInitialization.RetryInitialization();
            var snapshot = await _snapshots.GetAsync();
            _restoring = true;
            try
            {
                var selectedId = _selectedVersion?.Id ?? snapshot.LastVersion;
                _directory = snapshot.Directory;
                _knownDirectories = snapshot.Directories;
                _installed = snapshot.Versions;
                _accounts = snapshot.Accounts;
                _homeMode = snapshot.HomeMode;
                _accountMode = snapshot.AccountMode;
                _categories = new[] { "全部", "未分类" }.Concat(_installed.Where(i => i.HasCategory).Select(i => i.Category!)
                    .Distinct().OrderBy(c => c, StringComparer.CurrentCultureIgnoreCase)).ToArray();
                if (!_categories.Contains(_category)) _category = "全部";
                _selectedVersion = _installed.FirstOrDefault(i => i.Id == selectedId) ?? _installed.FirstOrDefault();
                OnPropertyChanged(nameof(Directory));
                OnPropertyChanged(nameof(KnownDirectories));
                OnPropertyChanged(nameof(InstalledVersions));
                OnPropertyChanged(nameof(Categories));
                OnPropertyChanged(nameof(SelectedCategory));
                OnPropertyChanged(nameof(HomeTitle));
                OnPropertyChanged(nameof(AccountModeIndex));
                RebuildAccountSelection();
                ApplyFilters();
                NotifySelection();
            }
            finally { _restoring = false; }
            IsInitialized = true;
            if (snapshot.Warning is not null) ErrorText = snapshot.Warning;
        }
        catch (Exception ex) { ErrorText = $"读取启动器数据失败：{ex.Message}"; }
        finally { IsRefreshing = false; NotifyEmpty(); }
    }

    public async Task ChangeDirectoryAsync(string path)
    {
        if (IsBusy || !IsInitialized || PlatformInfo.PathComparer.Equals(path, Directory)) return;
        IsWorking = true;
        try { await _settingsStore.ChangeDirectoryAsync(path); await RefreshAsync(); }
        catch (Exception ex) { ErrorText = $"切换游戏目录失败：{ex.Message}"; }
        finally { IsWorking = false; }
    }

    public async Task SetHomeModeAsync(string mode)
    {
        if (IsBusy || mode is not ("installed" or "favorites" or "pinned")) return;
        try
        {
            await _settingsStore.SetHomeModeAsync(mode);
            _homeMode = mode;
            OnPropertyChanged(nameof(HomeTitle));
            ApplyFilters();
        }
        catch (Exception ex) { ErrorText = $"保存首页显示方式失败：{ex.Message}"; }
    }

    /// <summary>
    /// 首页在置顶/收藏切换前播放旧列表的离场动画；由已挂载的 HomePage 注册。
    /// </summary>
    public Func<Task>? FlagTransitionOut { get; set; }

    /// <summary>置顶/收藏已写入并完成重排：页面可播放入场动画。</summary>
    public event Action? FlagTransitionIn;

    private readonly SemaphoreSlim _flagGate = new(1, 1);

    public async Task ToggleFlagAsync(LocalVersionItem item, bool favorite)
    {
        if (IsBusy) return;
        await _flagGate.WaitAsync();
        var exited = false;
        try
        {
            // 先让页面把旧顺序羽化掉，再改数据；这样用户看到的是"旧列表消失 → 新顺序出现"。
            if (FlagTransitionOut is { } exit)
            {
                await exit();
                exited = true;
            }
            await _versionManagement.SetFlagAsync(item, favorite);
            ApplyFlag(item.Id, favorite);
        }
        catch (Exception ex) { ErrorText = $"保存版本标记失败：{ex.Message}"; }
        finally
        {
            if (exited) FlagTransitionIn?.Invoke();
            _flagGate.Release();
        }
    }

    /// <summary>只替换受影响版本的标记并重排，不重新扫描磁盘（避免整页闪烁）。</summary>
    private void ApplyFlag(string id, bool favorite)
    {
        var index = -1;
        for (var i = 0; i < _installed.Count; i++)
        {
            if (string.Equals(_installed[i].Id, id, StringComparison.Ordinal)) { index = i; break; }
        }
        if (index < 0) return;

        var current = _installed[index];
        var updated = favorite
            ? current with { Favorite = !current.Favorite }
            : current with { Pinned = !current.Pinned };
        var list = _installed.ToArray();
        list[index] = updated;
        _installed = list;
        if (_selectedVersion?.Id == updated.Id) _selectedVersion = updated;
        ApplyFilters();
        NotifySelection();
    }

    public Task LaunchVersionAsync(LocalVersionItem item)
    {
        if (IsBusy) return Task.CompletedTask;
        SelectedVersion = item;
        if (SelectedAccount is null)
        {
            ReportError("当前登录方式没有可用账户，请先在首页选择已有账户，或到账户页添加账户。");
            return Task.CompletedTask;
        }
        return LaunchAsync();
    }

    private async Task LaunchAsync()
    {
        if (!CanLaunch || SelectedVersion is not { } item) return;
        IsLaunching = true;
        _activeLaunchId = item.Id;
        _activeLaunchExited = false;
        ErrorText = null;
        StatusText = "正在准备启动…";
        _launchCancellation = new CancellationTokenSource();
        var mode = _accountMode;
        var uuid = SelectedAccount?.Uuid;
        try
        {
            var progress = new Progress<string>(message => { if (IsLaunching && !_activeLaunchExited) StatusText = message; });
            var session = await _launch.LaunchAsync(
                item, mode, uuid, progress, _launchCancellation.Token);
            // A process can fail before the launch task returns. Do not overwrite its exit error.
            if (!session.HasExited && !_activeLaunchExited)
                Starcloud.App.Views.Controls.Toast.Show($"{item.Id} 游戏进程已启动（PID {session.Pid}）。");
            await RefreshCardHistoryAsync(item.RootDirectory);
        }
        catch (OperationCanceledException)
        {
            Starcloud.App.Views.Controls.Toast.Show("已取消启动。");
        }
        catch (AccountLoginRequiredException ex)
        {
            StatusText = null;
            ReportError(ex.Message + "。请到账户页重新登录。");
        }
        catch (Exception ex)
        {
            StatusText = null;
            ReportError($"启动失败：{ex.Message}");
        }
        finally
        {
            _launchCancellation.Dispose();
            _launchCancellation = null;
            // 启动结束（成功/取消/失败）后卡片回到正常状态，进度文案与百分比一并清空。
            StatusText = null;
            IsLaunching = false;
        }
    }

    /// <summary>从进度文案尾部解析真实百分比（如「正在补全游戏文件… 42%」）；没有百分比返回 null。</summary>
    private static double? TryParsePercent(string? message)
    {
        if (string.IsNullOrEmpty(message)) return null;
        var end = message.LastIndexOf('%');
        if (end <= 0) return null;
        var start = end - 1;
        while (start >= 0 && (char.IsDigit(message[start]) || message[start] == '.')) start--;
        return double.TryParse(message.AsSpan(start + 1, end - start - 1),
            NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && value is >= 0 and <= 100
            ? value
            : null;
    }

    private async Task RefreshCardHistoryAsync(string root)
    {
        try
        {
            var snapshot = await _snapshots.GetAsync();
            if (!PlatformInfo.PathComparer.Equals(root, _directory)
                || !PlatformInfo.PathComparer.Equals(snapshot.Directory, _directory)) return;
            var selectedId = _selectedVersion?.Id;
            _installed = snapshot.Versions;
            _selectedVersion = _installed.FirstOrDefault(i => i.Id == selectedId);
            OnPropertyChanged(nameof(InstalledVersions));
            ApplyFilters();
            NotifySelection();
        }
        catch (Exception ex) { LauncherLog.Write("history", $"首页游玩记录刷新失败：{ex.Message}"); }
    }

    private async Task ConfirmDeleteAsync()
    {
        if (PendingDeletion is not { } item || IsBusy) return;
        IsWorking = true;
        try { await _versionManagement.DeleteAsync(item); PendingDeletion = null; await RefreshAsync(); }
        catch (Exception ex) { PendingDeletion = null; ErrorText = $"删除版本失败：{ex.Message}"; }
        finally { IsWorking = false; }
    }

    private void ApplyFilters()
    {
        IEnumerable<LocalVersionItem> home = _installed;
        if (_homeMode == "favorites") home = home.Where(i => i.Favorite);
        if (_homeMode == "pinned") home = home.Where(i => i.Pinned);
        _homeVersions = home.OrderByDescending(i => i.Pinned).ThenByDescending(i => i.Favorite)
            .ThenByDescending(i => string.Equals(i.Id, _settingsStore.Current.LastVersion, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(i => i.Id, StringComparer.OrdinalIgnoreCase).ToArray();
        IEnumerable<LocalVersionItem> filtered = _installed;
        var search = SearchText.Trim();
        if (search.Length > 0) filtered = filtered.Where(i => i.SearchKey.Contains(search, StringComparison.CurrentCultureIgnoreCase));
        if (_category == "未分类") filtered = filtered.Where(i => !i.HasCategory);
        else if (_category != "全部") filtered = filtered.Where(i => i.Category == _category);
        // WinUI VersionsPage preserves the manifest scan order through search/category filters.
        _filteredVersions = filtered.ToArray();
        OnPropertyChanged(nameof(HomeVersions));
        OnPropertyChanged(nameof(FavoriteCardVersions));
        OnPropertyChanged(nameof(RecentCardVersions));
        OnPropertyChanged(nameof(MostPlayedCardVersions));
        OnPropertyChanged(nameof(FilteredVersions));
        OnPropertyChanged(nameof(HomeCountText));
        OnPropertyChanged(nameof(HomeSelection));
        OnPropertyChanged(nameof(VersionsSelection));
        NotifyEmpty();
    }

    private void RebuildAccountSelection()
    {
        _modeAccounts = _accounts.Where(a => a.Type == _accountMode).ToArray();
        OnPropertyChanged(nameof(ModeAccounts));
        OnPropertyChanged(nameof(HasMultipleAccounts));
        var current = _modeAccounts.FirstOrDefault(a => a.Uuid == _selectedAccount?.Uuid)
            ?? _modeAccounts.FirstOrDefault(a => a.IsDefault) ?? _modeAccounts.FirstOrDefault();
        var restoring = _restoring;
        _restoring = true;
        try { SelectedAccount = current; NotifyAccount(); }
        finally { _restoring = restoring; }
    }

    private async Task PersistAccountAsync()
    {
        var mode = _accountMode;
        var uuid = _selectedAccount?.Uuid;
        try { await _settingsStore.SelectAccountAsync(mode, uuid); }
        catch (Exception ex) { ErrorText = $"保存账户选择失败：{ex.Message}"; }
    }

    private async Task PersistSelectionAsync(LocalVersionItem item)
    {
        _selectionSave?.Cancel();
        var cancellation = _selectionSave = new CancellationTokenSource();
        try
        {
            await Task.Delay(250, cancellation.Token);
            await _settingsStore.SaveSelectionAsync(item.RootDirectory, item.Id);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { ErrorText = $"保存版本选择失败：{ex.Message}"; }
        finally { if (ReferenceEquals(_selectionSave, cancellation)) _selectionSave = null; cancellation.Dispose(); }
    }

    private async Task LoadAccountHeadAsync(StoredAccount? account)
    {
        var revision = ++_headRevision;
        AccountHead = null;
        try
        {
            var bytes = await _avatars.ReadHeadAsync(account);
            if (revision != _headRevision || bytes is null) return;
            using var stream = new MemoryStream(bytes);
            AccountHead = new Bitmap(stream);
        }
        catch (Exception ex) { LauncherLog.Write("skin", $"账户头像读取失败：{ex.Message}"); }
    }

    private void NotifyAccount()
    {
        OnPropertyChanged(nameof(AccountName)); OnPropertyChanged(nameof(AccountInitial));
        OnPropertyChanged(nameof(HasAccount)); OnPropertyChanged(nameof(AccountHint));
        OnPropertyChanged(nameof(AccountModeLabel));
        OnPropertyChanged(nameof(CanLaunch)); LaunchCommand.NotifyCanExecuteChanged();
    }
    private void NotifySelection()
    {
        OnPropertyChanged(nameof(SelectedVersion)); OnPropertyChanged(nameof(HomeSelection));
        OnPropertyChanged(nameof(VersionsSelection)); OnPropertyChanged(nameof(LaunchVersionText));
        OnPropertyChanged(nameof(CanLaunch)); LaunchCommand.NotifyCanExecuteChanged();
    }
    private void NotifyEmpty()
    {
        OnPropertyChanged(nameof(HomeIsEmpty)); OnPropertyChanged(nameof(VersionsIsEmpty));
        OnPropertyChanged(nameof(HomeEmptyTitle)); OnPropertyChanged(nameof(VersionsEmptyTitle)); OnPropertyChanged(nameof(VersionsEmptyHint));
    }
    private void NotifyBusy()
    {
        OnPropertyChanged(nameof(IsBusy)); OnPropertyChanged(nameof(CanEdit)); OnPropertyChanged(nameof(CanLaunch));
        OnPropertyChanged(nameof(LaunchTitle));
        RefreshCommand.NotifyCanExecuteChanged(); LaunchCommand.NotifyCanExecuteChanged();
        CancelLaunchCommand.NotifyCanExecuteChanged(); ConfirmDeleteCommand.NotifyCanExecuteChanged(); CancelDeleteCommand.NotifyCanExecuteChanged();
    }
}
