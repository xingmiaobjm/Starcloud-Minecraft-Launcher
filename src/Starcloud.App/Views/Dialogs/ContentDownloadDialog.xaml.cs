using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Starcloud.App.Services;
using Starcloud.App.Services.Contracts;
using Starcloud.App.ViewModels;
using Starcloud.Core.Services;

namespace Starcloud.App.Views.Dialogs;

/// <summary>Modrinth project details, version selection and real library/instance installation.</summary>
public partial class ContentDownloadDialog : ThemedDialog
{
    // These .xaml resources use AvaloniaXamlLoader, like the migrated launcher pages.
    private TextBlock DlTarget => this.FindControl<TextBlock>(nameof(DlTarget))!;
    private Button DlSourceModrinth => this.FindControl<Button>(nameof(DlSourceModrinth))!;
    private Button DlSourceCurseForge => this.FindControl<Button>(nameof(DlSourceCurseForge))!;
    private Button DlRetry => this.FindControl<Button>(nameof(DlRetry))!;
    private Grid DlProgressPanel => this.FindControl<Grid>(nameof(DlProgressPanel))!;
    private Grid DlSearchPanel => this.FindControl<Grid>(nameof(DlSearchPanel))!;
    private Button DownloadBack => this.FindControl<Button>(nameof(DownloadBack))!;
    private StackPanel DownloadResults => this.FindControl<StackPanel>(nameof(DownloadResults))!;
    private StackPanel DlVersionList => this.FindControl<StackPanel>(nameof(DlVersionList))!;
    private StackPanel DlVersionChips => this.FindControl<StackPanel>(nameof(DlVersionChips))!;
    private Button DlMore => this.FindControl<Button>(nameof(DlMore))!;
    private TextBox DlSearch => this.FindControl<TextBox>(nameof(DlSearch))!;
    private StackPanel DownloadDetail => this.FindControl<StackPanel>(nameof(DownloadDetail))!;
    private TextBlock DlEmpty => this.FindControl<TextBlock>(nameof(DlEmpty))!;
    private Border DlInfoBar => this.FindControl<Border>(nameof(DlInfoBar))!;
    private TextBlock DlInfoBarText => this.FindControl<TextBlock>(nameof(DlInfoBarText))!;
    private TextBlock DlTitle => this.FindControl<TextBlock>(nameof(DlTitle))!;
    private TextBlock DlAuthor => this.FindControl<TextBlock>(nameof(DlAuthor))!;
    private TextBlock DlDesc => this.FindControl<TextBlock>(nameof(DlDesc))!;
    private TextBlock DlDownloads => this.FindControl<TextBlock>(nameof(DlDownloads))!;
    private TextBlock DlUpdated => this.FindControl<TextBlock>(nameof(DlUpdated))!;
    private TextBlock DlLoaders => this.FindControl<TextBlock>(nameof(DlLoaders))!;
    private Image DlIcon => this.FindControl<Image>(nameof(DlIcon))!;
    private TextBlock DlIconFallback => this.FindControl<TextBlock>(nameof(DlIconFallback))!;
    private StackPanel DlDepsSection => this.FindControl<StackPanel>(nameof(DlDepsSection))!;
    private StackPanel DlDepsList => this.FindControl<StackPanel>(nameof(DlDepsList))!;
    private StackPanel DepPromptList => this.FindControl<StackPanel>(nameof(DepPromptList))!;
    private Button DepPromptAuto => this.FindControl<Button>(nameof(DepPromptAuto))!;
    private Panel DepPrompt => this.FindControl<Panel>(nameof(DepPrompt))!;
    private readonly IContentDownloadSessionFactory _sessions;
    private readonly IContentDownloadHost _host;
    private string _source;
    private readonly string _kind, _versionId;
    private readonly string? _loader, _mc;
    private readonly Action? _onInstalled;
    private readonly ModrinthHit? _initialHit;
    private readonly Func<string, Task>? _installModpack;
    private readonly CancellationTokenSource _lifetime = new();
    private CancellationTokenSource? _operation;
    private IContentDownloadSession? _session;
    private ThemedDialog? _childPrompt;
    private TaskCompletionSource<bool?>? _dependencyChoice;
    private Func<Task>? _retry;
    private ModrinthHit? _selected;
    private List<ModrinthVersion> _versions = [];
    private readonly HashSet<string> _installedVersions = [];
    private readonly List<Bitmap> _icons = [];
    private string? _chip;
    private string _query = "";
    private int _offset, _total;
    private bool _closeWhenIdle;
    private int _completedInstalls;

