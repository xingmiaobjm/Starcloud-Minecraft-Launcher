using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Starcloud.Core.Plugins.Market;

namespace Starcloud.App.Views.Dialogs;

/// <summary>
/// 管理插件市场仓库：增删仓库、改名、改地址、启用/停用。
/// 保存后由调用方持久化到 LauncherSettings.PluginMarketSources 并刷新市场。
/// </summary>
public sealed class MarketSourcesDialog : ThemedDialog
{
    private sealed class SourceRow
    {
        public required string Id { get; init; }
        public required CheckBox Enabled { get; init; }
        public required TextBox Name { get; init; }
        public required TextBox Url { get; init; }
        public required Border Host { get; init; }
    }

    private readonly StackPanel _rows = new() { Spacing = 8 };
    private readonly TextBlock _status = new() { FontSize = 11, TextWrapping = TextWrapping.Wrap, Foreground = Brushes.IndianRed };
    private readonly List<SourceRow> _items = [];

    public IReadOnlyList<PluginMarketSource>? Result { get; private set; }

    public static async Task<IReadOnlyList<PluginMarketSource>?> ShowAsync(
        Window owner,
        IReadOnlyList<PluginMarketSource> sources)
    {
        var dialog = new MarketSourcesDialog(sources);
        await dialog.ShowAsync(owner);
        return dialog.Result;
    }

    private MarketSourcesDialog(IReadOnlyList<PluginMarketSource> sources)
    {
        Title = "管理插件仓库";
        PrimaryButtonText = "保存";
        CloseButtonText = "取消";
        DefaultButton = DialogButton.Primary;
        MinWidth = 620;

        var hint = new TextBlock
        {
            Text = "每个仓库返回同一套 Starcloud 市场 JSON。多个仓库会并发拉取；同一插件按 id 去重并保留最高版本，单个仓库失败不影响其它仓库。",
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.7,
        };
        var header = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("34,150,*,64"),
            Margin = new Thickness(0, 6, 0, 0),
            Children =
            {
                Label("启用", 0),
                Label("仓库名称", 1),
                Label("地址（http/https）", 2),
            },
        };

        var list = new ScrollViewer
        {
            MaxHeight = 320,
            Content = _rows,
        };
        var add = new Button { Content = "添加仓库", HorizontalAlignment = HorizontalAlignment.Left };
        add.Click += (_, _) =>
        {
            AddRow(new PluginMarketSource { Id = NewId(), Name = "", Url = "", Enabled = true });
            _status.Text = "";
        };

        Content = new StackPanel
        {
            Spacing = 10,
            Margin = new Thickness(24, 10, 24, 8),
            Width = 600,
            Children = { hint, header, list, add, _status },
        };

        foreach (var source in sources)
            AddRow(source);
        if (_items.Count == 0)
            AddRow(PluginMarketSourceDefaults.CreateOfficial());

        PrimaryButtonClick += (_, e) =>
        {
            if (TryCollect(out var result, out var error))
            {
                Result = result;
                _status.Text = "";
            }
            else
            {
                _status.Text = error;
                e.Cancel = true;
            }
        };
    }

    private static TextBlock Label(string text, int column)
    {
        var label = new TextBlock { Text = text, FontSize = 11, Opacity = 0.65, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(label, column);
        return label;
    }

    private static string NewId() => "user-" + Guid.NewGuid().ToString("N")[..12];

    private void AddRow(PluginMarketSource source)
    {
        var enabled = new CheckBox { IsChecked = source.Enabled, VerticalAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(enabled, "启用该仓库");
        var name = new TextBox { Text = source.Name, MaxLength = 40, PlaceholderText = "仓库名称" };
        var url = new TextBox { Text = source.Url, PlaceholderText = "https://example.com/v1/plugins" };
        var remove = new Button { Content = "删除", Classes = { "subtle" }, VerticalAlignment = VerticalAlignment.Center };
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("34,150,*,64"),
            ColumnSpacing = 8,
            Children = { enabled, name, url, remove },
        };
        Grid.SetColumn(name, 1);
        Grid.SetColumn(url, 2);
        Grid.SetColumn(remove, 3);
        var host = new Border { Child = grid };
        var row = new SourceRow
        {
            Id = string.IsNullOrWhiteSpace(source.Id) ? NewId() : source.Id.Trim(),
            Enabled = enabled,
            Name = name,
            Url = url,
            Host = host,
        };
        remove.Click += (_, _) =>
        {
            _items.Remove(row);
            _rows.Children.Remove(host);
            _status.Text = "";
        };
        _items.Add(row);
        _rows.Children.Add(host);
    }

    private bool TryCollect(out IReadOnlyList<PluginMarketSource> result, out string error)
    {
        var list = new List<PluginMarketSource>();
        var idSet = new HashSet<string>(StringComparer.Ordinal);
        var urlSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in _items)
        {
            var name = row.Name.Text?.Trim() ?? "";
            var url = row.Url.Text?.Trim() ?? "";
            if (name.Length == 0 || url.Length == 0)
            {
                result = [];
                error = "每个仓库都需要填写名称和地址；不需要的仓库请点“删除”。";
                return false;
            }
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                result = [];
                error = $"仓库「{name}」的地址必须是有效的 http(s) URL。";
                return false;
            }
            if (!urlSet.Add(url.TrimEnd('/')))
            {
                result = [];
                error = $"仓库地址重复：{url}。请只保留一个。";
                return false;
            }
            var id = row.Id;
            if (!idSet.Add(id)) id = NewId();
            idSet.Add(id);
            list.Add(new PluginMarketSource
            {
                Id = id,
                Name = name,
                Url = url,
                Enabled = row.Enabled.IsChecked != false,
            });
        }
        result = list;
        error = "";
        return true;
    }
}
