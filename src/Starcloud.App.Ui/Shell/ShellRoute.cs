using Avalonia.Controls;

namespace Starcloud.App.Ui.Shell;

/// <summary>桌面壳路由：Id 用于导航与缓存，CreatePage 懒创建页面。</summary>
public sealed record ShellRoute(
    string Id,
    string Name,
    Func<Control> CreatePage,
    string? Glyph = null)
{
    public bool HasGlyph => !string.IsNullOrEmpty(Glyph);
}
