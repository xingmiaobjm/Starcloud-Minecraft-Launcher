using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using Starcloud.App.Services;
using Starcloud.Core.Models;
using Starcloud.Core.Services;
using Starcloud.App.Views.Dialogs;
using Starcloud.App.Views.Shared;

namespace Starcloud.App.ViewModels;

public sealed record DownloadEntry(string Id, string Title, string Description, string Url,
    bool IsVanilla, Bitmap? Icon)
{
    public ModrinthHit? Project { get; init; }
    public string Badge { get; init; } = "";
    public string ActionLabel => IsVanilla ? "安装" : "查看可安装版本";
    public string Metadata => Project is { } hit
        ? $"{string.Join(" / ", hit.Loaders)} · {hit.Downloads:N0} 下载 · {hit.Author} · 更新 {hit.DateModified:yyyy-MM-dd}"
        : "";
    public static DownloadEntry FromProject(ModrinthHit hit, string kind)
        => new(hit.ProjectId, hit.Title, hit.Description,
            $"https://modrinth.com/{kind}/{Uri.EscapeDataString(hit.Slug)}", false, null) { Project = hit };
}

public sealed class DownloadBrowserViewModel : ObservableObject
{
    private readonly AppServices _services = AppServices.Instance;
    private MinecraftManifest? _manifest;
    private CancellationTokenSource? _search;
    private CancellationTokenSource? _install;
    private string _category = "vanilla";
    private string _query = "";
    private string _status = "";
    private int _filterIndex;
    private bool _loading;
    private bool _installing;
    private double _installProgress;
    private string _gameVersion = "";
    private int _loaderIndex;
    private int _sortIndex;
    private int _communityCategoryIndex;
    private int _totalHits;
    private bool _hasMore;
    private ModrinthService? _mods;
    private readonly List<ModrinthCategory> _communityCategories = new();
    public ObservableCollection<DownloadEntry> Entries { get; } = new();
    public ObservableCollection<string> CommunityCategories { get; } = new() { "全部" };
    public string GameVersion { get => _gameVersion; set => SetProperty(ref _gameVersion, value); }
    public int LoaderIndex { get => _loaderIndex; set => SetProperty(ref _loaderIndex, value); }
    public int SortIndex { get => _sortIndex; set => SetProperty(ref _sortIndex, value); }
    public int CommunityCategoryIndex { get => _communityCategoryIndex; set => SetProperty(ref _communityCategoryIndex, value); }
    public bool HasMore { get => _hasMore; private set => SetProperty(ref _hasMore, value); }
    public string Query { get => _query; set { if (SetProperty(ref _query, value) && IsVanilla) ApplyVanillaFilter(); } }
    public int FilterIndex { get => _filterIndex; set { if (SetProperty(ref _filterIndex, value)) ApplyVanillaFilter(); } }
    public bool IsVanilla => _category == "vanilla";
    public bool IsCommunity => !IsVanilla;
    public bool IsMod => _category == "mod";
    public bool IsLoading { get => _loading; private set { if (SetProperty(ref _loading, value)) OnPropertyChanged(nameof(IsEmpty)); } }
    public bool IsInstalling { get => _installing; private set => SetProperty(ref _installing, value); }
    public double InstallProgress { get => _installProgress; private set => SetProperty(ref _installProgress, value); }
    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    public bool IsEmpty => !IsLoading && Entries.Count == 0;
    public string EmptyMessage => string.IsNullOrWhiteSpace(Status) ? "没有匹配的内容" : Status;
    public string LatestRelease => _manifest?.Latest.Release ?? "";
    public string LatestSnapshot => _manifest?.Latest.Snapshot ?? "";
    public bool HasLatestRelease => !string.IsNullOrWhiteSpace(LatestRelease);
    public bool HasLatestSnapshot => !string.IsNullOrWhiteSpace(LatestSnapshot);
    public string LatestReleaseDate => DateOf(LatestRelease);
    public string LatestSnapshotDate => DateOf(LatestSnapshot);
    public Bitmap? ReleaseIcon { get; private set; }
    public Bitmap? SnapshotIcon { get; private set; }

    public async Task ChangeCategoryAsync(string category)
    {
        if (category is not ("vanilla" or "mod" or "modpack" or "datapack" or "resourcepack" or "shader"))
            throw new ArgumentException("Unknown content category.", nameof(category));
        _category = category;
        OnPropertyChanged(nameof(IsVanilla));
        OnPropertyChanged(nameof(IsCommunity));
        OnPropertyChanged(nameof(IsMod));
        CommunityCategoryIndex = 0;
        _communityCategories.Clear();
        CommunityCategories.Clear(); CommunityCategories.Add("全部");
        await LoadAsync(false);
    }

    public Task LoadAsync(bool refresh) => LoadAsync(refresh, false);
    public Task LoadMoreAsync() => IsCommunity && HasMore && !IsLoading ? LoadAsync(false, true) : Task.CompletedTask;