    /// <summary>Optional cancellable modpack importer. Set before showing. Returning successfully means installation completed.</summary>
    public Func<string, CancellationToken, Task>? ModpackInstaller { get; set; }
    public bool HasInstalledContent => _completedInstalls > 0 || (_session?.InstalledPaths.Count ?? 0) > 0;
    public IReadOnlyList<string> InstalledPaths => _session?.InstalledPaths ?? Array.Empty<string>();

    public ContentDownloadDialog() : this(AppServices.Instance, "mod", null, null,
        LauncherUi.State.SelectedVersion?.Id ?? "", null) { }

    public ContentDownloadDialog(ModrinthHit initialHit, string kind, string versionId, string? loader = null,
        string? mcVersion = null, Action? onInstalled = null, Func<string, Task>? installModpack = null)
        : this(AppServices.Instance, kind, loader, mcVersion, versionId, onInstalled, initialHit, installModpack) { }

    // Preserves the original launcher's two entry points: category browsing or a specific search hit.
    public ContentDownloadDialog(AppServices state, string kind, string? loader, string? mcVersion, string versionId,
        Action? onInstalled, ModrinthHit? initialHit = null, Func<string, Task>? installModpack = null,
        string source = ContentSourceIds.Modrinth)
        : this((state ?? throw new ArgumentNullException(nameof(state))).ContentDownloads,
            state.ContentDownloadHost, kind, loader, mcVersion, versionId, onInstalled, initialHit, installModpack, source)
    { }

    /// <summary>契约注入入口：测试或其它宿主可提供 fake 会话，不启动 AppServices。</summary>
    public ContentDownloadDialog(IContentDownloadSessionFactory sessions, IContentDownloadHost host, string kind,
        string? loader, string? mcVersion, string versionId, Action? onInstalled, ModrinthHit? initialHit = null,
        Func<string, Task>? installModpack = null, string source = ContentSourceIds.Modrinth)
    {
        if (source is not (ContentSourceIds.Modrinth or ContentSourceIds.CurseForge))
            throw new ArgumentException($"未知的资源来源：{source}", nameof(source));
        if (initialHit is { } hit && hit.Source is { } hitSource && hitSource != source)
            throw new NotSupportedException("项目来源与窗口资源来源不一致，请传入对应来源的项目。");
        if (kind is not ("mod" or "modpack" or "datapack" or "resourcepack" or "shader"))
            throw new ArgumentException("Unknown content kind.", nameof(kind));
        AvaloniaXamlLoader.Load(this);
        _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _source = source;
        _kind = kind; _versionId = versionId; _loader = loader; _mc = mcVersion;
        _onInstalled = onInstalled; _initialHit = initialHit; _installModpack = installModpack;
        Title = kind switch { "resourcepack" => "下载 资源包", "shader" => "下载 光影包", "modpack" => "安装 整合包", "datapack" => "下载数据包", _ => "下载 Mod" };
        CloseButtonText = "关闭";
        UpdateSourceChips();
        DlTarget.Text = kind == "modpack" ? "安装方式：创建新的游戏版本（右键文件可仅下载到资源库）"
            : string.IsNullOrWhiteSpace(versionId) ? "未选择安装目标：请在首页选择游戏版本，或右键文件仅下载到资源库"
            : $"安装目标：{versionId} → {(kind == "datapack" ? "saves/<存档>/datapacks" : InstanceLayout.ContentDirFor(kind))}/（右键文件可仅入库）";
        Opened += async (_, _) =>
        {
            // Fit smaller displays without changing the original wide project/version layout.
            if (Screens.ScreenFromWindow(this) is { } screen)
            {
                MaxWidth = screen.WorkingArea.Width / screen.Scaling * 0.95;
                MaxHeight = screen.WorkingArea.Height / screen.Scaling * 0.93;
            }
            if ((_initialHit ?? _selected) is { } hit) await OpenProjectAsync(hit);
            else await SearchAsync(false);
        };
    }

    private async Task EnsureSessionAsync(CancellationToken ct)
    {
        await _host.EnsureInitializedAsync(ct);
        ct.ThrowIfCancellationRequested();
        _session ??= _sessions.Create(_kind, _versionId, _loader, _mc);
        _session.Source = _source;
    }

