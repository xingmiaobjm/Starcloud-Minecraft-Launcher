using System.Text;
using System.Text.RegularExpressions;
using Starcloud.Core.Services.Lab;

namespace Starcloud.App.ViewModels;

public sealed record LabPageTextStyle(string Hex = "#FFFFFF", bool Bold = false, bool Italic = false, bool Underline = false, bool Strike = false);
public sealed record LabPageTextRun(string Text, LabPageTextStyle Style);

/// <summary>Selection formatting independent of WinUI RichEditBox; edits retain unaffected styles.</summary>
public sealed class LabPageTextDocument
{
    public string Text { get; private set; } = "";
    private readonly List<LabPageTextStyle> _styles = [];
    public void SetText(string text)
    {
        var prefix = 0;
        while (prefix < Text.Length && prefix < text.Length && Text[prefix] == text[prefix]) prefix++;
        var suffix = 0;
        while (suffix < Text.Length - prefix && suffix < text.Length - prefix && Text[^(suffix + 1)] == text[^(suffix + 1)]) suffix++;
        var inherited = prefix > 0 ? _styles[prefix - 1] : new LabPageTextStyle();
        _styles.RemoveRange(prefix, Text.Length - prefix - suffix);
        _styles.InsertRange(prefix, Enumerable.Repeat(inherited, text.Length - prefix - suffix));
        Text = text;
    }
    private void Range(int start, int end)
    {
        if (start < 0 || end > Text.Length || end <= start) throw new ArgumentException("请先在编辑框中选中一段文字。");
    }
    private static string Normalize(string hex)
    {
        if (!Regex.IsMatch(hex, "^#?(?:[0-9A-Fa-f]{3}|[0-9A-Fa-f]{6})$")) throw new ArgumentException("颜色应为 #RRGGBB 或 #RGB。");
        var (r, g, b) = McText.ParseHex(hex);
        return $"#{r:X2}{g:X2}{b:X2}";
    }
    public void Paint(int start, int end, string from, string? to = null, bool rainbow = false)
    {
        Range(start, end);
        from = Normalize(from); to = Normalize(to ?? from);
        var (r1, g1, b1) = McText.ParseHex(from);
        var (r2, g2, b2) = McText.ParseHex(to);
        var runes = Text[start..end].EnumerateRunes().ToArray();
        var position = start;
        for (var index = 0; index < runes.Length; index++)
        {
            var t = runes.Length < 2 ? 0 : index / (double)(runes.Length - 1);
            var hex = rainbow ? RainbowHex(index * 360d / Math.Max(1, runes.Length)) : $"#{(int)Math.Round(r1 + (r2 - r1) * t):X2}{(int)Math.Round(g1 + (g2 - g1) * t):X2}{(int)Math.Round(b1 + (b2 - b1) * t):X2}";
            for (var offset = 0; offset < runes[index].Utf16SequenceLength; offset++) _styles[position + offset] = _styles[position + offset] with { Hex = hex };
            position += runes[index].Utf16SequenceLength;
        }
    }
    public void Toggle(int start, int end, string kind)
    {
        Range(start, end);
        bool Active(LabPageTextStyle style) => kind switch { "bold" => style.Bold, "italic" => style.Italic, "underline" => style.Underline, "strike" => style.Strike, _ => false };
        var enable = !_styles.Skip(start).Take(end - start).All(Active);
        for (var i = start; i < end; i++) _styles[i] = kind switch
        {
            "bold" => _styles[i] with { Bold = enable }, "italic" => _styles[i] with { Italic = enable },
            "underline" => _styles[i] with { Underline = enable }, "strike" => _styles[i] with { Strike = enable }, _ => new(),
        };
    }
    public IReadOnlyList<LabPageTextRun> Runs(bool legacy)
    {
        var result = new List<LabPageTextRun>();
        var text = new StringBuilder();
        LabPageTextStyle? previous = null;
        for (var i = 0; i < Text.Length; i++)
        {
            var style = _styles[i];
            if (legacy) style = style with { Hex = McText.NearestLegacy(style.Hex).Hex };
            if (previous is not null && style != previous) { result.Add(new(text.ToString(), previous)); text.Clear(); }
            previous = style; text.Append(Text[i]);
        }
        if (previous is not null) result.Add(new(text.ToString(), previous));
        return result;
    }
    public string Export(bool legacy)
    {
        var output = new StringBuilder();
        foreach (var run in Runs(legacy))
        {
            output.Append(McText.Section).Append('r');
            output.Append(legacy ? $"{McText.Section}{McText.NearestLegacy(run.Style.Hex).Code}" : McText.HexPrefix(run.Style.Hex));
            // Minecraft color codes reset formatting, so styles must follow every color.
            output.Append(McText.StyleCodes(run.Style.Bold, run.Style.Italic, run.Style.Underline, run.Style.Strike));
            output.Append(run.Text);
        }
        return output.ToString();
    }
    private static string RainbowHex(double hue)
    {
        var x = 1 - Math.Abs(hue / 60 % 2 - 1);
        var (r, g, b) = hue switch { < 60 => (1d, x, 0d), < 120 => (x, 1d, 0d), < 180 => (0d, 1d, x), < 240 => (0d, x, 1d), < 300 => (x, 0d, 1d), _ => (1d, 0d, x) };
        return $"#{(int)Math.Round(r * 255):X2}{(int)Math.Round(g * 255):X2}{(int)Math.Round(b * 255):X2}";
    }
}