    private async Task LoadAsync(bool refresh, bool append)
    {
        CancelSearch();
        var request = new CancellationTokenSource();
        _search = request;
        var category = _category;
        var query = Query;
        var gameVersion = GameVersionFilter.OrNull(GameVersion);
        var selected = _services.State.SelectedVersion;
        var loader = IsMod ? LoaderIndex switch
        {
            0 => selected?.Loader is "fabric" or "forge" or "neoforge" or "quilt" ? selected.Loader : null,
            2 => "fabric", 3 => "forge", 4 => "neoforge", 5 => "quilt", _ => null
        } : null;
        var sort = SortIndex switch { 1 => "downloads", 2 => "newest", 3 => "updated", _ => "relevance" };
        var categoryFilter = _communityCategories.ElementAtOrDefault(CommunityCategoryIndex - 1)?.Name;
        var offset = append ? Entries.Count : 0;
        if (!append) { Entries.Clear(); HasMore = false; }
        IsLoading = true;
        if (!IsInstalling) Status = "正在加载…";
        try
        {
            await _services.InitializeCoreAsync();
            request.Token.ThrowIfCancellationRequested();
            if (category == "vanilla")
            {
                var result = await Task.Run(() => _services.Manifest.GetManifestAsync(refresh, request.Token));
                request.Token.ThrowIfCancellationRequested();
                _manifest = result;
                var icons = await Task.Run(() => (
                    LocalVersionAssets.LoadVersionIcon(_services.Settings.DotMinecraft, "vanilla", "release", null),
                    LocalVersionAssets.LoadVersionIcon(_services.Settings.DotMinecraft, "vanilla", "snapshot", null)));
                request.Token.ThrowIfCancellationRequested();
                ReleaseIcon = icons.Item1;
                SnapshotIcon = icons.Item2;
                OnPropertyChanged(nameof(ReleaseIcon)); OnPropertyChanged(nameof(SnapshotIcon));
                foreach (var name in new[] { nameof(LatestRelease), nameof(LatestSnapshot), nameof(LatestReleaseDate), nameof(LatestSnapshotDate), nameof(HasLatestRelease), nameof(HasLatestSnapshot) }) OnPropertyChanged(name);
                ApplyVanillaFilter();
                if (!IsInstalling) Status = _services.Manifest.LastLoadFromCache ? "已加载本地缓存" : "版本列表已更新";
            }
            else
            {
                var api = _mods ??= new ModrinthService(_services.Download, _services.ResourceCache);
                var result = await Task.Run(() => api.SearchAsync(query, category, loader, gameVersion, offset: offset, limit: 24, index: sort,
                    category: categoryFilter, ct: request.Token, forceRefresh: refresh));
                request.Token.ThrowIfCancellationRequested();
                foreach (var hit in result.Hits)
                    Entries.Add(DownloadEntry.FromProject(hit, category));
                _totalHits = result.TotalHits;
                HasMore = result.Hits.Count > 0 && Entries.Count < _totalHits;
                if (!IsInstalling) Status = $"Modrinth · {_totalHits:N0} 个结果 · 已显示 {Entries.Count} 项";
                // Category metadata is optional; a failure must not hide usable search results.
                try
                {
                    var categories = await api.GetCategoriesAsync(request.Token);
                    request.Token.ThrowIfCancellationRequested();
                    _communityCategories.Clear();
                    _communityCategories.AddRange(categories.Where(c => c.ProjectType == category).OrderBy(c => c.Name));
                    var active = categoryFilter;
                    CommunityCategories.Clear(); CommunityCategories.Add("全部");
                    foreach (var item in _communityCategories) CommunityCategories.Add(item.Name);
                    CommunityCategoryIndex = _communityCategories.FindIndex(c => c.Name == active) + 1;
                }
                catch (OperationCanceledException) { throw; }
                catch { /* Search remains available without optional category tags. */ }
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex) { if (ReferenceEquals(_search, request)) Status = $"加载失败：{ex.Message}"; }
        finally
        {
            if (ReferenceEquals(_search, request)) { _search = null; IsLoading = false; }
            request.Dispose();
            OnPropertyChanged(nameof(IsEmpty)); OnPropertyChanged(nameof(EmptyMessage));
        }
    }

    private void ApplyVanillaFilter()
    {
        if (!IsVanilla || _manifest is null) return;
        var type = FilterIndex switch { 1 => "snapshot", 2 => "old", _ => "release" };
        Entries.Clear();
        foreach (var version in _manifest.Versions.Where(v => (type == "old" ? v.Type.StartsWith("old_") : v.Type == type)
                     && v.Id.Contains(Query, StringComparison.OrdinalIgnoreCase)))
            Entries.Add(ToEntry(version));
        OnPropertyChanged(nameof(IsEmpty));
    }

    private DownloadEntry ToEntry(ManifestVersion v)
        => new(v.Id, v.Id, $"{v.ReleaseTime[..Math.Min(10, v.ReleaseTime.Length)]} · {VersionTypeText(v.Type)}",
            v.Url, true, v.Type == "snapshot" ? SnapshotIcon : ReleaseIcon);
    private static string VersionTypeText(string type) => type switch
    {
        "release" => "正式版", "snapshot" => "快照", "old_beta" => "Beta", "old_alpha" => "Alpha", _ => type
    };
    private string DateOf(string id) => _manifest?.Versions.FirstOrDefault(v => v.Id == id) is { } v ? $"发布于 {FormatDate(v.ReleaseTime)}" : "";
    private static string FormatDate(string value) => DateTimeOffset.TryParse(value, out var date) ? date.ToString("yyyy/MM/dd HH:mm") : value;
    public DownloadEntry? LatestEntry(bool snapshot) =>
        _manifest?.Versions.FirstOrDefault(v => v.Id == (snapshot ? LatestSnapshot : LatestRelease)) is { } v
            ? ToEntry(v) : null;

    public Task ActivateLatestAsync(bool snapshot, TopLevel? owner)
        => LatestEntry(snapshot) is { } entry ? ActivateAsync(entry, owner) : Task.CompletedTask;

    /// <summary>详情页点「开始下载」时由页面调用：开始一次安装并返回可取消的令牌。</summary>
    public CancellationTokenSource BeginInstall()
    {
        _install?.Cancel();
        _install?.Dispose();
        var cts = new CancellationTokenSource();
        _install = cts;
        IsInstalling = true;
        InstallProgress = 0;
        Status = "准备中…";
        return cts;
    }

    public void ReportInstall(BatchProgress progress)
    {
        InstallProgress = progress.Percentage;
        Status = progress.Percentage > 0 ? $"{progress.Stage} · {progress.Percentage:0}%" : progress.Stage;
    }

    public void EndInstall(string status)
    {
        IsInstalling = false;
        _install = null;
        Status = status;
    }

    public async Task ActivateAsync(DownloadEntry entry, TopLevel? owner)
    {
        try
        {
            if (!entry.IsVanilla)
            {
                if (entry.Project is not { } project) throw new InvalidOperationException("缺少资源项目元信息，请刷新列表后重试。");
                if (owner is not Window projectOwner) throw new InvalidOperationException("当前窗口无法显示下载详情。");
                await _services.InitializeCoreAsync();
                var target = _services.State.SelectedVersion;
                var projectDialog = new ContentDownloadDialog(_services, _category, target?.Loader,
                    target?.BaseVersion ?? InstanceVersion.BaseGameVersion(_services.Settings.DotMinecraft, target?.Id), target?.Id ?? "",
                    onInstalled: () => ApplyVanillaFilter(), initialHit: project);
                projectDialog.ModpackInstaller = async (path, ct) =>
                {
                    await MrPackFlow.ImportAsync(path, projectDialog, _services, ct);
                    await _services.State.RefreshAsync();
                };
                await projectDialog.ShowAsync(projectOwner);
                return;
            }
            if (IsInstalling) { Status = "已有下载正在进行。"; return; }
            if (_services.Installer.IsInstalled(_services.Settings.DotMinecraft, entry.Id)) { Status = $"{entry.Id} 已安装，未覆盖现有版本。"; return; }
            if (owner is not Window window) return;
            var dialog = new Window { Title = "安装 Minecraft", Width = 460, Height = 200, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner };
            var confirm = new Button { Content = "安装", Classes = { "accent" } };
            var cancel = new Button { Content = "取消" };
            var buttons = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8 };
            buttons.Children.Add(confirm); buttons.Children.Add(cancel);
            var content = new StackPanel { Margin = new Avalonia.Thickness(24), Spacing = 16 };
            content.Children.Add(new TextBlock { Text = $"安装 {entry.Id} 到：\n{_services.Settings.DotMinecraft}", TextWrapping = Avalonia.Media.TextWrapping.Wrap });
            content.Children.Add(buttons); dialog.Content = content;
            confirm.Click += (_, _) => dialog.Close(true); cancel.Click += (_, _) => dialog.Close(false);
            if (!await dialog.ShowDialog<bool>(window)) return;
            IsInstalling = true; InstallProgress = 0;
            var operation = new CancellationTokenSource(); _install = operation;
            try
            {
                // Snapshot the destination/options: navigation can change the active game directory.
                var settings = System.Text.Json.JsonSerializer.Deserialize<LauncherSettings>(
                    System.Text.Json.JsonSerializer.Serialize(_services.Settings, SettingsJson.Options))!;
                var progress = new Progress<BatchProgress>(p =>
                {
                    if (ReferenceEquals(_install, operation))
                    { InstallProgress = p.Percentage; Status = $"{entry.Id} · {p.Stage} · {p.Percentage}%"; }
                });
                await Task.Run(() => _services.Installer.InstallVanillaAsync(entry.Id, entry.Url, settings, progress, operation.Token));
                Status = $"{entry.Id} 安装完成";
                await _services.State.RefreshAsync();
            }
            catch (OperationCanceledException) when (operation.IsCancellationRequested) { Status = "下载已取消。"; }
            finally { IsInstalling = false; _install = null; operation.Dispose(); }
        }
        catch (Exception ex) { Status = $"操作失败：{ex.Message}"; }
    }

    public void CancelSearch() { _search?.Cancel(); }
    public void CancelInstall() { _install?.Cancel(); }
}
