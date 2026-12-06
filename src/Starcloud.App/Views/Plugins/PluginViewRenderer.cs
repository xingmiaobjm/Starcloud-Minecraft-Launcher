// 插件声明式视图渲染器（规范 2.0 §7）：PluginViewNode → Avalonia 控件树。
//
// 原则：
//  · 只画白名单里的节点，未知类型显示为文本而不是抛异常；
//  · 绑定与动作通过委托注入（宿主决定 storage/state/host 的数据来源与权限校验）；
//  · 不在这里做任何网络/文件访问，图片与列表数据都由宿主解析好传进来。

using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Starcloud.Core.Plugins;

namespace Starcloud.App.Views.Plugins;

/// <summary>渲染上下文：绑定解析 + 动作回调 + 可选图片解析。</summary>
public sealed class PluginViewContext
{
    /// <summary>解析 <c>storage.x / state.x / host.x / item.x</c>；返回空串表示无值。</summary>
    public Func<PluginViewBinding, string> Resolve { get; init; } = _ => "";

    /// <summary>执行视图动作（宿主按权限校验后调用能力或插件 handler）。</summary>
    public Action<PluginViewAction>? Invoke { get; init; }

    /// <summary>包内相对路径或 https 图片 → 可加载的地址；空表示不渲染图片。</summary>
    public Func<string, string?>? ResolveImage { get; init; }
}

public sealed class PluginViewRenderer
{
    private readonly PluginViewContext _context;

    public PluginViewRenderer(PluginViewContext? context = null) => _context = context ?? new PluginViewContext();

    public Control Render(PluginViewNode node) => Build(node);

    private Control Build(PluginViewNode node)
    {
        try
        {
            return node.Type switch
            {
                "stack" => BuildStack(node),
                "text" => BuildText(node),
                "button" => BuildButton(node),
                "badge" => BuildBadge(node),
                "divider" => BuildDivider(node),
                "link" => BuildLink(node),
                "code" => BuildCode(node),
                "progress" => BuildProgress(node),
                "toggle" => BuildToggle(node),
                "input" => BuildInput(node),
                "select" => BuildSelect(node),
                "list" => BuildList(node),
                "table" => BuildTable(node),
                "image" => BuildImage(node),
                _ => new TextBlock { Text = $"[{node.Type}]", FontSize = 12, Opacity = 0.6 },
            };
        }
        catch (Exception ex)
        {
            return new TextBlock { Text = $"视图渲染失败：{ex.Message}", FontSize = 12, Foreground = Brushes.OrangeRed };
        }
    }

    private Control BuildStack(PluginViewNode node)
    {
        var panel = new StackPanel
        {
            Orientation = string.Equals(node.Direction, "row", StringComparison.OrdinalIgnoreCase)
                ? Orientation.Horizontal
                : Orientation.Vertical,
            Spacing = node.Spacing > 0 ? node.Spacing : 8,
        };
        foreach (var child in node.Children) panel.Children.Add(Build(child));
        return panel;
    }

    private Control BuildText(PluginViewNode node)
    {
        var (size, weight) = node.Style switch
        {
            "title" => (20d, FontWeight.SemiBold),
            "caption" => (12d, FontWeight.Normal),
            "code" => (12d, FontWeight.Normal),
            _ => (14d, FontWeight.Normal),
        };
        return new TextBlock
        {
            Text = Value(node.Value),
            FontSize = size,
            FontWeight = weight,
            FontFamily = node.Style == "code" ? MonoFont : FontFamily.Default,
            TextWrapping = node.Wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
        };
    }

    private Control BuildButton(PluginViewNode node)
    {
        var button = new Button
        {
            Content = Value(node.Value),
            Padding = new Thickness(14, 6),
            CornerRadius = new CornerRadius(8),
            IsEnabled = node.Action is not null,
        };
        if (node.Action is { } action) button.Click += (_, _) => _context.Invoke?.Invoke(action);
        return button;
    }

    private Control BuildBadge(PluginViewNode node) => new Border
    {
        Background = new SolidColorBrush(Color.FromArgb(40, 255, 185, 0)),
        CornerRadius = new CornerRadius(6),
        Padding = new Thickness(8, 2),
        HorizontalAlignment = HorizontalAlignment.Left,
        Child = new TextBlock { Text = Value(node.Value), FontSize = 11 },
    };

    private static Control BuildDivider(PluginViewNode node) => new Border
    {
        Height = node.Height > 0 ? node.Height : 1,
        Background = new SolidColorBrush(Color.FromArgb(32, 255, 255, 255)),
        Margin = new Thickness(0, 4),
    };

    private Control BuildLink(PluginViewNode node)
    {
        var button = new Button
        {
            Content = string.IsNullOrEmpty(node.Value.Text) ? node.Href : Value(node.Value),
            Padding = new Thickness(0),
            Background = Brushes.Transparent,
            Foreground = new SolidColorBrush(Color.FromRgb(0x4C, 0xA3, 0xFF)),
        };
        if (node.Action is { } action) button.Click += (_, _) => _context.Invoke?.Invoke(action);
        return button;
    }

