using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Starcloud.Core.Services;

namespace Starcloud.App.Views.Controls;

/// <summary>Core Markdown tokens rendered as selectable Avalonia text. Links remain copyable text.</summary>
public static class NovaMarkdown
{
    public static readonly AttachedProperty<string?> TextProperty =
        AvaloniaProperty.RegisterAttached<SelectableTextBlock, string?>("Text", typeof(NovaMarkdown));
    static NovaMarkdown() => TextProperty.Changed.AddClassHandler<SelectableTextBlock>(
        (target, change) => Render(target, change.GetNewValue<string?>()));
    public static string? GetText(SelectableTextBlock target) => target.GetValue(TextProperty);
    public static void SetText(SelectableTextBlock target, string? text) => target.SetValue(TextProperty, text);
    public static void Render(SelectableTextBlock target, string? markdown)
    {
        var inlines = new InlineCollection();
        var first = true;
        foreach (var block in MarkdownDocument.Parse(markdown))
        {
            if (!first) { inlines.Add(new LineBreak()); inlines.Add(new LineBreak()); }
            first = false;
            if (block.Kind == MdBlockKind.ListItem) inlines.Add(new Run(block.Marker + " "));
            if (block.Kind == MdBlockKind.Quote) inlines.Add(new Run("│ "));
            foreach (var token in block.Inlines)
            {
                var text = token.Kind == MdInlineKind.Link && token.Url is { Length: > 0 }
                    ? token.Text + " (" + token.Url + ")" : token.Text;
                var run = new Run(text);
                if (block.Kind == MdBlockKind.Heading || token.Kind == MdInlineKind.Bold) run.FontWeight = FontWeight.Bold;
                if (block.Kind == MdBlockKind.Heading) run.FontSize = target.FontSize + Math.Max(1, 7 - block.Level);
                if (block.Kind == MdBlockKind.Code || token.Kind == MdInlineKind.Code) run.FontFamily = FontFamily.Parse("Consolas, monospace");
                if (block.Kind == MdBlockKind.Quote || token.Kind == MdInlineKind.Italic) run.FontStyle = FontStyle.Italic;
                if (token.Kind == MdInlineKind.Strike) run.TextDecorations = TextDecorations.Strikethrough;
                inlines.Add(run);
            }
        }
        target.Inlines = inlines;
    }
}