    private async Task RunOperationAsync(Func<CancellationToken, Task> action, Func<Task>? retry = null)
    {
        if (_operation is not null || _lifetime.IsCancellationRequested) return;
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        var pathsBefore = _session?.InstalledPaths.Count ?? 0;
        var completedBefore = _completedInstalls;
        _operation = operation;
        _retry = retry;
        DlRetry.IsVisible = false;
        DlProgressPanel.IsVisible = true;
        DlSearchPanel.IsEnabled = false;
        DownloadBack.IsEnabled = false;
        DownloadResults.IsEnabled = false;
        DlVersionList.IsEnabled = false;
        DlVersionChips.IsEnabled = false;
        DlMore.IsEnabled = false;
        try
        {
            await EnsureSessionAsync(operation.Token);
            await action(operation.Token);
            operation.Token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested)
        {
            Info(HasInstalledContent ? "操作已取消。已完成的文件安装会保留，请检查安装目标。" : "操作已取消。");
        }
        catch (Exception ex)
        {
            Info($"操作失败：{ex.Message}{(HasInstalledContent ? " 已安装的文件会保留，请检查安装目标。" : "")}", true);
            DlRetry.IsVisible = retry is not null;
        }
        finally
        {
            _operation = null;
            DlProgressPanel.IsVisible = false;
            DlSearchPanel.IsEnabled = true;
            DownloadBack.IsEnabled = true;
            DownloadResults.IsEnabled = true;
            DlVersionList.IsEnabled = true;
            DlVersionChips.IsEnabled = true;
            DlMore.IsEnabled = true;
            if ((_session?.InstalledPaths.Count ?? 0) > pathsBefore || _completedInstalls > completedBefore)
            {
                try { _onInstalled?.Invoke(); }
                catch (Exception ex) { Info($"内容已写入安装目标，刷新回调失败：{ex.Message}", true); }
            }
            if (_closeWhenIdle) CloseWithResult(DialogResult.None);
        }
    }

    private Task SearchAsync(bool append) => RunOperationAsync(async ct =>
    {
        Info(IsCurse ? "正在加载 CurseForge 资源…" : "正在加载 Modrinth 资源…");
        if (!append) { _query = DlSearch.Text?.Trim() ?? ""; _offset = 0; }
        ModrinthSearchResult result;
        if (!append && _query.Length == 0 && _session!.TryReadCachedSearch(out var cached) && cached is not null) result = cached;
        else result = await _session!.SearchAsync(_query, true, _offset, 24, ct);
        ct.ThrowIfCancellationRequested();
        _selected = null;
        DownloadDetail.IsVisible = false;
        DownloadBack.IsVisible = false;
        DownloadResults.IsVisible = true;
        DlSearchPanel.IsVisible = true;
        if (!append) DownloadResults.Children.Clear();
        foreach (var hit in result.Hits) DownloadResults.Children.Add(BuildProjectRow(hit));
        _offset += result.Hits.Count; _total = result.TotalHits;
        DlMore.IsVisible = _offset < _total && result.Hits.Count > 0;
        DlEmpty.IsVisible = DownloadResults.Children.Count == 0;
        DlInfoBar.IsVisible = false;
    }, () => SearchAsync(append));

    private Button BuildProjectRow(ModrinthHit hit)
    {
        var row = new Button { Content = BuildCard(hit.Title, hit.Description, $"{Count(hit.Downloads)} 下载 · {hit.Author} · 更新 {hit.DateModified:yyyy-MM-dd}") };
        row.Classes.Add("project");
        row.Click += async (_, _) => await OpenProjectAsync(hit);
        return row;
    }

    /// <summary>Opens a Modrinth hit in this dialog. Call before/after showing; requests are serialized with installation.</summary>
    public Task OpenProjectAsync(ModrinthHit hit) => RunOperationAsync(async ct =>
    {
        if (hit.Source is { } hitSource && hitSource != _source)
            throw new NotSupportedException("项目来源与当前资源来源不一致，请返回列表后重新选择。");
        _selected = hit;
        _versions.Clear();
        _chip = null;
        DlTitle.Text = hit.Title; DlAuthor.Text = hit.Author; DlDesc.Text = hit.Description;
        DlDownloads.Text = $"{Count(hit.Downloads)} 下载"; DlUpdated.Text = $"更新 {hit.DateModified:yyyy-MM-dd}";
        DlLoaders.Text = hit.Loaders.Count > 0 ? string.Join(" / ", hit.Loaders) : "来源 Modrinth";
        DlIcon.Source = null; DlIcon.IsVisible = false; DlIconFallback.IsVisible = true;
        DownloadResults.IsVisible = false; DlMore.IsVisible = false; DlEmpty.IsVisible = false;
        DownloadDetail.IsVisible = true; DownloadBack.IsVisible = true; DlSearchPanel.IsVisible = false;
        DlDepsSection.IsVisible = false; DlDepsList.Children.Clear(); DlVersionChips.Children.Clear(); DlVersionList.Children.Clear();
        Info("正在加载项目版本…");
        _versions = (await _session!.ListProjectVersionsAsync(hit.ProjectId, ct)).ToList();
        ct.ThrowIfCancellationRequested();
        BuildChips();
        DlInfoBar.IsVisible = false;
        await LoadIconAsync(hit, ct);
        if (_kind == "mod") await LoadDependencyCardsAsync(ct);
    }, () => OpenProjectAsync(hit));

