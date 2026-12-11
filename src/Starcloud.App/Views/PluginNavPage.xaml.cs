using Avalonia.Controls;
using Starcloud.App.Views.Plugins;
using Starcloud.Core.Plugins;

namespace Starcloud.App.Views;

/// <summary>
/// 插件声明的一级导航页（规范 2.0 §6.4 contributes.navItems）：
/// 标题 + 该导航项声明的声明式视图。插件卸载/停用后由外壳回收路由。
/// </summary>
public partial class PluginNavPage : UserControl
{
    public PluginNavPage() { InitializeComponent(); }

    public PluginNavPage(PluginHost host, PluginHost.NavItemRegistration item) : this()
    {
        this.FindControl<TextBlock>("TitleText")!.Text = item.Title;
        this.FindControl<TextBlock>("SubtitleText")!.Text = $"{item.PluginId} · 插件页面";
        this.FindControl<ContentControl>("BodyHost")!.Content =
            PluginContributedView.Create(host, item.PluginId, item.EntryPath);
    }

    private void InitializeComponent() => Avalonia.Markup.Xaml.AvaloniaXamlLoader.Load(this);
}
