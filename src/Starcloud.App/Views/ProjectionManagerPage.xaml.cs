using Avalonia.Controls;

namespace Starcloud.App.Views;

public partial class ProjectionManagerPage : UserControl
{
    private Starcloud.App.ViewModels.ProjectionPageWorkspace? _workspace;
    private Starcloud.App.ViewModels.ProjectionPageScan? _scan;
    private bool _busy;
    private int _revision;
    private PendingOperation? _pending;
    private sealed record PendingOperation(Starcloud.App.ViewModels.ProjectionPageEntry Source, Starcloud.App.ViewModels.ProjectionPageTarget? Target, bool Delete);
    private T Named<T>(string name) where T : Control => this.FindControl<T>(name)!;
    private Starcloud.App.ViewModels.ProjectionPageEntry? Selected => Named<ListBox>("ProjectionList").SelectedItem as Starcloud.App.ViewModels.ProjectionPageEntry;
    private Starcloud.App.ViewModels.ProjectionPageTarget? Target => Named<ComboBox>("TargetCombo").SelectedItem as Starcloud.App.ViewModels.ProjectionPageTarget;
    public ProjectionManagerPage()
    {
        Avalonia.Markup.Xaml.AvaloniaXamlLoader.Load(this);
        Loaded += async (_, _) => await RefreshAsync();
        Unloaded += (_, _) => { _revision++; _pending = null; Named<Border>("ConfirmPanel").IsVisible = false; };
    }
    private async Task RefreshAsync(string? status = null)
    {
        var revision = ++_revision;
        var selectedPath = Selected?.FilePath;
        var targetId = Target?.VersionId;
        _busy = true;
        UpdateButtons();
        try
        {
            var settings = await Starcloud.App.Services.AppServices.Instance.ReadSettingsAsync();
            var workspace = new Starcloud.App.ViewModels.ProjectionPageWorkspace(settings);
            var scan = await Task.Run(workspace.Scan);
            if (revision != _revision) return;
            _workspace = workspace; _scan = scan;
            Named<ComboBox>("TargetCombo").ItemsSource = scan.Targets;
            Named<ComboBox>("TargetCombo").SelectedItem = scan.Targets.FirstOrDefault(t => t.VersionId == targetId) ?? scan.Targets.FirstOrDefault();
            ApplyFilter(selectedPath);
            SetStatus((status ?? $"找到 {scan.Entries.Count} 个投影") + (scan.Warnings.Count == 0 ? "" : Environment.NewLine + string.Join(Environment.NewLine, scan.Warnings)));
        }
        catch (Exception ex) { if (revision == _revision) { _scan = null; Named<ListBox>("ProjectionList").ItemsSource = null; SetStatus($"扫描失败：{ex.Message}"); } }
        finally { if (revision == _revision) { _busy = false; UpdateButtons(); } }
    }
    private void ApplyFilter(string? selectedPath = null)
    {
        if (_scan is null) return;
        var location = (Named<ComboBox>("LocationFilter").SelectedItem as ComboBoxItem)?.Tag?.ToString();
        var format = (Named<ComboBox>("FormatFilter").SelectedItem as ComboBoxItem)?.Tag?.ToString();
        var entries = Starcloud.App.ViewModels.ProjectionPageWorkspace.Filter(_scan.Entries, Named<TextBox>("SearchBox").Text, location == "all" ? null : location, format == "all" ? null : format).ToArray();
        selectedPath ??= Selected?.FilePath;
        Named<ListBox>("ProjectionList").ItemsSource = entries;
        Named<ListBox>("ProjectionList").SelectedItem = entries.FirstOrDefault(e => Starcloud.Core.Services.PlatformInfo.PathComparer.Equals(e.FilePath, selectedPath));
        Named<TextBlock>("EmptyText").IsVisible = entries.Length == 0;
        Named<TextBlock>("EmptyText").Text = _scan.Entries.Count == 0 ? "没有找到投影文件" : "没有符合筛选条件的投影";
        UpdateButtons();
    }
    private void UpdateButtons()
    {
        if (this.FindControl<Button>("CopyButton") is null) return;
        var editable = !_busy && _pending is null;
        var selected = Selected is not null;
        Named<Button>("RefreshButton").IsEnabled = editable;
        Named<ListBox>("ProjectionList").IsEnabled = editable;
        Named<ComboBox>("TargetCombo").IsEnabled = editable;
        Named<TextBox>("SearchBox").IsEnabled = editable;
        Named<ComboBox>("LocationFilter").IsEnabled = editable;
        Named<ComboBox>("FormatFilter").IsEnabled = editable;
        Named<Button>("CopyButton").IsEnabled = editable && selected && Target is not null;
        Named<Button>("MoveButton").IsEnabled = editable && selected && Target is not null && !Starcloud.Core.Services.PlatformInfo.PathComparer.Equals(Path.GetDirectoryName(Selected!.FilePath), Target.Directory);
        Named<Button>("RevealButton").IsEnabled = editable && selected;
        Named<Button>("DeleteButton").IsEnabled = editable && selected;
        Named<Button>("OpenTargetButton").IsEnabled = editable && Target is not null;
        Named<Border>("SelectionHint").IsVisible = !selected;
        Named<TextBlock>("TargetPath").Text = Target?.Directory ?? "";
    }
    private async Task<Starcloud.App.ViewModels.ProjectionPageWorkspace> CurrentWorkspaceAsync()
    {
        var latest = new Starcloud.App.ViewModels.ProjectionPageWorkspace(await Starcloud.App.Services.AppServices.Instance.ReadSettingsAsync());
        if (_workspace is null || !Starcloud.Core.Services.PlatformInfo.PathComparer.Equals(latest.Root, _workspace.Root))
            throw new InvalidOperationException("当前游戏目录已改变，请刷新投影列表。");
        return latest;
    }
    private async Task ExecuteAsync(Starcloud.App.ViewModels.ProjectionPageEntry source, Starcloud.App.ViewModels.ProjectionPageTarget? target, bool move, bool delete)
    {
        _busy = true; UpdateButtons();
        try
        {
            var workspace = await CurrentWorkspaceAsync();
            string message;
            if (delete) { await workspace.DeleteAsync(source); message = $"已删除「{source.Name}」"; }
            else { var path = await workspace.TransferAsync(source, target!, move); message = $"已{(move ? "移动" : "复制")}到 {path}"; }
            await RefreshAsync(message);
        }
        catch (Exception ex) { SetStatus($"操作失败：{ex.Message}"); }
        finally { _busy = false; UpdateButtons(); }
    }
    private void SetStatus(string message) => Named<TextBlock>("StatusText").Text = message;
    private async void Refresh_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => await RefreshAsync();
    private void Filter_Changed(object? sender, TextChangedEventArgs e) { if (!_busy) ApplyFilter(); }
    private void Filter_SelectionChanged(object? sender, SelectionChangedEventArgs e) { if (!_busy && _scan is not null) ApplyFilter(); }
    private void Projection_SelectionChanged(object? sender, SelectionChangedEventArgs e) => UpdateButtons();
    private void Target_SelectionChanged(object? sender, SelectionChangedEventArgs e) => UpdateButtons();
    private async void Copy_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e) { if (!_busy && Selected is { } source && Target is { } target) await ExecuteAsync(source, target, false, false); }
    private void Move_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e) { if (Selected is { } source && Target is { } target) Ask(new(source, target, false)); }
    private void Delete_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e) { if (Selected is { } source) Ask(new(source, null, true)); }
    private void Ask(PendingOperation operation)
    {
        if (_busy) return;
        _pending = operation;
        Named<TextBlock>("ConfirmText").Text = operation.Delete ? $"删除「{operation.Source.Name}」？此操作不可撤销。\n{operation.Source.FilePath}" : $"将「{operation.Source.Name}」移动到下列目录？成功复制后会删除原位置的文件。\n来源：{operation.Source.FilePath}\n目标：{operation.Target!.Directory}";
        Named<Button>("ConfirmButton").Content = operation.Delete ? "确认删除" : "确认移动";
        Named<Border>("ConfirmPanel").IsVisible = true; UpdateButtons();
    }
    private void Cancel_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e) { _pending = null; Named<Border>("ConfirmPanel").IsVisible = false; UpdateButtons(); }
    private async void Confirm_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_pending is not { } pending || _busy) return;
        _pending = null; Named<Border>("ConfirmPanel").IsVisible = false;
        await ExecuteAsync(pending.Source, pending.Target, !pending.Delete, pending.Delete);
    }
    private void Reveal_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (Selected is not { } selected) return;
        try { Starcloud.App.ViewModels.ProjectionPageWorkspace.Reveal(selected.FilePath); } catch (Exception ex) { SetStatus($"打开失败：{ex.Message}"); }
    }
    private async void OpenTarget_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (Target is not { } target) return;
        try
        {
            var workspace = await CurrentWorkspaceAsync();
            var actual = await Task.Run(() => workspace.Targets().FirstOrDefault(t => t.VersionId == target.VersionId));
            if (actual is null || !Starcloud.Core.Services.PlatformInfo.PathComparer.Equals(actual.Directory, target.Directory)) throw new IOException("目标已改变，请刷新。");
            Directory.CreateDirectory(actual.Directory);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(actual.Directory) { UseShellExecute = true });
        }
        catch (Exception ex) { SetStatus($"打开目标目录失败：{ex.Message}"); }
    }
}
