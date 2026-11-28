using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Starcloud.App.Ui.Shell;

/// <summary>
/// 桌面壳共享视图：标题栏 + Stellaria 导航 + 页面宿主。
/// 桌面 head 与手机桌面模式共用同一套导航/页面缓存/返回语义；
/// 具体页面由宿主通过 <see cref="ShellRoute"/> 注入。
/// </summary>
public partial class MainShell : UserControl
{
    private readonly Dictionary<string, Control> _pages = new(StringComparer.OrdinalIgnoreCase);
    private bool _navigating;

    public MainShell() : this([])
    {
    }

    public MainShell(IReadOnlyList<ShellRoute> routes)
    {
        Routes = routes;
        InitializeComponent();
        Nav.ItemsSource = routes;
        ExitButton.IsVisible = ShowExitButton;
        if (routes.Count > 0) NavigateTo(routes[0].Id);
    }

    public IReadOnlyList<ShellRoute> Routes { get; }
    public string CurrentPage { get; private set; } = "";

    private bool _showExitButton = true;

    /// <summary>是否显示「退出桌面模式」按钮（桌面 head 可关掉）。</summary>
    public bool ShowExitButton
    {
        get => _showExitButton;
        set
        {
            _showExitButton = value;
            if (ExitButton is not null) ExitButton.IsVisible = value;
        }
    }

    /// <summary>标题栏是否显示（桌面 head 用自绘窗口标题栏时可关闭）。</summary>
    public bool ShowTitleBar
    {
        get => TitleBar.IsVisible;
        set => TitleBar.IsVisible = value;
    }

    public event Action? ExitRequested;

    /// <summary>切换路由；页面首次进入时创建并缓存。</summary>
    public void NavigateTo(string pageId)
    {
        var route = Routes.FirstOrDefault(r => string.Equals(r.Id, pageId, StringComparison.OrdinalIgnoreCase));
        if (route is null) return;

        if (!_pages.TryGetValue(route.Id, out var page))
        {
            page = route.CreatePage();
            _pages[route.Id] = page;
        }
        PageHost.Content = page;
        TitleText.Text = route.Name;
        CurrentPage = route.Id;

        _navigating = true;
        Nav.SelectedItem = route;
        _navigating = false;
    }

    private void OnNavSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_navigating) return;
        if (Nav.SelectedItem is ShellRoute route) NavigateTo(route.Id);
    }

    /// <summary>系统返回：非首页回首页；首页交给宿主（手机退出桌面模式）。</summary>
    public bool HandleBack()
    {
        if (PageHost.Content is IBackHandler page && page.HandleBack()) return true;
        if (Routes.Count == 0) return false;
        if (!string.Equals(CurrentPage, Routes[0].Id, StringComparison.OrdinalIgnoreCase))
        {
            NavigateTo(Routes[0].Id);
            return true;
        }
        return false;
    }

    private void OnExitClick(object? sender, RoutedEventArgs e) => ExitRequested?.Invoke();
}