    private Control BuildCode(PluginViewNode node) => new Border
    {
        Background = new SolidColorBrush(Color.FromArgb(24, 255, 255, 255)),
        CornerRadius = new CornerRadius(8),
        Padding = new Thickness(10),
        Child = new SelectableTextBlock
        {
            Text = Value(node.Value),
            FontFamily = MonoFont,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
        },
    };

    private static Control BuildProgress(PluginViewNode node) => new ProgressBar
    {
        Minimum = 0,
        Maximum = 100,
        Value = Math.Clamp(node.Progress, 0, 100),
        Height = node.Height > 0 ? node.Height : 6,
        ShowProgressText = false,
    };

    private Control BuildToggle(PluginViewNode node)
    {
        var value = node.Bind is null ? "" : _context.Resolve(node.Bind);
        return new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children =
            {
                new CheckBox { IsChecked = value is "true" or "1" or "on", IsHitTestVisible = false },
                new TextBlock { Text = Value(node.Value), VerticalAlignment = VerticalAlignment.Center },
            },
        };
    }

    private Control BuildInput(PluginViewNode node)
    {
        var value = node.Bind is null ? "" : _context.Resolve(node.Bind);
        return new TextBox
        {
            Text = value,
            Watermark = node.Placeholder,
            AcceptsReturn = node.Multiline,
            IsReadOnly = true,   // v1：只读展示，写回需要宿主确认权限与落盘策略
            TextWrapping = node.Multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
            MinHeight = node.Height > 0 ? node.Height : double.NaN,
        };
    }

    private Control BuildSelect(PluginViewNode node)
    {
        var value = node.Bind is null ? "" : _context.Resolve(node.Bind);
        var combo = new ComboBox { IsEnabled = false };
        foreach (var option in node.Options) combo.Items.Add(option);
        combo.SelectedIndex = Array.IndexOf(node.Options, value);
        return combo;
    }

    private Control BuildList(PluginViewNode node)
    {
        var panel = new StackPanel { Spacing = node.Spacing > 0 ? node.Spacing : 6 };
        foreach (var item in ResolveItems(node))
        {
            var row = new TextBlock
            {
                Text = item,
                FontSize = 13,
                TextWrapping = TextWrapping.Wrap,
            };
            panel.Children.Add(row);
        }
        if (panel.Children.Count == 0)
            panel.Children.Add(new TextBlock { Text = "（空）", FontSize = 12, Opacity = 0.6 });
        return panel;
    }

    private Control BuildTable(PluginViewNode node)
    {
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions(string.Join(",", node.Columns.Select(_ => "*"))),
            RowDefinitions = new RowDefinitions("Auto"),
        };
        for (var c = 0; c < node.Columns.Length; c++)
        {
            var header = new TextBlock
            {
                Text = node.Columns[c],
                FontSize = 12,
                FontWeight = FontWeight.SemiBold,
                Margin = new Thickness(0, 0, 12, 4),
            };
            Grid.SetColumn(header, c);
            grid.Children.Add(header);
        }
        var rows = ResolveItems(node);
        for (var r = 0; r < rows.Count; r++)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var cells = rows[r].Split('|');
            for (var c = 0; c < node.Columns.Length; c++)
            {
                var cell = new TextBlock
                {
                    Text = c < cells.Length ? cells[c] : "",
                    FontSize = 12,
                    Margin = new Thickness(0, 0, 12, 2),
                };
                Grid.SetRow(cell, r + 1);
                Grid.SetColumn(cell, c);
                grid.Children.Add(cell);
            }
        }
        return grid;
    }

    private Control BuildImage(PluginViewNode node)
    {
        var source = _context.ResolveImage?.Invoke(node.Source);
        if (string.IsNullOrWhiteSpace(source))
            return new TextBlock { Text = node.Source, FontSize = 11, Opacity = 0.6 };
        return new Image
        {
            Source = new Avalonia.Media.Imaging.Bitmap(source),
            Stretch = Stretch.Uniform,
            MaxHeight = node.Height > 0 ? node.Height : 240,
        };
    }

    private List<string> ResolveItems(PluginViewNode node)
    {
        var items = new List<string>();
        if (node.ItemsBind is null) return items;
        var raw = _context.Resolve(node.ItemsBind);
        if (string.IsNullOrWhiteSpace(raw)) return items;
        try
        {
            using var document = JsonDocument.Parse(raw);
            if (document.RootElement.ValueKind != JsonValueKind.Array) return items;
            foreach (var element in document.RootElement.EnumerateArray())
            {
                items.Add(element.ValueKind == JsonValueKind.String
                    ? element.GetString() ?? ""
                    : element.ValueKind == JsonValueKind.Object
                        ? string.Join(" | ", element.EnumerateObject().Select(p => p.Value.ToString()))
                        : element.ToString());
            }
        }
        catch (JsonException)
        {
            items.Add(raw);
        }
        return items;
    }

    private string Value(PluginViewValue value) =>
        value.Bind is null ? value.Text : _context.Resolve(value.Bind);

    private static readonly FontFamily MonoFont = new("Consolas,Menlo,monospace");
}
