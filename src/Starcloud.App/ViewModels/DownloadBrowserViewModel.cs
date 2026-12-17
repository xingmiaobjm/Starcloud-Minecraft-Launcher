using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using Starcloud.App.Services;
using Starcloud.App.Services.Contracts;
using Starcloud.Core.Application.Contracts;
using Starcloud.Stellaria.Kernel.Contracts;
using Starcloud.Core.Models;
using Starcloud.App.Views.Dialogs;
using Starcloud.App.Views.Shared;
using Starcloud.Core.Services;

namespace Starcloud.App.ViewModels;

/// <summary>
/// 列表条目：标题/图标/简介会在后台翻译与图标缓存补齐后更新，所以是可观察类而不是 record。
/// </summary>
public sealed class DownloadEntry : ObservableObject
{
    private string _description;
    private Bitmap? _icon;

    public DownloadEntry(string id, string title, string description, string url, bool isVanilla, Bitmap? icon)
    {
        Id = id; Title = title; _description = description; Url = url; IsVanilla = isVanilla; _icon = icon;
    }

    public string Id { get; }
    public string Title { get; }
    public string Description { get => _description; set => SetProperty(ref _description, value); }
    public string Url { get; }
    public bool IsVanilla { get; }
    public Bitmap? Icon { get => _icon; set => SetProperty(ref _icon, value); }
    public ModrinthHit? Project { get; init; }
    public string Source { get; init; } = ContentSourceIds.Modrinth;
    public string Badge { get; init; } = "";
    public string ActionLabel => IsVanilla ? "安装" : "查看可安装版本";
    public string Metadata => Project is { } hit
        ? $"{string.Join(" / ", hit.Loaders)} · {hit.Downloads:N0} 下载 · {hit.Author} · 更新 {hit.DateModified:yyyy-MM-dd}"
        : "";

    public static DownloadEntry FromProject(ModrinthHit hit, string kind)
    {
        var source = string.Equals(hit.Source, ContentSourceIds.CurseForge, StringComparison.OrdinalIgnoreCase)
            ? ContentSourceIds.CurseForge : ContentSourceIds.Modrinth;
        var url = source == ContentSourceIds.CurseForge
            ? hit.WebUrl ?? $"https://www.curseforge.com/minecraft/search?search={Uri.EscapeDataString(hit.Title)}"
            : $"https://modrinth.com/{kind}/{Uri.EscapeDataString(hit.Slug)}";
        return new DownloadEntry(hit.ProjectId, ModTitleHelper.Display(hit.Title), hit.Description, url, false, null)
        { Project = hit, Source = source };
    }
}

public sealed class DownloadBrowserViewModel : ObservableObject
{
    private readonly IAppRuntime _runtime;
    private readonly IVersionCatalog _versions;
    private readonly IContentSearchService _search;
    private readonly ITranslationEngine _translation;
    private readonly IIconCache _icons;
    private readonly Func<string, IReadOnlyList<(string Id, string? Original)>, CancellationToken,
        Task<IReadOnlyDictionary<string, string>>> _translateSummaries;
    private readonly IVersionInstallCoordinator _installer;
    private readonly ISettingsStore _settings;
    private readonly IContentDownloadSessionFactory _contentSessions;
    private readonly IContentDownloadHost _contentHost;
    private readonly IModpackImportService _modpacks;
    private readonly Func<LocalVersionItem?> _selectedTarget;
    private readonly Func<Task> _refreshLauncher;
    private MinecraftManifest? _manifest;
    private CancellationTokenSource? _searchCts;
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
    private int _sourceIndex;
    private string _queryOriginal = "", _queryEffective = "";
    private string _translatedHint = "";
    private int _totalHits;
    private bool _hasMore;
    private readonly List<ModrinthCategory> _communityCategories = new();
    public ObservableCollection<DownloadEntry> Entries { get; } = new();
    public ObservableCollection<string> CommunityCategories { get; } = new() { "全部" };

    /// <summary>默认构造：由组合根装配。</summary>
    public DownloadBrowserViewModel() : this(new AppDownloadBrowserServices(AppServices.Instance)) { }

