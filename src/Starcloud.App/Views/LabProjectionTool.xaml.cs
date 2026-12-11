using Avalonia.Controls;
using Avalonia;
using Avalonia.Controls.Primitives;
using Avalonia.Markup.Xaml;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Starcloud.App.Services;
using Starcloud.App.Services.Contracts;
using Starcloud.App.ViewModels;
using Starcloud.App.Views.Controls;
using Starcloud.App.Views.Dialogs;
using Starcloud.Core.Services;
using Starcloud.Core.Services.Lab;
using Starcloud.Core.Services.Projection;

namespace Starcloud.App.Views;

/// <summary>实验室的投影工坊工具：只在选中该分类时创建，离开即释放。</summary>
public partial class LabProjectionTool : UserControl
{
    private readonly ILabServices _lab;
    private ProjectionService? _projections;
    private ProjectionInfo? _current;
    private readonly SemaphoreSlim _readGate = new(1, 1);
    private bool _active, _busy, _canDelete;
    private int _loadRevision, _selectionRevision;
    private Func<Task>? _pendingAction;
    private CancellationTokenSource? _previewLoading;
    private readonly HashSet<string> _fullPreviewApproved = new(PlatformInfo.PathComparer);
    private const int PreviewSampleBudget = 20_000;
    private bool _previewSpaceLayout;
    private Vector _previousScrollOffset;
    private Thickness _previousScrollPadding;
    private Thickness _previousScrollMargin;
    private T Named<T>(string name) where T : Control => this.FindControl<T>(name)!;
    private static FilePickerFileType ProjectionType => new("Minecraft 投影") { Patterns = ["*.litematic", "*.nbt", "*.schematic", "*.schem"] };

    /// <summary>全屏预览需要页面根布局一起让步，由 LabPage 处理。</summary>
    public event Action<bool>? SpaceLayoutChanged;

    public LabProjectionTool() : this(new AppLabServices(AppServices.Instance)) { }

    public LabProjectionTool(ILabServices lab)
    {
        _lab = lab ?? throw new ArgumentNullException(nameof(lab));
        InitializeComponent();
        Named<ProjectionPreview>("VoxelPreview").SpaceModeChanged += SetPreviewSpaceLayout;
        Named<ProjectionPreview>("VoxelPreview").StatusChanged += message => Named<TextBlock>("PreviewStatus").Text = message;
        Named<ScrollViewer>("ToolScroll").SizeChanged += (_, _) => UpdatePreviewHeight();
        Loaded += async (_, _) =>
        {
            _active = true;
            if (!_busy) SetEditing(true);
            await RefreshAsync();
            if (_current is { } current) await ShowVoxelsAsync(current.FilePath);
        };
        Unloaded += (_, _) =>
        {
            _active = false;
            _loadRevision++;
            _selectionRevision++;
            _pendingAction = null;
            _previewLoading?.Cancel();
            Named<ProjectionPreview>("VoxelPreview").Suspend();
            Named<Border>("ConfirmPanel").IsVisible = false;
            if (_previewSpaceLayout) { _previewSpaceLayout = false; SpaceLayoutChanged?.Invoke(false); }
        };
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }
    private async Task RefreshAsync()
    {
        var revision = ++_loadRevision;
        try
        {
            var settings = await _lab.ReadSettingsAsync();
            var service = new ProjectionService(() => settings);
            var files = await Task.Run(service.List);
            if (!_active || revision != _loadRevision) return;
            _projections = service;
            var rows = files.Select(f => new ProjectionPageEntry(f.Path, Path.GetFileName(f.Path), f.SizeBytes, f.ModifiedAt.ToUniversalTime(), null)).ToArray();
            Named<TextBlock>("ProjectionDirectory").Text = service.Directories()[0];
            Named<ListBox>("ProjectionList").ItemsSource = rows;
            Named<StackPanel>("ProjectionEmpty").IsVisible = rows.Length == 0;
        }
        catch (Exception ex) { if (_active && revision == _loadRevision) Status($"投影列表无法读取：{ex.Message}"); }
    }
    private async Task ReadProjectionAsync(string path)
    {
        var revision = ++_selectionRevision;
        _previewLoading?.Cancel();
        Named<ProjectionPreview>("VoxelPreview").Clear();
        _current = null;
        Named<Border>("ProjectionDetailCard").IsVisible = false;
        await _readGate.WaitAsync();
        try
        {
            if (!_active || revision != _selectionRevision) return;
            Status("正在解析投影…");
            var info = await Task.Run(() => ProjectionReader.Read(path));
            if (!_active || revision != _selectionRevision) return;
            _current = info;
            Named<Border>("ProjectionDetailCard").IsVisible = true;
            Named<TextBlock>("ProjectionTitle").Text = info.Name;
            Named<TextBox>("NameBox").Text = info.Name;
            Named<TextBox>("AuthorBox").Text = info.Author;
            Named<TextBox>("DescriptionBox").Text = info.Description;
            Named<TextBlock>("ProjectionMetadata").Text = $"{info.FormatName} · 尺寸 {info.Size.X}×{info.Size.Y}×{info.Size.Z} · 区域 {info.RegionCount} · 非空气方块 {info.TotalBlocks:N0} · 调色板 {info.PaletteSize} 项\n{info.FilePath}";
            var editable = info.Format == ProjectionFormat.Litematic;
            Named<StackPanel>("MetadataEditor").IsEnabled = editable;
            Named<Button>("SaveMetadataButton").IsEnabled = editable;
            var convertible = ProjectionService.CanConvert(info.Format);
            Named<Button>("ConvertNbtButton").IsEnabled = convertible && info.Format != ProjectionFormat.StructureNbt;
            Named<Button>("ConvertLitematicButton").IsEnabled = convertible && info.Format != ProjectionFormat.Litematic;
            Named<Button>("ConvertSchemButton").IsEnabled = convertible && info.Format != ProjectionFormat.SpongeSchem;
            _canDelete = false;
            try
            {
                var settings = await _lab.ReadSettingsAsync();
                _canDelete = await Task.Run(() => new ProjectionPageWorkspace(settings).Scan().Entries
                    .Any(e => PlatformInfo.PathComparer.Equals(e.FilePath, info.FilePath)));
            }
            catch { /* 实例档案异常时保守禁用删除，不影响预览与转换 */ }
            Named<Button>("DeleteButton").IsEnabled = _canDelete;
            ToolTip.SetTip(Named<Button>("DeleteButton"), _canDelete ? "从磁盘删除此投影" : "只能删除当前游戏目录投影库中的文件");
            Named<ItemsControl>("BlockStatistics").ItemsSource = info.TopBlocks.Take(24).Select(b => $"{b.BlockId}　{b.Count:N0}（{b.Count / (double)Math.Max(1, info.TotalBlocks):P1}）").ToArray();
            Status(null);
        }
        catch (Exception ex) { if (_active && revision == _selectionRevision) Status($"解析投影失败：{ex.Message}"); }
        finally { _readGate.Release(); }
        if (_active && revision == _selectionRevision && _current is not null)
            await ShowVoxelsAsync(path);
    }

