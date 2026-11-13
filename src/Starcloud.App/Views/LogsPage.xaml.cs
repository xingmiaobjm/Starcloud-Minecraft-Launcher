using Avalonia.Controls;

using System.Diagnostics;
using System.Text.RegularExpressions;
using Avalonia.Controls.Documents;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Threading;
using Starcloud.App.ViewModels;
using Starcloud.Core.Services;

namespace Starcloud.App.Views;

public partial class LogsPage : UserControl
{
    internal static bool OpenGameSourceOnNextLoad { get; set; }
    private static readonly Regex LinePattern = new(@"^(?<ts>\[[^\]]+\])\s*(?<cat>\[[^\]]+\])?\s*(?<msg>.*)$", RegexOptions.Compiled);
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private CancellationTokenSource? _lifetime;
    private bool _reading, _filling;
    private int _revision;
    private string? _stamp;
    private bool IsGame => this.FindControl<RadioButton>("GameSource")!.IsChecked == true;
    private sealed record LogChoice(string Path) { public override string ToString() => System.IO.Path.GetFileName(Path); }

    public LogsPage()
    {
        AvaloniaXamlLoader.Load(this);
        _timer.Tick += async (_, _) => await RefreshAsync();
        Loaded += async (_, _) =>
        {
            _lifetime?.Cancel();
            _lifetime = new();
            _stamp = null;
            if (OpenGameSourceOnNextLoad)
            {
                OpenGameSourceOnNextLoad = false;
                this.FindControl<RadioButton>("GameSource")!.IsChecked = true;
                this.FindControl<ComboBox>("GameLogCombo")!.IsVisible = true;
            }
            _timer.Start();
            await RefreshAsync();
        };
        Unloaded += (_, _) => { _timer.Stop(); _lifetime?.Cancel(); _revision++; };
    }

    private async void Source_Click(object? sender, RoutedEventArgs e)
    {
        _revision++;
        _stamp = null;
        this.FindControl<ComboBox>("GameLogCombo")!.IsVisible = IsGame;
        await RefreshAsync();
    }

    private async void GameLog_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_filling) return;
        _revision++;
        _stamp = null;
        await RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        if (_reading || _lifetime is null || _lifetime.IsCancellationRequested) return;
        _reading = true;
        var revision = _revision;
        var ct = _lifetime.Token;
        var isGame = IsGame;
        try
        {
            var files = await Task.Run(() =>
            {
                var dir = isGame ? LauncherPaths.GameLogsDir : LauncherPaths.LogsDir;
                if (!Directory.Exists(dir)) return Array.Empty<string>();
                return Directory.EnumerateFiles(dir, isGame ? "game-*.log" : "launcher*.log")
                    .OrderByDescending(File.GetLastWriteTimeUtc).Take(isGame ? 10 : 1).ToArray();
            }, ct);
            if (ct.IsCancellationRequested || revision != _revision) return;
            string? file;
            if (isGame)
            {
                var combo = this.FindControl<ComboBox>("GameLogCombo")!;
                var selected = (combo.SelectedItem as LogChoice)?.Path;
                var choices = (combo.ItemsSource as IEnumerable<LogChoice>)?.Select(c => c.Path);
                if (choices is null || !choices.SequenceEqual(files))
                {
                    _filling = true;
                    try
                    {
                        combo.ItemsSource = files.Select(p => new LogChoice(p)).ToArray();
                        combo.SelectedIndex = files.Length == 0 ? -1 : Math.Max(0, Array.IndexOf(files, selected));
                    }
                    finally { _filling = false; }
                }
                file = (combo.SelectedItem as LogChoice)?.Path;
            }
            else file = File.Exists(LauncherLog.CurrentFile) ? LauncherLog.CurrentFile : files.FirstOrDefault();
            if (file is null)
            {
                ShowText(isGame ? "（暂无游戏日志：启动一次游戏后这里会出现）" : "（暂无日志）");
                this.FindControl<TextBlock>("LogStatus")!.Text = "";
                return;
            }
            var result = await Task.Run(() => LauncherPageLogTail.Read(file, 400), ct);
            if (ct.IsCancellationRequested || revision != _revision || result.Stamp == _stamp) return;
            _stamp = result.Stamp;
            var scroll = this.FindControl<ScrollViewer>("LogScroll")!;
            var atBottom = scroll.Offset.Y >= scroll.Extent.Height - scroll.Viewport.Height - 24;
            RenderLines(result.Lines);
            this.FindControl<TextBlock>("LogStatus")!.Text = $"{file} · 最近 {result.Lines.Count} 行" + (result.Truncated ? " · 已限制读取日志尾部 256 KB" : "");
            if (atBottom) Dispatcher.UIThread.Post(scroll.ScrollToEnd, DispatcherPriority.Background);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            if (!ct.IsCancellationRequested && revision == _revision) ShowText($"读取日志失败：{ex.Message}");
        }
        finally
        {
            _reading = false;
            if (!ct.IsCancellationRequested && revision != _revision) await RefreshAsync();
        }
    }

    private void ShowText(string text)
    {
        var block = this.FindControl<SelectableTextBlock>("LogText")!;
        block.Inlines?.Clear();
        block.Text = text;
    }

    private void RenderLines(IReadOnlyList<string> lines)
    {
        var block = this.FindControl<SelectableTextBlock>("LogText")!;
        block.Text = null;
        block.Inlines ??= new InlineCollection();
        block.Inlines.Clear();
        foreach (var line in lines)
        {
            var match = LinePattern.Match(line);
            if (!match.Success) { block.Inlines.Add(new Run(line + "\n")); continue; }
            var category = match.Groups["cat"].Value;
            var upper = category.ToUpperInvariant();
            var color = upper.Contains("ERROR") || upper.Contains("FATAL") || upper.Contains("SEVERE") || category.Contains("错误")
                ? Brushes.IndianRed : upper.Contains("WARN") || category.Contains("警告") ? Brushes.DarkGoldenrod : Brushes.Gray;
            block.Inlines.Add(new Run(match.Groups["ts"].Value + " ") { Foreground = Brushes.DarkGray });
            if (category.Length > 0) block.Inlines.Add(new Run(category + " ") { Foreground = color });
            block.Inlines.Add(new Run(match.Groups["msg"].Value + "\n"));
        }
    }

    private void OpenDirectory_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            var directory = IsGame ? LauncherPaths.GameLogsDir : LauncherPaths.LogsDir;
            Directory.CreateDirectory(directory);
            Process.Start(new ProcessStartInfo(directory) { UseShellExecute = true });
        }
        catch (Exception ex) { this.FindControl<TextBlock>("LogStatus")!.Text = $"打开日志目录失败：{ex.Message}"; }
    }
}
