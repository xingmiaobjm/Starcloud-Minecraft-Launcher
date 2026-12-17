using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Starcloud.App.Services;
using Starcloud.Core.Services;

namespace Starcloud.App.Views.Dialogs;

/// <summary>
/// 添加 .minecraft 文件夹：先选「手动选择 / 自动搜索」，选中目录后设置备注名再加入左侧列表。
/// </summary>
public sealed class AddDirectoryDialog : ThemedDialog
{
    private readonly StackPanel _chooser = new() { Spacing = 10 };
    private readonly StackPanel _searching = new() { Spacing = 10, IsVisible = false };
    private readonly StackPanel _naming = new() { Spacing = 10, IsVisible = false };
    private readonly ListBox _results = new() { MaxHeight = 260, MinHeight = 120 };
    private readonly TextBlock _searchStatus = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, Opacity = 0.7 };
    private readonly TextBlock _pathLabel = new() { FontSize = 11, TextWrapping = TextWrapping.Wrap, Opacity = 0.7 };
    private readonly TextBlock _namingStatus = new() { FontSize = 11, TextWrapping = TextWrapping.Wrap, Opacity = 0.7 };
    private readonly TextBox _name = new() { MaxLength = 64 };
    private CancellationTokenSource? _scan;
    private string _selectedPath = "";

    public static async Task ShowDialogAsync(Control owner)
    {
        var dialog = new AddDirectoryDialog();
        await dialog.ShowAsync(TopLevel.GetTopLevel(owner) as Window);
    }

    private AddDirectoryDialog()
    {
        Title = "添加 .minecraft 文件夹";
        CloseButtonText = "取消";
        MinWidth = 480;

        BuildChooser();
        BuildSearching();
        BuildNaming();

        Content = new StackPanel
        {
            Spacing = 12,
            Margin = new Thickness(24, 16, 24, 12),
            Children = { _chooser, _searching, _naming },
        };

        Closed += (_, _) =>
        {
            _scan?.Cancel();
            _scan?.Dispose();
        };
    }

    private void BuildChooser()
    {
        _chooser.Children.Add(new TextBlock
        {
            Text = "选择一个包含 versions 的 .minecraft 文件夹；添加后可在左侧列表中随时切换。",
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.7,
        });
        _chooser.Children.Add(ActionRow("手动选择文件夹", "从磁盘中选择一个目录", Manual_Click));
        _chooser.Children.Add(ActionRow("自动搜索本机 .minecraft", "扫描常见位置与磁盘", (_, _) =>
        {
            ShowStep(_searching);
            _ = StartSearchAsync();
        }));
    }

    private void BuildSearching()
    {
        _searching.Children.Add(_searchStatus);
        _searching.Children.Add(_results);
        _results.DoubleTapped += (_, _) => ChooseSelected();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(SmallButton("下一步", ChooseSelected, accent: true));
        buttons.Children.Add(SmallButton("重新搜索", () => _ = StartSearchAsync()));
        buttons.Children.Add(SmallButton("返回", () => ShowStep(_chooser)));
        _searching.Children.Add(buttons);
    }

    private void BuildNaming()
    {
        _naming.Children.Add(new TextBlock { Text = "设置备注名称", FontSize = 12, FontWeight = Avalonia.Media.FontWeight.Medium });
        _naming.Children.Add(_pathLabel);
        _naming.Children.Add(_name);
        _naming.Children.Add(_namingStatus);
        _name.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            _ = ConfirmAsync();
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(SmallButton("添加", () => _ = ConfirmAsync(), accent: true));
        buttons.Children.Add(SmallButton("返回", () => ShowStep(_chooser)));
        _naming.Children.Add(buttons);
    }

    private static Button ActionRow(string title, string subtitle, EventHandler<Avalonia.Interactivity.RoutedEventArgs> click)
    {
        var button = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(14, 10),
            Content = new StackPanel
            {
                Spacing = 3,
                Children =
                {
                    new TextBlock { Text = title, FontSize = 13, FontWeight = Avalonia.Media.FontWeight.Medium },
                    new TextBlock { Text = subtitle, FontSize = 11, Opacity = 0.6 },
                },
            },
        };
        button.Click += click;
        return button;
    }

    private static Button SmallButton(string text, Action click, bool accent = false)
    {
        var button = new Button { Content = text, MinWidth = 84 };
        if (accent) button.Classes.Add("accent");
        button.Click += (_, _) => click();
        return button;
    }

    private void ShowStep(StackPanel step)
    {
        _chooser.IsVisible = ReferenceEquals(step, _chooser);
        _searching.IsVisible = ReferenceEquals(step, _searching);
        _naming.IsVisible = ReferenceEquals(step, _naming);
    }

    private async void Manual_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        try
        {
            var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
            if (storage is null || !storage.CanPickFolder) return;
            var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "选择 .minecraft 文件夹", AllowMultiple = false,
            });
            if (folders.Count == 0) return;
            var path = folders[0].TryGetLocalPath();
            if (path is null) return;
            ShowNaming(path);
        }
        catch (Exception ex)
        {
            _searchStatus.Text = $"选择目录失败：{ex.Message}";
        }
    }

    private async Task StartSearchAsync()
    {
        _scan?.Cancel();
        _scan?.Dispose();
        _scan = new CancellationTokenSource();
        var token = _scan.Token;
        _searchStatus.Text = "正在搜索…";
        _results.ItemsSource = null;
        try
        {
            var found = new List<string>();
            await MinecraftFolderScanner.ScanAsync(
                found: c => Dispatcher.UIThread.Post(() =>
                {
                    if (token.IsCancellationRequested || found.Contains(c.Path, PlatformInfo.PathComparer)) return;
                    found.Add(c.Path);
                    _results.ItemsSource = found.ToList();
                }),
                status: s => Dispatcher.UIThread.Post(() =>
                {
                    if (!token.IsCancellationRequested) _searchStatus.Text = s;
                }),
                ct: token);
            if (!token.IsCancellationRequested)
                _searchStatus.Text = found.Count == 0 ? "没有找到其他 .minecraft 目录" : $"找到 {found.Count} 个目录，选中后点「下一步」";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested) _searchStatus.Text = $"搜索失败：{ex.Message}";
        }
    }

    private void ChooseSelected()
    {
        if (_results.SelectedItem is not string path) return;
        ShowNaming(path);
    }

    private void ShowNaming(string path)
    {
        _selectedPath = path;
        _namingStatus.Text = "";
        _pathLabel.Text = path;
        _name.Text = AppServices.Instance.GetDirectoryName(path);
        ShowStep(_naming);
        Dispatcher.UIThread.Post(() =>
        {
            _name.Focus();
            _name.SelectAll();
        });
    }

    private async Task ConfirmAsync()
    {
        if (string.IsNullOrWhiteSpace(_selectedPath)) return;
        var name = _name.Text?.Trim();
        if (string.IsNullOrEmpty(name)) name = AppServices.Instance.GetDirectoryName(_selectedPath);
        try
        {
            await AppServices.Instance.AddKnownDirectoryAsync(_selectedPath, name);
            CloseWithResult(DialogResult.Primary);
        }
        catch (Exception ex)
        {
            _namingStatus.Text = $"添加失败：{ex.Message}";
        }
    }
}