    private async Task ShowVoxelsAsync(string path, bool full = false)
    {
        _previewLoading?.Cancel();
        using var loading = new CancellationTokenSource();
        _previewLoading = loading;
        var revision = _selectionRevision;
        bool IsCurrent() => _active && revision == _selectionRevision && !loading.IsCancellationRequested;
        try
        {
            Named<TextBlock>("PreviewStatus").Text = "正在读取方块模型与贴图…";
            var settings = await _lab.ReadSettingsAsync();
            var engine = _lab.Engine;
            var budget = full || _fullPreviewApproved.Contains(path) ? int.MaxValue : PreviewSampleBudget;
            var data = await Task.Run(() => ProjectionPreviewData.Load(engine, settings, path, budget, loading.Token), loading.Token);
            if (!IsCurrent()) return;
            Named<TextBlock>("PreviewStatus").Text = data.Voxels.Unsupported ??
                $"{(data.Voxels.Truncated ? "抽样预览" : "完整预览")} · {data.Voxels.Blocks.Count:N0} 个方块 · {data.Assets.Textures.Count:N0} 张贴图 · {data.AssetSource ?? "本机未找到游戏资源"}";
            await Named<ProjectionPreview>("VoxelPreview").ShowAsync(data, loading.Token);
            if (!IsCurrent() || !data.Voxels.Truncated || full || _fullPreviewApproved.Contains(path)) return;
            var dialog = new ThemedDialog
            {
                Title = "投影较大",
                Content = new TextBlock
                {
                    Text = $"当前为抽样预览（{data.Voxels.Blocks.Count:N0} 个方块），完整投影有 {_current?.TotalBlocks ?? data.Voxels.Blocks.Count:N0} 个方块。加载完整投影可能需要一些时间，转动视角也可能卡顿。",
                    TextWrapping = TextWrapping.Wrap,
                    MaxWidth = 460,
                    Margin = new Thickness(24),
                },
                PrimaryButtonText = "加载完整投影",
                CloseButtonText = "保持抽样预览",
                DefaultButton = DialogButton.Close,
            };
            using var registration = loading.Token.Register(() => Avalonia.Threading.Dispatcher.UIThread.Post(() => dialog.Close()));
            if (await dialog.ShowAsync(TopLevel.GetTopLevel(this) as Window) != DialogResult.Primary || !IsCurrent()) return;
            _fullPreviewApproved.Add(path);
            await ShowVoxelsAsync(path, full: true);
        }
        catch (OperationCanceledException) when (loading.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (IsCurrent()) Named<TextBlock>("PreviewStatus").Text = $"3D 预览失败：{error.Message}";
        }
        finally { if (ReferenceEquals(_previewLoading, loading)) _previewLoading = null; }
    }

