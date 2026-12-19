using System.ComponentModel;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Starcloud.App.Services;
using Starcloud.App.Services.Contracts;
using Starcloud.Core.Services;

namespace Starcloud.App.ViewModels;

public sealed class SavesLibraryViewModel : ObservableObject
{
    private readonly ISavesLibraryServices _services;
    private IReadOnlyList<SavesLibraryRow> _rows = [];
    private IReadOnlyList<SavesLibraryRow> _filtered = [];
    private IReadOnlyList<SavesLibraryFilter> _filters = [new(null, "全部"), new("", "共享")];
    private SavesLibraryFilter? _filter;
    private SavesLibraryRow? _selected;
    private bool _working, _refreshing, _loaded, _attached, _refreshAgain, _launching;
    private string _search = "";
    private string? _error, _status;

    public SavesLibraryViewModel() : this(new AppSavesLibraryServices(AppServices.Instance)) { }
    public SavesLibraryViewModel(ISavesLibraryServices services)
    {
        _services = services;
        _filter = _filters[0];
        RefreshCommand = new AsyncRelayCommand(RefreshAsync, () => !IsBusy);
        LaunchCommand = new AsyncRelayCommand(LaunchSelectedAsync, () => CanAct);
        DismissErrorCommand = new RelayCommand(() => ErrorText = null);
        DismissStatusCommand = new RelayCommand(() => StatusText = null);
    }

