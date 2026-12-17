using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Starcloud.Core.Services;

namespace Starcloud.App.Views.Dialogs;

/// <summary>整合包导出：格式、元数据、导出目录与高级选项，写盘前可随时取消。</summary>
public sealed class ModPackExportDialog : ThemedDialog
{
    private readonly ModPackExportService _export;
    private readonly string _gameRoot;
    private readonly string _gameVersion;
    private readonly IReadOnlyDictionary<string, string> _dependencies;
    private readonly List<CheckBox> _dirChecks = [];
    private readonly ComboBox _format = new()
    {
        ItemsSource = new[] { "Modrinth (.mrpack)", "CurseForge (.zip)", "MultiMC / Prism (.zip)" },
        SelectedIndex = 0,
        HorizontalAlignment = HorizontalAlignment.Stretch,
    };
    private readonly TextBox _name = new();
    private readonly TextBox _version = new() { Text = "1.0.0" };
    private readonly TextBox _author = new();
    private readonly TextBox _description = new() { AcceptsReturn = true, MinHeight = 60, TextWrapping = TextWrapping.Wrap };
    private readonly TextBox _excludes = new() { AcceptsReturn = true, MinHeight = 60, Watermark = "每行一条，例如 *.log 或 config/secret.txt" };
    private readonly CheckBox _includeSettings = new() { Content = "包含 options.txt / servers.dat 等实例设置", IsChecked = true };
    private readonly CheckBox _unresolved = new() { Content = "反查不到来源的文件打包进 overrides", IsChecked = true };
    private readonly TextBlock _status = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, Opacity = 0.75 };
    private bool _busy;
    private CancellationTokenSource? _cts;

    public string? OutputPath { get; private set; }
    public ExportResult? Result { get; private set; }

    public ModPackExportDialog(
        ModPackExportService export, string gameRoot, string defaultName,
        string gameVersion, IReadOnlyDictionary<string, string> dependencies)
    {
        _export = export;
        _gameRoot = gameRoot;
        _gameVersion = gameVersion;
        _dependencies = dependencies;
        Title = "导出整合包";
        PrimaryButtonText = "导出…";
        CloseButtonText = "取消";
        DefaultButton = DialogButton.Primary;
        PrimaryButtonClick += OnPrimaryClick;
        Closing += (_, _) => _cts?.Cancel();
        Content = BuildContent(defaultName);
    }

    private Control BuildContent(string defaultName)
    {
        var panel = new StackPanel { Spacing = 12, Margin = new Thickness(20, 8, 20, 0), Width = 620 };
        panel.Children.Add(Hint("命中 Modrinth / CurseForge 的文件写成下载索引，未识别的文件按所选格式打进包内。"));
        panel.Children.Add(Field("格式", _format));

        var meta = new Grid { ColumnDefinitions = new ColumnDefinitions("*,160"), ColumnSpacing = 8 };
        _name.Text = defaultName;
        _name.Watermark = "整合包名称";
        meta.Children.Add(Field("名称", _name));
        var version = Field("版本", _version);
        Grid.SetColumn(version, 1);
        meta.Children.Add(version);
        panel.Children.Add(meta);

        var author = Field("作者", _author);
        _author.Watermark = "可选";
        panel.Children.Add(author);
        panel.Children.Add(Field("描述", _description));

        var dirs = _export.DiscoverDirs(_gameRoot);
        var dirPanel = new WrapPanel { ItemSpacing = 14, LineSpacing = 4 };
        foreach (var dir in dirs)
        {
            var check = new CheckBox
            {
                Content = dir.FileCount > 0 ? $"{dir.Name} ({dir.FileCount})" : dir.Name,
                IsEnabled = dir.FileCount > 0,
                IsChecked = dir.IsStandard && dir.FileCount > 0,
                Tag = dir.Name,
            };
            ToolTip.SetTip(check, $"{dir.FileCount} 个文件，{FormatSize(dir.SizeBytes)}" + (dir.Hint is { } hint ? $"；{hint}" : ""));
            _dirChecks.Add(check);
            dirPanel.Children.Add(check);
        }
        panel.Children.Add(Field("导出目录", dirPanel));
        panel.Children.Add(_includeSettings);
        panel.Children.Add(_unresolved);
        panel.Children.Add(Field("排除规则", _excludes));
        panel.Children.Add(_status);

        return new ScrollViewer
        {
            Content = panel,
            MaxHeight = 560,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
        };
    }

    private static Control Field(string label, Control input)
    {
        var panel = new StackPanel { Spacing = 4 };
        panel.Children.Add(new TextBlock { Text = label, FontSize = 12, Opacity = 0.75 });
        panel.Children.Add(input);
        return panel;
    }

    private static TextBlock Hint(string text) =>
        new() { Text = text, FontSize = 12, TextWrapping = TextWrapping.Wrap, Opacity = 0.7 };

    private async void OnPrimaryClick(object? sender, DialogButtonClickEventArgs e)
    {
        e.Cancel = true; // 成功时由导出流程显式关闭，失败则留在对话框内提示。
        if (_busy) return;
        var name = _name.Text?.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            _status.Text = "请填写整合包名称。";
            return;
        }
        var dirs = _dirChecks.Where(c => c.IsChecked == true).Select(c => (string)c.Tag!).ToArray();
        if (dirs.Length == 0)
        {
            _status.Text = "至少选择一个有内容的导出目录。";
            return;
        }
        var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (storage is null)
        {
            _status.Text = "无法打开文件选择器。";
            return;
        }
        var format = (ModPackExportFormat)Math.Max(0, _format.SelectedIndex);
        var extension = format == ModPackExportFormat.Modrinth ? "mrpack" : "zip";
        var versionId = string.IsNullOrWhiteSpace(_version.Text) ? "1.0.0" : _version.Text.Trim();
        IStorageFile? file;
        try
        {
            file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "导出整合包",
                SuggestedFileName = $"{Sanitize(name)}-{versionId}.{extension}",
                DefaultExtension = extension,
                FileTypeChoices =
                [
                    new FilePickerFileType(format == ModPackExportFormat.Modrinth ? "Modrinth 整合包" : "Zip 压缩包")
                    {
                        Patterns = [$"*.{extension}"],
                    },
                ],
                ShowOverwritePrompt = true,
            });
        }
        catch (Exception error)
        {
            _status.Text = $"无法选择导出位置：{error.Message}";
            return;
        }
        if (file is null) return;
        var target = file.TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(target))
        {
            _status.Text = "仅支持导出到本地磁盘。";
            return;
        }

        _busy = true;
        IsPrimaryButtonEnabled = false;
        _status.Text = "准备导出…";
        _cts = new CancellationTokenSource();
        try
        {
            var request = new ExportRequest(_gameRoot, target, name, _gameVersion, _dependencies, dirs)
            {
                Format = format,
                VersionId = versionId,
                Author = _author.Text?.Trim() ?? "",
                Description = _description.Text?.Trim() ?? "",
                ExcludeRules = ParseRules(_excludes.Text),
                IncludeGameSettings = _includeSettings.IsChecked == true,
                UnresolvedAsOverrides = _unresolved.IsChecked == true,
            };
            var progress = new Progress<string>(text => _status.Text = text);
            Result = await _export.ExportAsync(request, progress, _cts.Token);
            OutputPath = target;
            _status.Text = $"已导出：{Result.DownloadableFiles} 个下载项 + {Result.OverriddenFiles} 个内置文件"
                + (Result.LoaderWarning is { } warning ? $"；{warning}" : "");
            CloseWithResult(DialogResult.Primary);
        }
        catch (OperationCanceledException)
        {
            _status.Text = "已取消导出。";
        }
        catch (Exception error)
        {
            _status.Text = $"导出失败：{error.Message}";
        }
        finally
        {
            _busy = false;
            IsPrimaryButtonEnabled = true;
            _cts?.Dispose();
            _cts = null;
        }
    }

    private static string[] ParseRules(string? text) =>
        string.IsNullOrWhiteSpace(text)
            ? []
            : text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static string Sanitize(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = name.Select(c => invalid.Contains(c) ? '_' : c).ToArray();
        return new string(chars);
    }

    private static string FormatSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
        return unit == 0 ? $"{bytes} B" : $"{value:0.#} {units[unit]}";
    }
}