    private void SetPreviewSpaceLayout(bool on)
    {
        if (_previewSpaceLayout == on) return;
        _previewSpaceLayout = on;
        var scroll = Named<ScrollViewer>("ToolScroll");
        if (on)
        {
            _previousScrollOffset = scroll.Offset;
            _previousScrollPadding = scroll.Padding;
            _previousScrollMargin = scroll.Margin;
        }
        Named<Border>("ProjectionListCard").IsVisible = !on;
        Named<StackPanel>("ProjectionMetaBlock").IsVisible = !on;
        Named<StackPanel>("ProjectionStatBlock").IsVisible = !on;
        Named<TextBlock>("PreviewLabel").IsVisible = !on;
        Named<StackPanel>("SectionProjection").Spacing = on ? 0 : 16;
        Named<StackPanel>("ProjectionCardStack").Spacing = on ? 0 : 12;
        Named<Border>("ProjectionDetailCard").Padding = new Thickness(on ? 0 : 16);
        Named<Border>("ProjectionDetailCard").CornerRadius = new CornerRadius(on ? 0 : 16);
        scroll.Padding = on ? new Thickness(0) : _previousScrollPadding;
        scroll.Margin = on ? new Thickness(0) : _previousScrollMargin;
        scroll.VerticalScrollBarVisibility = on ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        SpaceLayoutChanged?.Invoke(on);
        UpdatePreviewHeight();
        scroll.Offset = on ? default : _previousScrollOffset;
    }

