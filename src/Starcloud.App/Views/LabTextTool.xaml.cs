using Avalonia.Controls;
using Avalonia;
using Avalonia.Controls.Documents;
using Avalonia.Markup.Xaml;
using Avalonia.Interactivity;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Starcloud.App.ViewModels;
using Starcloud.Core.Services;
using Starcloud.Core.Services.Lab;

namespace Starcloud.App.Views;

/// <summary>实验室的彩色文字工具：只在选中该分类时创建，离开即释放。</summary>
public partial class LabTextTool : UserControl
{
    private readonly LabPageTextDocument _text = new();
    private bool _paletteReady, _xamlLoaded;
    private T Named<T>(string name) where T : Control => this.FindControl<T>(name)!;

    public LabTextTool()
    {
        InitializeComponent();
        _xamlLoaded = true;
        Loaded += (_, _) => { FillPalette(); UpdateText(); };
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }
    private void FillPalette()
    {
        if (_paletteReady) return; _paletteReady = true;
        foreach (var color in McText.LegacyColors.Skip(6))
        { var button = new Button { Background = new SolidColorBrush(Color.Parse(color.Hex)), Width = 24, Height = 24, Padding = new Avalonia.Thickness(0), Tag = color.Hex }; ToolTip.SetTip(button, color.Name + " " + color.Hex); button.Click += Palette_Click; Named<StackPanel>("ColorPalette").Children.Add(button); }
    }
    private (int Start, int End) Selection()
    { var editor = Named<TextBox>("TextEditor"); return (Math.Min(editor.SelectionStart, editor.SelectionEnd), Math.Max(editor.SelectionStart, editor.SelectionEnd)); }
    private void TextEditor_Changed(object? sender, TextChangedEventArgs e) { if (_xamlLoaded && this.FindControl<TextBox>("TextEditor") is { } editor) { _text.SetText(editor.Text ?? ""); UpdateText(); } }
    private void Precision_Changed(object? sender, SelectionChangedEventArgs e) => UpdateText();
    private void Format_Click(object? sender, RoutedEventArgs e) { var (start, end) = Selection(); ApplyText(() => _text.Toggle(start, end, (sender as Button)?.Tag?.ToString() ?? "clear")); }
    private void Palette_Click(object? sender, RoutedEventArgs e) { var (start, end) = Selection(); ApplyText(() => _text.Paint(start, end, (sender as Button)?.Tag?.ToString() ?? "#FFFFFF")); }
    private void Gradient_Click(object? sender, RoutedEventArgs e) { var (start, end) = Selection(); ApplyText(() => _text.Paint(start, end, Named<TextBox>("FromColorBox").Text ?? "", Named<TextBox>("ToColorBox").Text ?? "")); }
    private void Rainbow_Click(object? sender, RoutedEventArgs e) { var (start, end) = Selection(); ApplyText(() => _text.Paint(start, end, "#FFFFFF", rainbow: true)); }
    private void ApplyText(Action action)
    { try { action(); UpdateText(); } catch (Exception ex) { Named<TextBlock>("TextHint").Text = ex.Message; } }
    private void UpdateText()
    {
        if (!_xamlLoaded) return;
        if (this.FindControl<TextBox>("TextOutput") is not { } output || this.FindControl<SelectableTextBlock>("TextPreview") is not { } preview) return;
        var legacy = Named<ComboBox>("PrecisionCombo").SelectedIndex == 1; output.Text = _text.Export(legacy);
        preview.Text = null; preview.Inlines ??= new InlineCollection(); preview.Inlines.Clear();
        foreach (var run in _text.Runs(legacy))
        {
            var inline = new Run(run.Text) { Foreground = new SolidColorBrush(Color.Parse(run.Style.Hex)), FontWeight = run.Style.Bold ? FontWeight.Bold : FontWeight.Normal, FontStyle = run.Style.Italic ? FontStyle.Italic : FontStyle.Normal };
            if (run.Style.Underline || run.Style.Strike) { inline.TextDecorations = new TextDecorationCollection(); if (run.Style.Underline) inline.TextDecorations.AddRange(TextDecorations.Underline); if (run.Style.Strike) inline.TextDecorations.AddRange(TextDecorations.Strikethrough); }
            preview.Inlines.Add(inline);
        }
        Named<TextBlock>("TextHint").Text = _text.Text.Length == 0 ? "" : $"纯文本 {_text.Text.Length} 字；带代码共 {output.Text?.Length ?? 0} 字";
    }
    private async void CopyText_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard; if (clipboard is null) throw new InvalidOperationException("当前平台没有剪贴板。");
            var text = Named<TextBox>("TextOutput").Text; if (string.IsNullOrEmpty(text)) return; await clipboard.SetTextAsync(text); Named<TextBlock>("TextHint").Text = "已复制到剪贴板";
        }
        catch (Exception ex) { Named<TextBlock>("TextHint").Text = $"复制失败：{ex.Message}"; }
    }
}
