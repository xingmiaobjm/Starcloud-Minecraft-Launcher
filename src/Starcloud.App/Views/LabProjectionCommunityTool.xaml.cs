using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Starcloud.App.Services;
using Starcloud.Core.Services;
using Starcloud.Core.Services.Lab;

namespace Starcloud.App.Views;

/// <summary>
/// 实验室 · 投影社区：多源搜索 + Release 投影文件探测 + 一键下载到 .minecraft/schematics。
/// 源配置（GitHub 代理 / Token / 自定义 JSON 源）直接读写全局设置，保存后立即生效。
/// </summary>
public partial class LabProjectionCommunityTool : UserControl
{
    private readonly ProjectionCommunityService _community;
    private CancellationTokenSource? _search;
    private CancellationTokenSource? _download;
    private bool _active;

    private sealed record CommunityCard(CommunityProjection Item, IReadOnlyList<CommunityFile>? Files, bool ProbeFailed)
    {
        public string Name => Item.Name;
        public string FileBadge => Files is null ? (ProbeFailed ? "探测失败" : "未探测")
            : Files.Count > 0 ? $"{Files.Count} 个投影" : "无投影";
        public string Subtitle => string.Join(" · ", new[]
        {
            Item.Source,
            string.IsNullOrWhiteSpace(Item.Author) ? "" : Item.Author,
            Item.Stars > 0 ? $"★ {Item.Stars}" : "",
            Item.UpdatedAt == DateTime.MinValue ? "" : Item.UpdatedAt.ToString("yyyy-MM-dd"),
        }.Where(s => s.Length > 0));
        public string Description => string.IsNullOrWhiteSpace(Item.Description) ? "（无描述）" : Item.Description;
    }