    public IAsyncRelayCommand RefreshCommand { get; }
    public IAsyncRelayCommand LaunchCommand { get; }
    public IRelayCommand DismissErrorCommand { get; }
    public IRelayCommand DismissStatusCommand { get; }
    public IReadOnlyList<SavesLibraryRow> FilteredSaves => _filtered;
    public IReadOnlyList<SavesLibraryFilter> VersionFilters => _filters;
    public SavesLibraryFilter? SelectedFilter
    {
        get => _filter;
        set { if (SetProperty(ref _filter, value)) ApplyFilter(); }
    }
    public SavesLibraryRow? SelectedSave
    {
        get => _selected;
        set { if (SetProperty(ref _selected, value)) NotifyActions(); }
    }
    public string SearchText
    {
        get => _search;
        set { if (SetProperty(ref _search, value ?? "")) ApplyFilter(); }
    }
    public string? ErrorText
    {
        get => _error;
        private set { if (SetProperty(ref _error, value)) OnPropertyChanged(nameof(HasError)); }
    }
    public string? StatusText
    {
        get => _status;
        private set { if (SetProperty(ref _status, value)) OnPropertyChanged(nameof(HasStatus)); }
    }
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorText);
    public bool HasStatus => !string.IsNullOrWhiteSpace(StatusText);
    public bool IsBusy => _working || _refreshing || LauncherUi.State.IsBusy;
    public bool CanEdit => _loaded && !IsBusy;
    public bool CanAct => CanEdit && SelectedSave is not null;
    public bool IsEmpty => _filtered.Count == 0;
    public string EmptyTitle => _refreshing ? "正在读取存档…" : !_loaded && HasError ? "无法读取存档"
        : _rows.Count == 0 ? "暂无存档" : "没有匹配的存档";
    public string EmptyHint => _refreshing ? "" : !_loaded && HasError ? "请检查游戏目录后刷新"
        : _rows.Count == 0 ? "启动游戏创建世界后，可在此进行备份与管理" : "试试换个关键词或版本筛选";

    public void Attach()
    {
        if (_attached) return;
        _attached = true;
        LauncherUi.State.PropertyChanged += StateChanged;
        _services.Settings.Changed += SettingsChanged;
    }
    public void Detach()
    {
        if (!_attached) return;
        _attached = false;
        LauncherUi.State.PropertyChanged -= StateChanged;
        _services.Settings.Changed -= SettingsChanged;
    }
    private void SettingsChanged() => Dispatcher.UIThread.Post(() => _ = RefreshAsync());
    private void StateChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(LauncherViewModel.Directory) or nameof(LauncherViewModel.InstalledVersions))
            _ = RefreshAsync();
        if (_launching && e.PropertyName == nameof(LauncherViewModel.StatusText)) StatusText = LauncherUi.State.StatusText;
        if (_launching && e.PropertyName == nameof(LauncherViewModel.ErrorText)) ErrorText = LauncherUi.State.ErrorText;
        if (e.PropertyName == nameof(LauncherViewModel.IsBusy))
        {
            NotifyActions();
            if (!IsBusy && _refreshAgain) _ = RefreshAsync();
        }
    }

    public async Task RefreshAsync()
    {
        if (_refreshing || _working || LauncherUi.State.IsBusy) { _refreshAgain = true; return; }
        _refreshing = true; NotifyActions();
        try
        {
            await _services.RefreshLauncher();
            do
            {
                _refreshAgain = false;
                var settings = _services.Settings.Current;
                var selected = SelectedSave?.Info;
                var snapshot = await Task.Run(() => _services.Operations().Scan(settings));
                if (!PlatformInfo.PathComparer.Equals(snapshot.Root, Path.GetFullPath(_services.Settings.Current.DotMinecraft)))
                { _refreshAgain = true; continue; }
                var rows = await Task.Run(() => snapshot.Saves.Select(s => new SavesLibraryRow(s)).ToArray());
                var previous = _rows;
                _rows = rows; _loaded = true;
                var key = _filter?.VersionId;
                _filters = new[] { new SavesLibraryFilter(null, "全部"), new SavesLibraryFilter("", "共享") }
                    .Concat(snapshot.VersionIds.Select(id => new SavesLibraryFilter(id, id))).ToArray();
                _filter = _filters.FirstOrDefault(f => f.VersionId == key) ?? _filters[0];
                OnPropertyChanged(nameof(VersionFilters)); OnPropertyChanged(nameof(SelectedFilter));
                ApplyFilter();
                SelectedSave = _filtered.FirstOrDefault(r => selected is not null && r.Info.FolderName == selected.FolderName
                    && PlatformInfo.PathComparer.Equals(r.Info.GameRoot, selected.GameRoot));
                foreach (var old in previous) old.Dispose();
                ErrorText = null;
            } while (_refreshAgain);
        }
        catch (Exception ex)
        {
            var previous = _rows; _rows = []; _loaded = false; ApplyFilter();
            foreach (var old in previous) old.Dispose();
            ErrorText = $"读取存档失败：{ex.Message}";
        }
        finally { _refreshing = false; NotifyActions(); }
    }

    public static IReadOnlyList<SaveInfo> Filter(IEnumerable<SaveInfo> saves, string? search, string? versionId)
    {
        var query = search?.Trim() ?? "";
        return saves.Where(s => (versionId is null || s.VersionId == versionId)
            && (query.Length == 0 || $"{s.LevelName} {s.FolderName} {s.VersionId} {(s.Isolated ? "隔离" : "共享")}"
                .Contains(query, StringComparison.OrdinalIgnoreCase))).ToArray();
    }
    private void ApplyFilter()
    {
        var matches = Filter(_rows.Select(r => r.Info), SearchText, _filter?.VersionId).ToHashSet();
        _filtered = _rows.Where(r => matches.Contains(r.Info)).ToArray();
        OnPropertyChanged(nameof(FilteredSaves));
        if (SelectedSave is not null && !_filtered.Contains(SelectedSave)) SelectedSave = null;
        NotifyEmpty();
    }

    public async Task RunOperationAsync(string failure, Func<SavesLibraryOperations, LauncherSettings, string> operation, bool refresh = false)
    {
        if (!CanEdit) return;
        _working = true; ErrorText = null; StatusText = null; NotifyActions();
        try
        {
            var settings = _services.Settings.Current;
            StatusText = await Task.Run(() => operation(_services.Operations(), settings));
        }
        catch (Exception ex) { ErrorText = $"{failure}：{ex.Message}"; }
        finally
        {
            _working = false; NotifyActions();
            if (refresh || _refreshAgain) await RefreshAsyncPreservingError();
        }
    }
    private async Task RefreshAsyncPreservingError()
    {
        var operationError = ErrorText;
        await RefreshAsync();
        if (operationError is not null) ErrorText = operationError;
    }
    private async Task LaunchSelectedAsync()
    {
        if (!CanAct || SelectedSave is not { } row) return;
        if (string.IsNullOrEmpty(row.Info.VersionId)) { ReportError("这个存档在共享目录里，没有对应的版本。请在版本页选择使用共享目录的游戏版本。"); return; }
        try
        {
            _ = SavesLibraryOperations.WorldDirectory(_services.Settings.Current, row.Info);
            var item = LauncherUi.State.InstalledVersions.FirstOrDefault(v => v.Id == row.Info.VersionId
                && PlatformInfo.PathComparer.Equals(Path.GetFullPath(v.RootDirectory), Path.GetFullPath(_services.Settings.Current.DotMinecraft)));
            if (item is null) throw new InvalidOperationException("存档对应版本未出现在可启动列表中，请刷新版本列表。");
            ErrorText = null; StatusText = null; _launching = true;
            await LauncherUi.State.LaunchVersionAsync(item);
            ErrorText = LauncherUi.State.ErrorText; StatusText = LauncherUi.State.StatusText;
        }
        catch (Exception ex) { ReportError($"启动失败：{ex.Message}"); }
        finally { _launching = false; NotifyActions(); }
    }
    public void ReportError(string message)
    {
        StatusText = null;
        ErrorText = message;
        Starcloud.App.Views.Controls.Toast.Show(message, Starcloud.App.Views.Controls.ToastKind.Error);
    }
    private void NotifyEmpty()
    {
        OnPropertyChanged(nameof(IsEmpty)); OnPropertyChanged(nameof(EmptyTitle)); OnPropertyChanged(nameof(EmptyHint));
    }
    private void NotifyActions()
    {
        OnPropertyChanged(nameof(IsBusy)); OnPropertyChanged(nameof(CanEdit)); OnPropertyChanged(nameof(CanAct));
        RefreshCommand.NotifyCanExecuteChanged(); LaunchCommand.NotifyCanExecuteChanged(); NotifyEmpty();
    }
}