    /// <summary>契约注入入口：测试或其它宿主可提供 fake，不启动真实服务图。</summary>
    public DownloadBrowserViewModel(IDownloadBrowserServices services)
    {
        _runtime = services.Runtime;
        _versions = services.Versions;
        _search = services.Search;
        _translation = services.Translation;
        _icons = services.Icons;
        _translateSummaries = services.TranslateSummariesAsync;
        _installer = services.Installer;
        _settings = services.Settings;
        _contentSessions = services.ContentSessions;
        _contentHost = services.ContentHost;
        _modpacks = services.Modpacks;
        _selectedTarget = services.SelectedTarget;
        _refreshLauncher = services.RefreshLauncher;
    }
    public string GameVersion { get => _gameVersion; set => SetProperty(ref _gameVersion, value); }
    public int LoaderIndex { get => _loaderIndex; set => SetProperty(ref _loaderIndex, value); }
    public int SortIndex { get => _sortIndex; set => SetProperty(ref _sortIndex, value); }
    public int CommunityCategoryIndex { get => _communityCategoryIndex; set => SetProperty(ref _communityCategoryIndex, value); }

    /// <summary>社区资源来源：0 = Modrinth，1 = CurseForge（与 XAML 下拉框项序一致）。</summary>
    public int SourceIndex
    {
        get => _sourceIndex;
        set
        {
            if (!SetProperty(ref _sourceIndex, value)) return;
            OnPropertyChanged(nameof(IsCurseSource));
            OnPropertyChanged(nameof(CommunityCategoryEnabled));
            // CurseForge 的分类体系与 Modrinth 的 slug 不同名：清掉分类筛选，避免"选了没效果"。
            CommunityCategoryIndex = 0;
            if (IsCommunity) _ = LoadAsync(false);
        }
    }

    public bool IsCurseSource => _sourceIndex == 1;
    public bool CommunityCategoryEnabled => !IsCurseSource;