    public LabProjectionCommunityTool()
    {
        _community = new ProjectionCommunityService(
            () => AppServices.Instance.Settings, AppServices.Instance.Download);
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            _active = true;
            LoadSourceSettings();
            UpdateSourceLabel();
            if (Named<ListBox>("ResultList").ItemCount == 0) await SearchAsync(forceRefresh: false);
        };
        Unloaded += (_, _) =>
        {
            _active = false;
            _search?.Cancel();
            _download?.Cancel();
        };
    }

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);

    private T Named<T>(string name) where T : Control => this.FindControl<T>(name)!;

    private void Status(string text) => Named<TextBlock>("StatusText").Text = text;

    private void UpdateSourceLabel()
    {
        var sources = string.Join(" / ", _community.SourceNames);
        Named<TextBlock>("SourceLabel").Text = $"源：{sources} · GitHub 通道：{_community.GitHub.CurrentBaseLabel}";
    }

    private async void Search_Click(object? sender, RoutedEventArgs e) => await SearchAsync(forceRefresh: false);

    private async void Refresh_Click(object? sender, RoutedEventArgs e) => await SearchAsync(forceRefresh: true);

    private async void Search_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        await SearchAsync(forceRefresh: false);
    }

    private async Task SearchAsync(bool forceRefresh)
    {
        if (_search is not null) return;
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        _search = cancellation;
        var ct = cancellation.Token;
        var list = Named<ListBox>("ResultList");
        SetBusy(true);
        Named<StackPanel>("EmptyPanel").IsVisible = false;
        try
        {
            var query = Named<TextBox>("SearchBox").Text?.Trim() ?? "";
            Status(forceRefresh ? "正在强制刷新社区列表…" : "正在搜索投影社区…");
            var (items, failedSources) = await _community.SearchAsync(query, forceRefresh, ct);
            UpdateSourceLabel();
            if (!_active || ct.IsCancellationRequested) return;

            Dictionary<string, List<CommunityFile>> probe = [];
            HashSet<string> probeFailed = [];
            if (items.Count > 0)
            {
                Named<ProgressBar>("Progress").IsVisible = true;
                var (files, failed) = await _community.ProbeFilesAsync(
                    items, maxProbe: 8, concurrency: 3,
                    progress: (done, total) => Dispatcher.UIThread.Post(() =>
                    {
                        if (!_active) return;
                        Named<ProgressBar>("Progress").Value = total == 0 ? 0 : done * 100.0 / total;
                        Status($"正在检查 Release 投影文件… {done}/{total}");
                    }), ct);
                probe = files;
                probeFailed = failed;
            }
            if (!_active || ct.IsCancellationRequested) return;

            var cards = new List<CommunityCard>();
            foreach (var item in items)
            {
                probe.TryGetValue(item.FullName, out var files);
                var failed = probeFailed.Contains(item.FullName);
                // 确认没有投影文件的仓库不再展示；未探测 / 探测失败的保留，避免额度耗尽时列表被误清空
                if (files is { Count: 0 } && !failed) continue;
                cards.Add(new CommunityCard(item, files, failed));
            }

            list.ItemsSource = cards;
            Named<StackPanel>("EmptyPanel").IsVisible = cards.Count == 0;
            Named<TextBlock>("ResultCount").Text = cards.Count == 0 ? "" : $"共 {cards.Count} 个";
            var hint = new List<string>();
            if (items.Count > 0 && cards.Count == 0) hint.Add($"找到 {items.Count} 个仓库，但最新 Release 里没有投影文件");
            if (failedSources.Count > 0) hint.Add($"{string.Join("、", failedSources)} 源暂时不可用");
            if (probeFailed.Count > 0) hint.Add($"{probeFailed.Count} 个仓库探测失败（可能是 API 额度或网络）");
            Status(hint.Count > 0 ? string.Join("；", hint) : cards.Count == 0 ? "没有匹配的投影资源。" : "选择结果查看可下载文件。");
            Named<TextBlock>("EmptyHint").Text = query.Length == 0
                ? "输入关键词搜索投影；GitHub 匿名接口每小时只有 60 次额度，可在下方「源设置」填入 Token。"
                : "换一个关键词试试；也可以先在「源设置」里配置代理或自定义源。";
        }
        catch (OperationCanceledException) { Status("搜索已取消或超时。"); }
        catch (Exception ex) { Status($"搜索失败：{ex.Message}"); }
        finally
        {
            _search = null;
            if (_active) SetBusy(false);
        }
    }

    private void SetBusy(bool busy)
    {
        Named<Button>("SearchButton").IsEnabled = !busy;
        Named<Button>("RefreshButton").IsEnabled = !busy;
        Named<ProgressBar>("Progress").IsVisible = busy;
        if (busy) Named<ProgressBar>("Progress").Value = 0;
    }

    private void Result_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (Named<ListBox>("ResultList").SelectedItem is not CommunityCard card) return;
        Named<Border>("DetailCard").IsVisible = true;
        Named<TextBlock>("DetailTitle").Text = card.Name;
        Named<TextBlock>("DetailDescription").Text = $"{card.Description}\n{card.Subtitle}";
        var files = card.Files ?? [];
        Named<ItemsControl>("FileList").ItemsSource = files;
        Named<TextBlock>("FileHint").Text = files.Count > 0
            ? $"下载目录：{ProjectionDirectory}"
            : card.ProbeFailed ? "Release 探测失败：可能是 GitHub API 额度耗尽或网络不可达，稍后重试或填入 Token。"
            : "该仓库的最新 Release 里没有 .litematic / .nbt / .schematic / .schem 文件。";
    }

    private string ProjectionDirectory =>
        Path.Combine(AppServices.Instance.Settings.DotMinecraft, "schematics");

    private async void Download_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: CommunityFile file } button || _download is not null) return;
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        _download = cancellation;
        button.IsEnabled = false;
        var original = button.Content;
        button.Content = "下载中…";
        try
        {
            var path = await _community.DownloadAsync(file, ProjectionDirectory, cancellation.Token);
            Status($"已下载：{path}");
            Named<TextBlock>("FileHint").Text = $"已保存到 {path}";
        }
        catch (OperationCanceledException) { Status("下载已取消或超时。"); }
        catch (Exception ex) { Status($"下载失败：{ex.Message}"); }
        finally
        {
            _download = null;
            button.Content = original;
            button.IsEnabled = true;
        }
    }

    private void OpenDirectory_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            var dir = ProjectionDirectory;
            Directory.CreateDirectory(dir);
            PlatformShell.OpenDirectory(dir);
        }
        catch (Exception ex) { Status($"目录无法打开：{ex.Message}"); }
    }

    private void LoadSourceSettings()
    {
        var settings = AppServices.Instance.Settings;
        Named<TextBox>("GithubApiBox").Text = settings.ProjectionGithubApi ?? "";
        Named<TextBox>("GithubTokenBox").Text = settings.ProjectionGithubToken ?? "";
        Named<TextBox>("CustomSourcesBox").Text = settings.ProjectionCustomSources ?? "";
    }

    private async void SaveSources_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            var api = Named<TextBox>("GithubApiBox").Text?.Trim() ?? "";
            var token = Named<TextBox>("GithubTokenBox").Text?.Trim() ?? "";
            var custom = Named<TextBox>("CustomSourcesBox").Text ?? "";
            await AppServices.Instance.SettingsStore.UpdateAsync(settings =>
            {
                settings.ProjectionGithubApi = api;
                settings.ProjectionGithubToken = token;
                settings.ProjectionCustomSources = custom;
            });
            UpdateSourceLabel();
            Named<TextBlock>("SourceSaveStatus").Text = "已保存，下一次搜索生效。";
        }
        catch (Exception ex)
        {
            Named<TextBlock>("SourceSaveStatus").Text = $"保存失败：{ex.Message}";
        }
    }
}