public sealed record SavesLibraryFilter(string? VersionId, string Label)
{
    public override string ToString() => Label;
}

public sealed class SavesLibraryRow : IDisposable
{
    public SavesLibraryRow(SaveInfo info)
    {
        Info = info;
        if (info.IconPath is not null)
        {
            try { using var file = File.OpenRead(info.IconPath); Icon = Bitmap.DecodeToWidth(file, 112); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        }
    }
    public SaveInfo Info { get; }
    public string Name => Info.LevelName;
    public string FolderName => Info.FolderName;
    public string WorldPath => Path.Combine(Info.GameRoot, "saves", Info.FolderName);
    public string VersionLabel => Info.Isolated ? Info.VersionId : "共享";
    public bool Isolated => Info.Isolated;
    public Bitmap? Icon { get; }
    public bool HasIcon => Icon is not null;
    public string LastPlayedText => Info.LastPlayed is { } time ? time.ToString("yyyy-MM-dd HH:mm") : "无游玩记录";
    public string SizeText => Info.SizeBytes switch
    {
        <= 0 => "空", < 1024 * 1024 => $"{Info.SizeBytes / 1024d:F0} KB",
        < 1024L * 1024 * 1024 => $"{Info.SizeBytes / 1024d / 1024:F1} MB",
        _ => $"{Info.SizeBytes / 1024d / 1024 / 1024:F2} GB"
    };
    public void Dispose() => Icon?.Dispose();
}