    /// <summary>实际拿去搜索的词与翻译来源（没发生翻译时为空）。</summary>
    public string TranslatedHint
    {
        get => _translatedHint;
        private set { if (SetProperty(ref _translatedHint, value)) OnPropertyChanged(nameof(HasTranslatedHint)); }
    }
    public bool HasTranslatedHint => !string.IsNullOrWhiteSpace(TranslatedHint);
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
        _searchCts = request;
        var category = _category;
        var query = Query;
        var gameVersion = GameVersionFilter.OrNull(GameVersion);
        var selected = _selectedTarget();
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
            await _runtime.EnsureInitializedAsync();
            request.Token.ThrowIfCancellationRequested();
            if (category == "vanilla")
            {
                var result = await Task.Run(() => _versions.GetManifestAsync(refresh, request.Token));
                request.Token.ThrowIfCancellationRequested();
                _manifest = result;
                var icons = await Task.Run(() => (
                    LocalVersionAssets.LoadVersionIcon(_settings.Current.DotMinecraft, "vanilla", "release", null),
                    LocalVersionAssets.LoadVersionIcon(_settings.Current.DotMinecraft, "vanilla", "snapshot", null)));
                request.Token.ThrowIfCancellationRequested();
                ReleaseIcon = icons.Item1;
                SnapshotIcon = icons.Item2;
                OnPropertyChanged(nameof(ReleaseIcon)); OnPropertyChanged(nameof(SnapshotIcon));
                foreach (var name in new[] { nameof(LatestRelease), nameof(LatestSnapshot), nameof(LatestReleaseDate), nameof(LatestSnapshotDate), nameof(HasLatestRelease), nameof(HasLatestSnapshot) }) OnPropertyChanged(name);
                ApplyVanillaFilter();
                if (!IsInstalling) Status = _versions.LastLoadFromCache ? "已加载本地缓存" : "版本列表已更新";
            }
            else
            {
                var source = IsCurseSource ? ContentSourceIds.CurseForge : ContentSourceIds.Modrinth;
                var sourceLabel = IsCurseSource ? "CurseForge" : "Modrinth";
                var effectiveCategory = IsCurseSource ? null : categoryFilter;

                // 空关键词 + 首屏 → 只读缓存直接出推荐列表（不联网）；命中与否都继续走下面的网络/缓存逻辑。
                if (!append && !refresh && query.Length == 0 && offset == 0 &&
                    _search.TryReadCachedSearch(source, category, loader, gameVersion, out var cached) && cached is not null)
                {
                    AppendEntries(cached.Hits, category, source);
                    _totalHits = cached.TotalHits;
                    HasMore = cached.Hits.Count > 0 && Entries.Count < _totalHits;
                    if (!IsInstalling) Status = $"{sourceLabel} · {_totalHits:N0} 个结果（缓存） · 已显示 {Entries.Count} 项";
                    return;
                }

                // 中文搜索词先翻成英文：两个来源的项目名都是英文，直接搜中文基本搜不到东西。
                // 只有新搜索才翻；翻页沿用上一次的结果，不重复联网。
                if (!append)
                {
                    var translated = await _translation.TranslateAsync(query, request.Token);
                    request.Token.ThrowIfCancellationRequested();
                    _queryOriginal = query;
                    _queryEffective = translated.Effective;
                    TranslatedHint = SearchTranslationHint.Describe(translated);
                }

                var result = await Task.Run(() => _search.SearchAsync(source, _queryEffective, category, loader,
                    gameVersion, offset: offset, limit: 24, index: sort, categoryFilter: effectiveCategory,
                    forceRefresh: refresh, ct: request.Token));
                request.Token.ThrowIfCancellationRequested();
                AppendEntries(result.Hits, category, source);
                _totalHits = result.TotalHits;
                HasMore = result.Hits.Count > 0 && Entries.Count < _totalHits;
                if (!IsInstalling) Status = $"{sourceLabel} · {_totalHits:N0} 个结果 · 已显示 {Entries.Count} 项";
                if (!IsCurseSource && _search.LastSearchFromCache(source))
                    Status += " · 缓存";
                // Category metadata is optional; a failure must not hide usable search results.
                // CurseForge 用另一套分类体系（非 Modrinth slug），分类筛选对它灰显。
                if (!IsCurseSource)
                {
                    try
                    {
                        var categories = await _search.GetCategoriesAsync(request.Token);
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
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex) { if (ReferenceEquals(_searchCts, request)) Status = $"加载失败：{ex.Message}"; }
        finally
        {
            if (ReferenceEquals(_searchCts, request)) { _searchCts = null; IsLoading = false; }
            request.Dispose();
            OnPropertyChanged(nameof(IsEmpty)); OnPropertyChanged(nameof(EmptyMessage));
        }
    }

    /// <summary>灌入一页结果：建行 → 排图标队列 → 排简介翻译队列（都异步补齐，不阻塞列表）。</summary>
    private void AppendEntries(IReadOnlyList<ModrinthHit> hits, string category, string source)
    {
        if (hits.Count == 0) return;
        var added = new List<DownloadEntry>(hits.Count);
        foreach (var hit in hits)
        {
            var entry = DownloadEntry.FromProject(hit, category);
            Entries.Add(entry);
            added.Add(entry);
        }
        QueueIcons(added);
        QueueSummaries(source, added);
    }

    /// <summary>同一时刻最多并行下载的图标数（太多会互相抢带宽）。</summary>
    private static readonly SemaphoreSlim IconGate = new(6, 6);

    /// <summary>
    /// 后台补齐图标：先查本地缓存（命中即显示），未命中按 6 路并发下载落盘后再挂到行上。
    /// 不直接绑远端 URL：图标逐个 TLS 连接会很慢，先落盘可复用缓存。
    /// </summary>
    private void QueueIcons(IReadOnlyList<DownloadEntry> entries)
    {
        foreach (var entry in entries)
        {
            var url = entry.Project?.IconUrl;
            if (string.IsNullOrWhiteSpace(url)) continue;
            var target = entry;
            var iconUrl = url;
            _ = Task.Run(async () =>
            {
                await IconGate.WaitAsync().ConfigureAwait(false);
                try
                {
                    var local = _icons.TryGetCachedPath(iconUrl)
                                ?? await _icons.EnsureCachedAsync(iconUrl).ConfigureAwait(false);
                    if (string.IsNullOrEmpty(local)) return;
                    await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        try
                        {
                            using var stream = File.OpenRead(local!);
                            target.Icon = Bitmap.DecodeToWidth(stream, 64);
                        }
                        catch { /* 单个图标失败不影响列表 */ }
                    });
                }
                catch { /* 图标是旁路能力 */ }
                finally { IconGate.Release(); }
            });
        }
    }

    /// <summary>简介中文翻译：一页一次批量请求，译文到达后就地替换（失败保留英文）。</summary>
    private void QueueSummaries(string source, IReadOnlyList<DownloadEntry> entries)
    {
        if (entries.Count == 0) return;
        var payload = entries.Select(e => (e.Id, (string?)e.Description)).ToList();
        _ = Task.Run(async () =>
        {
            try
            {
                var map = await _translateSummaries(source, payload, CancellationToken.None);
                if (map.Count == 0) return;
                await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
                {
                    foreach (var entry in entries)
                        if (map.TryGetValue(entry.Id, out var text) && !string.IsNullOrEmpty(text))
                            entry.Description = text;
                });
            }
            catch { /* 翻译是旁路能力 */ }
        });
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
                await _runtime.EnsureInitializedAsync();
                var target = _selectedTarget();
                var projectDialog = new ContentDownloadDialog(_contentSessions, _contentHost, _category, target?.Loader,
                    target?.BaseVersion ?? InstanceVersion.BaseGameVersion(_settings.Current.DotMinecraft, target?.Id), target?.Id ?? "",
                    onInstalled: () => ApplyVanillaFilter(), initialHit: project, source: entry.Source);
                projectDialog.ModpackInstaller = async (path, ct) =>
                {
                    await _modpacks.ImportAsync(path, projectDialog, ct);
                    await _refreshLauncher();
                };
                await projectDialog.ShowAsync(projectOwner);
                return;
            }
            if (IsInstalling) { Status = "已有下载正在进行。"; return; }
            if (_installer.IsInstalled(_settings.Current.DotMinecraft, entry.Id)) { Status = $"{entry.Id} 已安装，未覆盖现有版本。"; return; }
            if (owner is not Window window) return;
            var dialog = new Window { Title = "安装 Minecraft", Width = 460, Height = 200, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner };
            var confirm = new Button { Content = "安装", Classes = { "accent" } };
            var cancel = new Button { Content = "取消" };
            var buttons = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8 };
            buttons.Children.Add(confirm); buttons.Children.Add(cancel);
            var content = new StackPanel { Margin = new Avalonia.Thickness(24), Spacing = 16 };
            content.Children.Add(new TextBlock { Text = $"安装 {entry.Id} 到：\n{_settings.Current.DotMinecraft}", TextWrapping = Avalonia.Media.TextWrapping.Wrap });
            content.Children.Add(buttons); dialog.Content = content;
            confirm.Click += (_, _) => dialog.Close(true); cancel.Click += (_, _) => dialog.Close(false);
            if (!await dialog.ShowDialog<bool>(window)) return;
            Starcloud.App.Ui.Controls.Toast.Show($"开始下载 {entry.Id}");
            IsInstalling = true; InstallProgress = 0;
            var operation = new CancellationTokenSource(); _install = operation;
            try
            {
                var progress = new Progress<BatchProgress>(p =>
                {
                    if (ReferenceEquals(_install, operation))
                    { InstallProgress = p.Percentage; Status = $"{entry.Id} · {p.Stage} · {p.Percentage}%"; }
                });
                var result = await _installer.InstallAsync(
                    new VersionInstallRequest(entry.Id, entry.Url), progress, operation.Token);
                Status = $"已创建版本 {result.InstanceId}";
                await _refreshLauncher();
            }
            catch (OperationCanceledException) when (operation.IsCancellationRequested) { Status = "下载已取消。"; }
            finally { IsInstalling = false; _install = null; operation.Dispose(); }
        }
        catch (Exception ex) { Status = $"操作失败：{ex.Message}"; }
    }

    public void CancelSearch() { _searchCts?.Cancel(); }
    public void CancelInstall() { _install?.Cancel(); }
}
