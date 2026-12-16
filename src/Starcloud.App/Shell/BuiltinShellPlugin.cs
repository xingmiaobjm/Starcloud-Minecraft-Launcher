// 内置外壳插件：把 13 个页面与左侧导航登记成贡献点（联机板块已并入好友页；
// 种子地图并入实验室，服务与后端并入设置，均不再占一级导航）。
//
// 以前外壳里写死两处：MainWindow.xaml 的 NavigationViewItem 列表、
// MainWindow.xaml.cs 里 tag → Page 类型的 switch。两处都不认识插件，
// 加一页就要改两处；插件想挂页面还得另走一条路。
//
// 现在这里一条条登记：
//   Kind.Page    —— 页面（Payload = 页面类型），外壳懒创建
//   Kind.NavItem —— 导航项（PageId 指向页面，Order 排序，Target="footer" 进底部区）
// 外壳只认贡献点，不再认识具体页面类型。停用本插件 = 导航清空（外核对这一点有单测）。

using Avalonia.Controls;
using Starcloud.App.Views;
using Starcloud.Launcher.Contracts;
using Starcloud.Stellaria.Kernel;

namespace Starcloud.App.Shell;

/// <summary>内置外壳插件：13 个页面的导航与页面登记</summary>
public sealed class BuiltinShellPlugin : PluginBase
{
    public const string PluginId = "starcloud.shell";

    public static PluginDescriptor Descriptor { get; } = new()
    {
        Id = PluginId,
        Name = "外壳导航",
        Version = "1.0.0",
        Description = "登记启动器自带的页面与左侧导航项",
        Kind = PluginKind.Ui,
        Activation = PluginActivation.Eager,
        Builtin = true,
        // 随启动器分发的官方插件：星云创新签名（构建期注入公钥校验）。
        Trust = PluginTrust.Verified,
        Provides = [],
        Depends = LauncherContractsPlugin.DependsOn(),
        Permissions = [],
    };

    /// <summary>一条页面 + 一条导航项；图标要么是字体字形，要么是图片 URI。
    /// <para><c>InNav=false</c>：页面可从标题栏/代码按 Tag 打开（有路由），但侧栏不出条目、也不出选中条
    /// —— 任务中心属于这类「快捷页」，入口是标题栏按钮。</para></summary>
    private sealed record Entry(
        string Tag, string Title, Type Page, int Order,
        string? Glyph = null, string? IconUri = null, bool Footer = false, bool Separator = false,
        bool InNav = true);

    // 顺序与图标沿用改造前 MainWindow.xaml 里的排布，一个不少
    private static readonly Entry[] Entries =
    [
        new("Home",        "首页",     typeof(HomePage),               10, "\uEC77"),
        new("Versions",    "版本",     typeof(VersionsPage),           20, "\uEA94"),
        new("Download",    "下载",     typeof(DownloadPage),           30, "\uE90C"),
        new("Saves",       "存档",     typeof(SavesPage),              40, "\uEA90"),
        new("Friends",     "好友",     typeof(FriendsPage),            45, "\uEB91"),
        new("Tasks",       "任务中心", typeof(TaskCenterPage),         55, "\uEC89", InNav: false),
        new("Lab",         "实验室",   typeof(LabPage),                60,
            IconUri: "ms-appx:///Assets/Brand/lab-nav.svg"),
        new("Projections", "投影管理", typeof(ProjectionManagerPage),  70,
            IconUri: "ms-appx:///Assets/Brand/projection-nav.svg"),
        new("Running",     "运行状态", typeof(RunningStatusPage),      80, "\uEC3B"),
        new("",            "",         typeof(ProjectionManagerPage),  90, Separator: true),
        new("Accounts",    "账户",     typeof(AccountsPage),          100, "\uEB8F"),
        new("Plugins",     "插件",     typeof(PluginsPage),           110, "\uEABC"),
        new("Nova",          "Nova",     typeof(NovaPage),              120,
            IconUri: "ms-appx:///Assets/Brand/starcloud-mark-small.svg"),
        new("Logs",        "启动器日志", typeof(LogsPage),             200, "\uEC64", Footer: true),
        new("Settings",    "设置",     typeof(SettingsPage),          210, "\uEC04", Footer: true),
    ];

    /// <summary>
    /// 外壳可直接消费的页面定义（外壳不再自己写路由表）。
    /// 与贡献点同源：同一份 Entries 既生成 Definitions 也生成 Page/NavItem 贡献。
    /// </summary>
    internal sealed record PageDefinition(
        string Tag, string Title, Func<Control> CreatePage,
        string? Glyph, string? IconUri, bool Footer, bool Separator, bool InNav);

    internal static IReadOnlyList<PageDefinition> PageDefinitions { get; } =
        [.. Entries.Select(e => new PageDefinition(
            e.Tag, e.Title,
            () => (Control)Activator.CreateInstance(e.Page)!,
            e.Glyph, e.IconUri, e.Footer, e.Separator, e.InNav))];

    public override Task InitializeAsync(IPluginContext context, CancellationToken ct = default)
    {
        base.InitializeAsync(context, ct);

        foreach (var e in Entries)
        {
            if (e.Separator)
            {
                context.Contributions.Add(new Contribution(
                    ContributionKind.NavItem, PluginId, $"shell.sep.{e.Order}", Order: e.Order,
                    Target: "separator"));
                continue;
            }

            // 页面：Payload 是类型，外壳按需创建（内核不引用任何 UI 类型）
            context.Contributions.Add(new Contribution(
                ContributionKind.Page, PluginId, $"shell.page.{e.Tag}",
                Title: e.Title, PageId: e.Tag, Order: e.Order, Payload: e.Page));

            // 快捷页（InNav=false）仍登记 NavItem，但 Target="shortcut"：外壳据此建路由、却不放进侧栏。
            context.Contributions.Add(new Contribution(
                ContributionKind.NavItem, PluginId, $"shell.nav.{e.Tag}",
                Title: e.Title, PageId: e.Tag, Order: e.Order,
                Glyph: e.Glyph, IconUri: e.IconUri,
                Target: e.Footer ? "footer" : e.InNav ? null : "shortcut"));
        }
        return Task.CompletedTask;
    }
}