    private async Task LoadIconAsync(ModrinthHit hit, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(hit.IconUrl)) return;
        var temp = Path.Combine(Path.GetTempPath(), "starcloud-dialog-icon-" + Guid.NewGuid().ToString("N"));
        try
        {
            await _host.DownloadFileAsync(hit.IconUrl, temp, null, ct);
            ct.ThrowIfCancellationRequested();
            using var stream = File.OpenRead(temp);
            var bitmap = new Bitmap(stream);
            _icons.Add(bitmap);
            DlIcon.Source = bitmap; DlIcon.IsVisible = true; DlIconFallback.IsVisible = false;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { ToolTip.SetTip(DlIconFallback, $"项目图标无法加载：{ex.Message}"); }
        finally { TryDelete(temp); }
    }

    private IReadOnlyList<string> SupplementalDependencies(ModrinthVersion? selected = null) => _versions
        .Where(v => selected is null || (v.GameVersions.Intersect(selected.GameVersions).Any() && v.Loaders.Intersect(selected.Loaders).Any()))
        .Take(8).SelectMany(v => v.Dependencies).Where(d => d.DependencyType == "required" && d.ProjectId is not null && d.ProjectId != _selected?.ProjectId)
        .Select(d => d.ProjectId!).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    private async Task LoadDependencyCardsAsync(CancellationToken ct)
    {
        var ids = SupplementalDependencies();
        if (ids.Count == 0) return;
        var projects = await _session!.GetProjectsAsync(ids, ct);
        ct.ThrowIfCancellationRequested();
        foreach (var id in ids)
        {
            var project = projects.FirstOrDefault(p => p.Id == id);
            var card = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(12), Margin = new Thickness(0, 0, 0, 2),
                Child = BuildCard(project?.Title ?? id, project?.Description ?? "前置项目详情暂不可用", project is null ? "Modrinth" : $"{Count(project.Downloads)} 下载 · 更新 {project.Updated:yyyy-MM-dd} · Modrinth") };
            if (this.TryFindResource("AppSurfaceBrush", out var brush) && brush is IBrush background) card.Background = background;
            DlDepsList.Children.Add(card);
        }
        DlDepsSection.IsVisible = DlDepsList.Children.Count > 0;
    }

    private static StackPanel BuildCard(string title, string description, string meta)
    {
        var panel = new StackPanel { Spacing = 3 };
        panel.Children.Add(new TextBlock { Text = title, FontSize = 13, FontWeight = FontWeight.Medium, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new TextBlock { Text = description, FontSize = 12, Opacity = .75, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 2, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new TextBlock { Text = meta, FontSize = 11, Opacity = .65, TextWrapping = TextWrapping.Wrap });
        return panel;
    }

    private void BuildChips()
    {
        DlVersionChips.Children.Clear();
        AddChip("全部", null);
        foreach (var mc in _versions.SelectMany(v => v.GameVersions).Distinct().OrderByDescending(VersionKey).ThenByDescending(v => v).Take(24)) AddChip(mc, mc);
        SelectChip(null);
    }
    private void AddChip(string label, string? gameVersion)
    {
        var chip = new Button { Content = label, Tag = gameVersion ?? "" };
        chip.Classes.Add("chip");
        chip.Click += (_, _) => SelectChip(gameVersion);
        DlVersionChips.Children.Add(chip);
    }
    private void SelectChip(string? gameVersion)
    {
        _chip = gameVersion;
        foreach (var button in DlVersionChips.Children.OfType<Button>()) button.Classes.Set("accent", Equals(button.Tag, gameVersion ?? ""));
        BuildVersionList();
    }

    private void BuildVersionList()
    {
        DlVersionList.Children.Clear();
        if (_selected is null) return;
        var groups = _versions.Where(v => _chip is null || v.GameVersions.Contains(_chip))
            .SelectMany(v => (v.Loaders.Count == 0 ? new[] { "通用" } : v.Loaders.ToArray())
                .SelectMany(loader => (v.GameVersions.Count == 0 ? new[] { "未知" } : v.GameVersions.ToArray())
                    .Select(mc => (Loader: loader, Mc: mc, Version: v))))
            .GroupBy(v => (v.Loader, v.Mc)).OrderByDescending(g => g.Key.Mc == _session?.MinecraftVersion)
            .ThenByDescending(g => VersionKey(g.Key.Mc)).ThenBy(g => g.Key.Loader).ToList();
        foreach (var group in groups)
        {
            var panel = new StackPanel { Spacing = 4 };
            foreach (var item in group.DistinctBy(i => i.Version.Id).OrderByDescending(i => i.Version.VersionType == "release").ThenByDescending(i => i.Version.DatePublished))
                panel.Children.Add(BuildVersionRow(_selected, item.Version, group.Key.Loader, group.Key.Mc));
            DlVersionList.Children.Add(new Expander { Header = $"{DisplayLoader(group.Key.Loader)} {group.Key.Mc} · {panel.Children.Count} 个文件",
                Content = panel, IsExpanded = DlVersionList.Children.Count == 0, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch });
        }
        if (groups.Count == 0) DlVersionList.Children.Add(new TextBlock { Text = "该筛选下没有可用文件。可尝试其他游戏版本。", Opacity = .7 });
    }

    private Button BuildVersionRow(ModrinthHit hit, ModrinthVersion version, string loader, string mc)
    {
        var file = version.PrimaryFile;
        var status = new TextBlock { Text = _installedVersions.Contains(version.Id) ? "✓ 已安装" : "", FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 12 };
        grid.Children.Add(BuildCard($"{hit.Title} {version.VersionNumber} for {DisplayLoader(loader)} {mc}",
            file?.Filename ?? "无可下载文件", $"{Size(file?.Size ?? 0)} · {version.VersionType} · {version.DatePublished:yyyy-MM-dd}"));
        Grid.SetColumn(status, 1); grid.Children.Add(status);
        var row = new Button { Content = grid, IsEnabled = file is not null && !_installedVersions.Contains(version.Id) };
        row.Classes.Add("file");
        row.Click += async (_, _) =>
        {
            if (file is null) return;
            status.Text = "处理中…";
            await RunOperationAsync(ct => InstallVersionAsync(hit, version, file, ct));
            status.Text = _installedVersions.Contains(version.Id) ? "✓ 已安装" : "";
            row.IsEnabled = !_installedVersions.Contains(version.Id);
        };
        var save = new MenuItem { Header = "另存为…", IsEnabled = file is not null };
        save.Click += async (_, _) => { if (file is not null) await RunOperationAsync(ct => SaveAsAsync(version, file, ct)); };
        var libraryOnly = new MenuItem { Header = "仅下载到资源库", IsEnabled = file is not null };
        libraryOnly.Click += async (_, _) =>
        {
            if (file is null) return;
            await RunOperationAsync(async ct =>
            {
                ContentDownloadDialogSession.ValidateFile(file);
                Info($"正在下载并校验：{file.Filename}…");
                var entry = await _session!.DownloadAsync(hit, version, file, _kind, ct);
                ct.ThrowIfCancellationRequested();
                Info($"已存入资源库：{entry.FileName}（未安装到实例）");
            });
        };
        row.ContextMenu = new ContextMenu { ItemsSource = new[] { save, libraryOnly } };
        return row;
    }

    private async Task InstallVersionAsync(ModrinthHit hit, ModrinthVersion version, ModrinthFile file, CancellationToken ct)
    {
        ContentDownloadDialogSession.ValidateFile(file);
        if (_kind == "modpack")
        {
            if (_installModpack is null && ModpackInstaller is null) throw new InvalidOperationException("宿主页尚未提供整合包安装流程。可使用“另存为”下载整合包。");
            if (!file.Filename.EndsWith(".mrpack", StringComparison.OrdinalIgnoreCase) && !file.Filename.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("该文件不是支持的整合包格式。");
        }
        else
        {
            _session!.ValidateTarget();
            if (_session.CompatibilityWarning(version) is { } warning && !await ConfirmAsync("版本不匹配", warning + "。仍要安装吗？", "仍要安装", ct)) return;
        }
        string? save = null;
        if (_kind == "datapack" && (save = await PickSaveAsync(ct)) is null) return;
        DependencyReport? report = null;
        var installDependencies = false;
        ContentDownloadDependencyPlan? plan = null;
        // CurseForge 文件自带完整元数据：v1 不做递归前置安装（依赖卡仍会展示），装完也不复核。
        if (_kind == "mod" && !IsCurse)
        {
            Info("正在检查已安装模组及必需前置…");
            report = await _session!.CheckDependenciesAsync(version, SupplementalDependencies(version), ct);
            if (report.IncompatiblePresent.Count > 0 && !await ConfirmAsync("检测到不兼容模组", string.Join("、", report.IncompatiblePresent) + "。仍要继续吗？", "继续安装", ct)) return;
            if (report.Required.Count > 0)
            {
                Info("正在解析前置版本及递归依赖…");
                plan = await _session.PlanDependenciesAsync(version, report.Required, ct);
                var choice = await AskDependenciesAsync(report.Required, plan, ct);
                if (choice is null) return;
                installDependencies = choice.Value;
            }
        }
        if (installDependencies && plan is not null)
            foreach (var dependency in plan.Downloads)
            {
                ct.ThrowIfCancellationRequested();
                Info($"正在安装前置：{dependency.Title} {dependency.Version.VersionNumber}…");
                var depHit = new ModrinthHit { Title = dependency.Title, ProjectId = dependency.Version.ProjectId };
                var entry = await _session!.DownloadAsync(depHit, dependency.Version, dependency.Version.PrimaryFile!, "mod", ct);
                await _session.InstallAsync(entry, null, ct);
            }
        Info($"正在下载并校验：{file.Filename}…");
        var downloaded = await _session!.DownloadAsync(hit, version, file, _kind, ct);
        ct.ThrowIfCancellationRequested();
        string message;
        if (_kind == "modpack")
        {
            Info("正在安装整合包并创建游戏版本…");
            var path = Path.Combine(_session.ContentDirectoryFor("modpack"), downloaded.FileName);
            if (ModpackInstaller is not null) await ModpackInstaller(path, ct);
            else await _installModpack!(path);
            message = $"{hit.Title} 整合包安装完成。";
        }
        else
        {
            Info($"正在安装到 {_versionId}…");
            var path = await _session.InstallAsync(downloaded, save, ct);
            message = $"已安装：{path}";
        }
        _completedInstalls++; _installedVersions.Add(version.Id);
        if (_kind == "mod" && !IsCurse)
        {
            try
            {
                var after = await _session.CheckDependenciesAsync(version, SupplementalDependencies(version), ct);
                if (after.Required.Count > 0) message += $" 缺少必需前置：{string.Join("、", after.Required.Select(d => d.Title))}。";
                else if (installDependencies) message += " 必需前置已复核。";
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { message += $" 前置复核失败：{ex.Message}"; }
        }
        if (_kind == "shader" && !_session.HasShaderLoaderForTarget()) message += " 未检测到 Iris / OptiFine，安装光影加载器后才能启用。";
        Info(message);
    }

    private async Task<bool?> AskDependenciesAsync(IReadOnlyList<MissingDependency> required, ContentDownloadDependencyPlan plan, CancellationToken ct)
    {
        var completion = new TaskCompletionSource<bool?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _dependencyChoice = completion;
        DepPromptList.Children.Clear();
        foreach (var dependency in plan.Downloads) DepPromptList.Children.Add(BuildCard(dependency.Title, $"将安装 {dependency.Version.VersionNumber}", string.Join(" / ", dependency.Version.GameVersions)));
        foreach (var error in plan.Errors) DepPromptList.Children.Add(new TextBlock { Text = error, TextWrapping = TextWrapping.Wrap, Foreground = Brushes.OrangeRed });
        if (plan.Downloads.Count == 0 && plan.Errors.Count == 0)
            foreach (var missing in required) DepPromptList.Children.Add(new TextBlock { Text = missing.Title, TextWrapping = TextWrapping.Wrap });
        DepPromptAuto.IsEnabled = plan.Errors.Count == 0;
        DepPrompt.IsVisible = true;
        using var registration = ct.Register(() => completion.TrySetCanceled(ct));
        try { return await completion.Task; }
        finally { DepPrompt.IsVisible = false; DepPromptList.Children.Clear(); _dependencyChoice = null; }
    }

    private async Task<bool> ConfirmAsync(string title, string message, string accept, CancellationToken ct)
    {
        var prompt = new ThemedDialog { Title = title, Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, MaxWidth = 480, Margin = new Thickness(24) },
            PrimaryButtonText = accept, CloseButtonText = "取消", DefaultButton = DialogButton.Close };
        _childPrompt = prompt;
        using var registration = ct.Register(() => Dispatcher.UIThread.Post(() => prompt.CloseWithResult(DialogResult.None)));
        try { var result = await prompt.ShowAsync(this); ct.ThrowIfCancellationRequested(); return result == DialogResult.Primary; }
        finally { _childPrompt = null; }
    }

    private async Task<string?> PickSaveAsync(CancellationToken ct)
    {
        var saves = await _session!.ListSavesAsync(ct);
        ct.ThrowIfCancellationRequested();
        if (saves.Count == 0) { Info("该版本没有存档，请先创建世界。", true); return null; }
        var combo = new ComboBox { ItemsSource = saves.Select(s => s.LevelName).ToArray(), SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        var panel = new StackPanel { Spacing = 12, MinWidth = 360, Margin = new Thickness(24) };
        panel.Children.Add(new TextBlock { Text = $"把数据包装载到“{_versionId}”的哪个存档？", TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(combo);
        var prompt = new ThemedDialog { Title = "装载到存档", Content = panel, PrimaryButtonText = "装载", CloseButtonText = "取消", DefaultButton = DialogButton.Primary };
        _childPrompt = prompt;
        using var registration = ct.Register(() => Dispatcher.UIThread.Post(() => prompt.CloseWithResult(DialogResult.None)));
        try { var result = await prompt.ShowAsync(this); ct.ThrowIfCancellationRequested(); return result == DialogResult.Primary && combo.SelectedIndex >= 0 ? saves[combo.SelectedIndex].FolderName : null; }
        finally { _childPrompt = null; }
    }

    private async Task SaveAsAsync(ModrinthVersion version, ModrinthFile file, CancellationToken ct)
    {
        ContentDownloadDialogSession.ValidateFile(file);
        if (_kind != "modpack" && _session!.CompatibilityWarning(version) is { } warning && !await ConfirmAsync("版本不匹配", warning + "。仍要保存吗？", "仍要保存", ct)) return;
        IStorageFolder? start = null;
        if (_kind != "modpack" && !string.IsNullOrWhiteSpace(_versionId))
        {
            var dir = _session!.TargetDirectory();
            if (Directory.Exists(dir)) start = await StorageProvider.TryGetFolderFromPathAsync(dir);
        }
        var picked = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = "另存为", SuggestedFileName = file.Filename, SuggestedStartLocation = start, ShowOverwritePrompt = true });
        ct.ThrowIfCancellationRequested();
        if (picked is null) return;
        using var selectedFile = picked;
        var path = picked.TryGetLocalPath() ?? throw new NotSupportedException("请选择本地文件位置。");
        if (File.Exists(path)) throw new IOException("同名文件已存在，未覆盖。");
        var metadata = await _session!.ReadVersionAsync(version.ProjectId, version.Id, ct);
        var verified = metadata.Files.FirstOrDefault(f => f.Filename == file.Filename && f.Url == file.Url) ?? throw new InvalidDataException("文件已从版本中移除。");
        if (string.IsNullOrWhiteSpace(verified.Sha1)) throw new InvalidDataException("文件缺少 SHA1 校验值。");
        var temp = Path.Combine(Path.GetTempPath(), "starcloud-content-save-" + Guid.NewGuid().ToString("N") + Path.GetExtension(file.Filename));
        try
        {
            Info($"正在下载并校验：{file.Filename}…");
            await _host.DownloadFileAsync(file.Url, temp, verified.Sha1, ct);
            ct.ThrowIfCancellationRequested();
            if (_kind == "mod") ContentDownloadDialogSession.EnsureNoDuplicateMod(temp, Path.GetDirectoryName(path)!);
            // Copy across volumes via a sibling temporary file, then commit without overwriting.
            var staging = Path.Combine(Path.GetDirectoryName(path)!, ".starcloud-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                await using (var source = File.OpenRead(temp))
                await using (var target = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None)) await source.CopyToAsync(target, ct);
                ct.ThrowIfCancellationRequested();
                File.Move(staging, path, false);
            }
            finally { TryDelete(staging); }
            Info($"已保存到 {path}。");
        }
        finally { TryDelete(temp); }
    }

    private void DownloadBack_Click(object? sender, RoutedEventArgs e)
    {
        if (_operation is not null) return;
        if (DownloadResults.Children.Count == 0) { _ = SearchAsync(false); return; }
        _selected = null; DownloadDetail.IsVisible = false; DownloadBack.IsVisible = false;
        DownloadResults.IsVisible = true; DlSearchPanel.IsVisible = true; DlMore.IsVisible = _offset < _total; DlInfoBar.IsVisible = false;
    }
    private async void DlSearch_Click(object? sender, RoutedEventArgs e) => await SearchAsync(false);
    private async void DlSearch_KeyDown(object? sender, KeyEventArgs e) { if (e.Key == Key.Enter) { e.Handled = true; await SearchAsync(false); } }
    private async void DlMore_Click(object? sender, RoutedEventArgs e) => await SearchAsync(true);
    private async void DlRetry_Click(object? sender, RoutedEventArgs e) { if (_retry is { } retry) await retry(); }
    private void DlCancel_Click(object? sender, RoutedEventArgs e) { _operation?.Cancel(); _dependencyChoice?.TrySetResult(null); Info("正在取消，等待当前文件操作结束…"); }
    private void DepPromptCancel_Click(object? sender, RoutedEventArgs e) => _dependencyChoice?.TrySetResult(null);
    private void DepPromptSkip_Click(object? sender, RoutedEventArgs e) => _dependencyChoice?.TrySetResult(false);
    private void DepPromptAuto_Click(object? sender, RoutedEventArgs e) => _dependencyChoice?.TrySetResult(true);
    private void DlModrinth_Click(object? sender, RoutedEventArgs e)
    {
        if (_selected is not { } hit) return;
        var url = IsCurse
            ? hit.WebUrl ?? $"https://www.curseforge.com/minecraft/search?search={Uri.EscapeDataString(hit.Slug is { Length: > 0 } slug ? slug : hit.Title)}"
            : $"https://modrinth.com/project/{Uri.EscapeDataString(string.IsNullOrEmpty(hit.Slug) ? hit.ProjectId : hit.Slug)}";
        OpenUrl(url);
    }
    private void DlWiki_Click(object? sender, RoutedEventArgs e) { if (_selected is { } hit) OpenUrl($"https://search.mcmod.cn/s?key={Uri.EscapeDataString(hit.Title)}"); }
    private async void DlCopy_Click(object? sender, RoutedEventArgs e)
    {
        if (_selected is not { } hit) return;
        try { if (Clipboard is null) throw new NotSupportedException("系统剪贴板不可用。"); await Clipboard.SetTextAsync(hit.Title); Info("已复制名称。"); }
        catch (Exception ex) { Info($"复制失败：{ex.Message}", true); }
    }
    private void OpenUrl(string url) { try { PlatformShell.OpenUrl(url); } catch (Exception ex) { Info($"无法打开链接：{ex.Message}", true); } }
    private bool IsCurse => _source == ContentSourceIds.CurseForge;

    private void UpdateSourceChips()
    {
        DlSourceModrinth.Classes.Set("accent", !IsCurse);
        DlSourceCurseForge.Classes.Set("accent", IsCurse);
        DlSearch.PlaceholderText = $"在 {(IsCurse ? "CurseForge" : "Modrinth")} 搜索资源";
    }

    private async void DlSource_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string source } || source == _source) return;
        _source = source;
        if (_session is { } session) session.Source = source;
        UpdateSourceChips();
        if (_operation is null) await SearchAsync(false);
    }

    private void Info(string text, bool error = false) { DlInfoBarText.Text = text; DlInfoBarText.Foreground = error ? Brushes.OrangeRed : Foreground; DlInfoBar.IsVisible = true; }
    private static string Count(long value) => value >= 1_000_000 ? $"{value / 1_000_000d:0.#}M" : value >= 1000 ? $"{value / 1000d:0.#}K" : value.ToString();
    private static string Size(long value) => value >= 1024 * 1024 ? $"{value / 1024d / 1024d:0.##} MB" : $"{value / 1024d:0.#} KB";
    private static Version VersionKey(string value) => Version.TryParse(value, out var version) ? version : new Version(0, 0);
    private static string DisplayLoader(string value) => value switch
    {
        "neoforge" => "NeoForge", "fabric" => "Fabric", "forge" => "Forge", "quilt" => "Quilt",
        "legacyfabric" => "Legacy Fabric", "ornithe" => "Ornithe", "babric" => "Babric",
        "liteloader" => "LiteLoader", "optifine" => "OptiFine", "cleanroom" => "Cleanroom", "rift" => "Rift",
        _ => value,
    };
    private static void TryDelete(string path) { try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { } }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && DepPrompt.IsVisible) { _dependencyChoice?.TrySetResult(null); e.Handled = true; }
        base.OnKeyDown(e);
    }
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (_operation is not null)
        {
            e.Cancel = true; _closeWhenIdle = true; _operation.Cancel(); _dependencyChoice?.TrySetResult(null);
            _childPrompt?.CloseWithResult(DialogResult.None);
            Info("正在取消，完成当前文件操作后关闭…");
        }
        base.OnClosing(e);
    }
    protected override void OnClosed(EventArgs e)
    {
        _lifetime.Cancel(); _dependencyChoice?.TrySetResult(null);
        DlIcon.Source = null; foreach (var icon in _icons) icon.Dispose(); _icons.Clear();
        _lifetime.Dispose(); base.OnClosed(e);
    }
}
