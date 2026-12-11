using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Starcloud.Core.Plugins;

namespace Starcloud.App.Views.Plugins;

/// <summary>
/// 把插件 2.0 声明式视图（规范 2.0 §7）渲染成可嵌入任意宿主页面的控件。
/// 插件页的面板、首页卡片、一级导航页共用这一条渲染路径，动作统一走
/// <see cref="PluginHost.InvokeAction"/>（宿主按权限校验）。
/// </summary>
public static class PluginContributedView
{
    public static Control Create(PluginHost? host, string pluginId, string entryPath)
    {
        if (host is null) return Message("插件宿主不可用。");
        if (!File.Exists(entryPath)) return Message($"视图文件缺失：{Path.GetFileName(entryPath)}");
        if (!PluginViewParser.TryParseFile(entryPath, out var root, out var errors) || root is null)
            return Message($"视图解析失败：{string.Join("；", errors)}");

        var renderer = new PluginViewRenderer(new PluginViewContext
        {
            Resolve = _ => "",
            Invoke = action => { _ = host.InvokeAction(pluginId, action.Api, action.ArgsJson); },
        });
        return renderer.Render(root);
    }

    private static Control Message(string text) => new TextBlock
    {
        Text = text,
        FontSize = 12,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 4),
        Foreground = new SolidColorBrush(Color.Parse("#C42B1C")),
    };
}
