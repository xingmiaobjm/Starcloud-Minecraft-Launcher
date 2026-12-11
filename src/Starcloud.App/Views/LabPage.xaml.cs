using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Starcloud.App.Services;
using Starcloud.App.Services.Contracts;
using Starcloud.App.Shell;

namespace Starcloud.App.Views;

/// <summary>
/// 实验室页：只保留分类列表与承载区，具体工具在进入分类时创建、离开时释放，
/// 页面打开时不会把所有工具都构建进可视化树。
/// </summary>
public partial class LabPage : UserControl
{
    private readonly ILabServices _lab;
    private Control? _tool;
    private string? _toolTag;
    private bool _pageLoaded;
    private T Named<T>(string name) where T : Control => this.FindControl<T>(name)!;

    public LabPage() : this(new AppLabServices(AppServices.Instance)) { }

    public LabPage(ILabServices lab)
    {
        _lab = lab ?? throw new ArgumentNullException(nameof(lab));
        InitializeComponent();
        Loaded += (_, _) =>
        {
            _pageLoaded = true;
            ShowTool(SelectedTag());
        };
        Unloaded += (_, _) =>
        {
            _pageLoaded = false;
            ReleaseTool();
        };
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }

    private string SelectedTag() =>
        (Named<ListBox>("ToolList").SelectedItem as ListBoxItem)?.Tag?.ToString() ?? "projection";

    private static readonly string[] ToolOrder = ["projection", "projection-community", "text", "command", "seedmap"];

    private void Tool_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_pageLoaded) return;
        var previous = _toolTag;
        var tag = SelectedTag();
        ShowTool(tag);
        if (previous is null || previous == tag) return;
        // 工具内容整块换入：只做入场（旧内容已随工具释放），方向与列表顺序一致。
        _ = SectionTransition.PlayAsync(null, Named<ContentControl>("ToolHost"),
            forward: Array.IndexOf(ToolOrder, tag) > Array.IndexOf(ToolOrder, previous));
    }

    private void ShowTool(string tag)
    {
        if (!_pageLoaded || (_toolTag == tag && _tool is not null)) return;
        ReleaseTool();
        _toolTag = tag;
        _tool = tag switch
        {
            "projection-community" => new LabProjectionCommunityTool(),
            "command" => new LabCommandTool(),
            "text" => new LabTextTool(),
            "seedmap" => new SeedMapPage(),
            _ => new LabProjectionTool(_lab),
        };
        if (_tool is LabProjectionTool projection) projection.SpaceLayoutChanged += OnProjectionSpaceLayoutChanged;
        Named<ContentControl>("ToolHost").Content = _tool;
    }

    private void ReleaseTool()
    {
        // 先移出可视化树，让工具自己的 Unloaded（停回环服务、取消预览）同步执行。
        Named<ContentControl>("ToolHost").Content = null;
        if (_tool is LabProjectionTool projection) projection.SpaceLayoutChanged -= OnProjectionSpaceLayoutChanged;
        _tool = null;
        _toolTag = null;
        // 工具释放后恢复页面根布局，避免全屏预览状态残留到下一次进入。
        var root = Named<Grid>("LabRoot");
        root.MaxWidth = 1280;
        root.Margin = new Thickness(24);
    }

    /// <summary>投影全屏预览：页面根布局一起让出边距与宽度上限。</summary>
    private void OnProjectionSpaceLayoutChanged(bool on)
    {
        var root = Named<Grid>("LabRoot");
        root.MaxWidth = on ? double.PositiveInfinity : 1280;
        root.Margin = on ? new Thickness(0) : new Thickness(24);
    }
}
