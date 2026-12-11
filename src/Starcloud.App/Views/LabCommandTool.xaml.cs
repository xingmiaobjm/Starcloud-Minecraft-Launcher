using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Starcloud.Core.Services.Lab;

namespace Starcloud.App.Views;

/// <summary>
/// 实验室 · 指令助手：把 CommandHelper 的模板库渲染成表单，实时装配命令并做括号 / 引号体检。
/// Nova 的 generate_command 工具与本页共用同一份模板。
/// </summary>
public partial class LabCommandTool : UserControl
{
    private const string AllCategories = "全部";
    private readonly Dictionary<string, TextBox> _inputs = new(StringComparer.OrdinalIgnoreCase);
    private CommandTemplate? _template;
    private bool _updating;

    public LabCommandTool()
    {
        InitializeComponent();
        var categories = new List<string> { AllCategories };
        categories.AddRange(CommandHelper.Categories);
        var box = Named<ComboBox>("CategoryBox");
        box.ItemsSource = categories;
        box.SelectedIndex = 0;
    }

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);

    private T Named<T>(string name) where T : Control => this.FindControl<T>(name)!;

    private void Category_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (Named<ComboBox>("CategoryBox").SelectedItem is not string category) return;
        var templates = category == AllCategories
            ? CommandHelper.Templates
            : CommandHelper.Templates.Where(t => t.Category == category).ToList();
        var list = Named<ListBox>("TemplateList");
        list.ItemsSource = templates;
        if (templates.Count > 0) list.SelectedIndex = 0;
    }

    private void Template_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (Named<ListBox>("TemplateList").SelectedItem is not CommandTemplate template) return;
        _template = template;
        Named<TextBlock>("TemplateTitle").Text = $"{template.Category} · {template.Name}";
        Named<TextBlock>("TemplateNote").Text = template.Note;
        Named<TextBlock>("TemplateNote").IsVisible = template.Note.Length > 0;
        BuildParamForm(template);
        Rebuild();
    }

    private void BuildParamForm(CommandTemplate template)
    {
        var host = Named<StackPanel>("ParamHost");
        host.Children.Clear();
        _inputs.Clear();
        foreach (var param in template.Params)
        {
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("130,*"), Margin = new Avalonia.Thickness(0, 2) };
            var label = new TextBlock
            {
                Text = param.Required ? $"{param.Label} *" : param.Label,
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 13,
            };
            var input = new TextBox
            {
                Text = param.Default,
                Watermark = param.Suggestions.Length > 0 ? $"常用：{param.Suggestions}" : "可留空",
            };
            input.TextChanged += (_, _) => Rebuild();
            _inputs[param.Key] = input;
            Grid.SetColumn(input, 1);
            grid.Children.Add(label);
            grid.Children.Add(input);
            host.Children.Add(grid);
        }
    }

    private void Rebuild()
    {
        if (_template is null || _updating) return;
        var values = _inputs.ToDictionary(kv => kv.Key, kv => kv.Value.Text ?? "", StringComparer.OrdinalIgnoreCase);
        var command = CommandHelper.Build(_template, values);
        _updating = true;
        Named<TextBox>("CommandBox").Text = command;
        _updating = false;
        UpdateStatus(command);
    }

    private void UpdateStatus(string command)
    {
        var status = Named<TextBlock>("CommandStatus");
        if (CommandHelper.HasUnfilled(command))
        {
            status.Text = "还有未填写的占位符（花括号里的部分）";
            return;
        }
        status.Text = CommandHelper.Validate(command) ?? "括号与引号配对正常";
    }

    private void Command_TextChanged(object? sender, TextChangedEventArgs e)
    {
        if (!_updating) UpdateStatus(Named<TextBox>("CommandBox").Text ?? "");
    }

    private async void Copy_Click(object? sender, RoutedEventArgs e)
    {
        var text = Named<TextBox>("CommandBox").Text;
        if (string.IsNullOrWhiteSpace(text)) return;
        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is null) throw new NotSupportedException("系统剪贴板不可用。");
            await clipboard.SetTextAsync(text);
            Named<TextBlock>("CommandStatus").Text = "已复制到剪贴板";
        }
        catch (Exception ex)
        {
            Named<TextBlock>("CommandStatus").Text = $"复制失败：{ex.Message}";
        }
    }

    private void Reset_Click(object? sender, RoutedEventArgs e)
    {
        if (_template is null) return;
        foreach (var param in _template.Params)
            if (_inputs.TryGetValue(param.Key, out var input)) input.Text = param.Default;
        Rebuild();
    }
}