    private void UpdatePreviewHeight()
    {
        var scroll = Named<ScrollViewer>("ToolScroll");
        Named<ProjectionPreview>("VoxelPreview").Height = _previewSpaceLayout ? Math.Max(240, scroll.Bounds.Height - 2) : 380;
    }
    private async void Refresh_Click(object? sender, RoutedEventArgs e) { if (!_busy) await RefreshAsync(); }
    private async void Projection_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    { if (!_busy && Named<ListBox>("ProjectionList").SelectedItem is ProjectionPageEntry entry) await ReadProjectionAsync(entry.FilePath); }
    private async void OpenProjection_Click(object? sender, RoutedEventArgs e)
    {
        var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (storage is null) { Status("当前平台无法打开文件选择器。"); return; }
        try
        {
            var selected = await storage.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "打开 Minecraft 投影", AllowMultiple = false, FileTypeFilter = [ProjectionType] });
            if (selected.FirstOrDefault() is not { } file || !_active) return;
            if (!file.Path.IsFile) throw new IOException("请选择本地投影文件。");
            await ReadProjectionAsync(file.Path.LocalPath);
        }
        catch (Exception ex) { Status($"打开投影失败：{ex.Message}"); }
    }
    private void OpenDirectory_Click(object? sender, RoutedEventArgs e)
    {
        if (_projections is null) return;
        try { var dir = _projections.Directories()[0]; Directory.CreateDirectory(dir); PlatformShell.OpenDirectory(dir); }
        catch (Exception ex) { Status($"目录无法打开：{ex.Message}"); }
    }
    private void Reveal_Click(object? sender, RoutedEventArgs e)
    { if (_current is { } info) try { ProjectionPageWorkspace.Reveal(info.FilePath); } catch (Exception ex) { Status($"目录无法打开：{ex.Message}"); } }
    private void SaveMetadata_Click(object? sender, RoutedEventArgs e)
    {
        if (_current is not { Format: ProjectionFormat.Litematic } info || _busy) return;
        var name = Named<TextBox>("NameBox").Text?.Trim() ?? "";
        var author = Named<TextBox>("AuthorBox").Text?.Trim() ?? "";
        var description = Named<TextBox>("DescriptionBox").Text ?? "";
        Ask($"将名称、作者和描述写入此投影？方块数据保持原样。\n{info.FilePath}", async () =>
        {
            await Task.Run(() => ProjectionPageWorkspace.SaveMetadata(info, name, author, description));
            await ReadProjectionAsync(info.FilePath);
            Status($"元数据已写入 {info.FilePath}");
        });
    }
    private async void ConvertNbt_Click(object? sender, RoutedEventArgs e) => await ConvertAsync(ProjectionFormat.StructureNbt);
    private async void ConvertLitematic_Click(object? sender, RoutedEventArgs e) => await ConvertAsync(ProjectionFormat.Litematic);
    private async void ConvertSchem_Click(object? sender, RoutedEventArgs e) => await ConvertAsync(ProjectionFormat.SpongeSchem);
    private async Task ConvertAsync(ProjectionFormat target)
    {
        if (_current is not { } info || _busy || !ProjectionService.CanConvert(info.Format) || info.Format == target) return;
        var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (storage is null) { Status("当前平台无法选择保存位置。"); return; }
        try
        {
            var extension = target switch
            {
                ProjectionFormat.Litematic => "litematic",
                ProjectionFormat.StructureNbt => "nbt",
                ProjectionFormat.SpongeSchem => "schem",
                _ => throw new InvalidOperationException("目标格式不支持转换"),
            };
            var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions { Title = "另存投影", SuggestedFileName = Path.GetFileNameWithoutExtension(info.FilePath) + "." + extension, DefaultExtension = extension, FileTypeChoices = [new FilePickerFileType(extension) { Patterns = ["*." + extension] }] });
            if (file is null || !_active) return;
            if (!file.Path.IsFile) throw new IOException("请选择本地保存位置。");
            var destination = file.Path.LocalPath;
            async Task Write(bool overwrite) { await Task.Run(() => ProjectionPageWorkspace.Export(info, destination, target, overwrite)); await RefreshAsync(); Status($"已转换并保存：{destination}"); }
            if (File.Exists(destination)) Ask($"覆盖下列现有文件？源投影会保留。\n{destination}", () => Write(true));
            else await RunAsync(() => Write(false));
        }
        catch (Exception ex) { Status($"转换失败：{ex.Message}"); }
    }

    /// <summary>预览与删除放在同一处：只有当前游戏目录投影库中的文件才允许删除。</summary>
    private async void Delete_Click(object? sender, RoutedEventArgs e)
    {
        if (_current is not { } info || _busy || !_canDelete) return;
        var dialog = new ThemedDialog
        {
            Title = "删除投影",
            Content = new TextBlock
            {
                Text = $"删除「{info.Name}」？此操作不可撤销。\n\n{info.FilePath}",
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 520,
                Margin = new Thickness(24),
            },
            PrimaryButtonText = "确认删除",
            CloseButtonText = "取消",
            DefaultButton = DialogButton.Close,
        };
        if (await dialog.ShowAsync(TopLevel.GetTopLevel(this) as Window) != DialogResult.Primary || !_active || _busy) return;
        await RunAsync(async () =>
        {
            var settings = await _lab.ReadSettingsAsync();
            var workspace = new ProjectionPageWorkspace(settings);
            var entry = await Task.Run(() => workspace.Scan().Entries
                .FirstOrDefault(e => PlatformInfo.PathComparer.Equals(e.FilePath, info.FilePath)));
            if (entry is null) throw new InvalidOperationException("该文件不在当前游戏目录的投影库中，无法删除。");
            await workspace.DeleteAsync(entry);
            _current = null;
            _canDelete = false;
            _selectionRevision++;
            Named<ProjectionPreview>("VoxelPreview").Clear();
            Named<Border>("ProjectionDetailCard").IsVisible = false;
            await RefreshAsync();
            Status($"已删除 {info.FilePath}");
        });
    }
    private void Ask(string text, Func<Task> action)
    {
        _pendingAction = action; Named<TextBlock>("ConfirmText").Text = text; Named<Border>("ConfirmPanel").IsVisible = true; SetEditing(false);
    }
    private void SetEditing(bool enabled)
    { Named<StackPanel>("ProjectionToolbar").IsEnabled = enabled; Named<ListBox>("ProjectionList").IsEnabled = enabled; Named<WrapPanel>("DetailActions").IsEnabled = enabled; }
    private async Task RunAsync(Func<Task> action)
    {
        _busy = true; SetEditing(false);
        try { await action(); } catch (Exception ex) { Status($"操作失败：{ex.Message}"); }
        finally { _busy = false; if (_pendingAction is null) SetEditing(true); }
    }
    private void Cancel_Click(object? sender, RoutedEventArgs e) { _pendingAction = null; Named<Border>("ConfirmPanel").IsVisible = false; SetEditing(true); }
    private async void Confirm_Click(object? sender, RoutedEventArgs e)
    { if (_pendingAction is not { } action || _busy) return; _pendingAction = null; Named<Border>("ConfirmPanel").IsVisible = false; await RunAsync(action); }
    private void Status(string? message) { Named<TextBlock>("LabStatus").Text = message; Named<TextBlock>("LabStatus").IsVisible = !string.IsNullOrEmpty(message); }
}