/// <summary>单行文本重命名弹窗（用于修改文件夹备注名）。</summary>
public sealed class DirectoryNameDialog : ThemedDialog
{
    private readonly TextBox _name;

    public string? Result { get; private set; }

    public static async Task<string?> ShowDialogAsync(Control owner, string title, string path, string initial)
    {
        var dialog = new DirectoryNameDialog(title, path, initial);
        await dialog.ShowAsync(TopLevel.GetTopLevel(owner) as Window);
        return dialog.Result;
    }

    private DirectoryNameDialog(string title, string path, string initial)
    {
        Title = title;
        PrimaryButtonText = "保存";
        CloseButtonText = "取消";
        DefaultButton = DialogButton.Primary;
        MinWidth = 420;

        _name = new TextBox { Text = initial, MaxLength = 64 };
        PrimaryButtonClick += (_, args) =>
        {
            var value = _name.Text?.Trim();
            if (string.IsNullOrEmpty(value)) { args.Cancel = true; return; }
            Result = value;
        };

        Content = new StackPanel
        {
            Spacing = 8,
            Margin = new Thickness(24, 14, 24, 8),
            Children =
            {
                new TextBlock { Text = path, FontSize = 11, TextWrapping = TextWrapping.Wrap, Opacity = 0.7 },
                _name,
            },
        };
        Opened += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            _name.Focus();
            _name.SelectAll();
        });
    }
}
