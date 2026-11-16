using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Starcloud.App.Services;
using Starcloud.App.Services.Contracts;
using Starcloud.App.Views.Controls;
using Starcloud.Core.Services;

namespace Starcloud.App.Views.Dialogs;

public partial class ToolboxWindow : Window
{
    private readonly ToolboxPanel _panel = new();
    private readonly IToolboxWindowServices _services;
    private readonly List<IDisposable> _appearanceBindings = new();
    public event EventHandler<CardSize>? SizeRequested;
    public event EventHandler<string>? RemoveRequested;
    public event EventHandler<string>? SelectionRequested;
    public event Action<string, PixelPoint>? CardDragMoved;
    public event Action<string, PixelPoint, bool>? CardDragEnded;
    public event Action? CardDragStarted;

    public ToolboxWindow() : this(new AppToolboxWindowServices(AppServices.Instance)) { }

    public ToolboxWindow(IToolboxWindowServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        InitializeComponent();
        var host = this.FindControl<ContentControl>("PanelHost")!;
        host.Content = _panel;
        _panel.SelectionRequested += type => SelectionRequested?.Invoke(this, type);
        _panel.DragStarted += type => CardDragStarted?.Invoke();
        _panel.DragMoved += (type, point) =>
        {
            var screen = ToScreen(point);
            CardDragMoved?.Invoke(type, screen);
        };
        _panel.DragEnded += (type, point, completed) =>
        {
            var screen = ToScreen(point);
            CardDragEnded?.Invoke(type, screen, completed);
        };
        _panel.SizeRequested += (type, width, height) => SizeRequested?.Invoke(this, new CardSize(width, height));
        _panel.RemoveRequested += type => RemoveRequested?.Invoke(this, type);
        // The toolbox remains an independent, movable window like the WinUI original.
        CanResize = true;
        MinWidth = 240;
        MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Opened += (_, _) =>
        {
            if (Owner is MainWindow main)
            {
                // Reuse the decoded wallpaper and live appearance properties. The
                // owner retains bitmap ownership; this window never decodes it again.
                // 壁纸层是带 ImageBrush 的 Border（支持填满/适应/平铺），这里镜像同一个画刷。
                var wallpaper = main.FindControl<Border>("WallpaperLayer")!;
                var image = this.FindControl<Border>("BackgroundImage")!;
                _appearanceBindings.Add(image.Bind(Border.BackgroundProperty, wallpaper.GetObservable(Border.BackgroundProperty)));
                _appearanceBindings.Add(image.Bind(OpacityProperty, wallpaper.GetObservable(OpacityProperty)));
                _appearanceBindings.Add(image.Bind(EffectProperty, wallpaper.GetObservable(EffectProperty)));
                var mask = main.FindControl<Border>("WallpaperMask")!;
                _appearanceBindings.Add(this.FindControl<Border>("BackgroundMask")!.Bind(Border.BackgroundProperty,
                    mask.GetObservable(Border.BackgroundProperty)));
                _appearanceBindings.Add(Bind(RequestedThemeVariantProperty, main.GetObservable(RequestedThemeVariantProperty)));
                this.FindControl<Grid>("BackgroundLayer")!.IsVisible = true;
            }
            PositionBesideOwner();
        };
        Closing += (_, _) => SavePosition();
        Closed += (_, _) =>
        {
            foreach (var binding in _appearanceBindings) binding.Dispose();
            _appearanceBindings.Clear();
            // 画刷由主窗口持有位图，解除绑定即可，不在这里释放。
            this.FindControl<Border>("BackgroundImage")!.Background = null;
        };
    }

    private PixelPoint ToScreen(Point panelPoint)
    {
        return _panel.PointToScreen(panelPoint);
    }

    public void SelectCard(string? id, CardSize? currentSize = null)
    {
        _panel.SelectCard(id, currentSize);
    }

    private void TitleBar_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) BeginMoveDrag(e);
    }

    private void Close_Click(object? sender, RoutedEventArgs e) => Close();

    private void PositionBesideOwner()
    {
        if (Owner is not Window owner) return;
        var screens = Screens;
        var savedX = _services.Settings.ToolboxWindowX;
        var savedY = _services.Settings.ToolboxWindowY;
        var saved = savedX is { } sx && savedY is { } sy ? new PixelPoint(sx, sy) : (PixelPoint?)null;
        var screen = (saved is { } p ? screens.ScreenFromPoint(p) : null)
            ?? screens.ScreenFromWindow(owner) ?? screens.Primary;
        if (screen is null) return;
        var area = screen.WorkingArea;
        var width = (int)Math.Ceiling(Width * screen.Scaling);
        var height = (int)Math.Ceiling(Height * screen.Scaling);
        var x = saved?.X ?? (owner.Position.X + (int)Math.Ceiling(owner.Bounds.Width * owner.RenderScaling) + (int)(12 * screen.Scaling));
        var y = saved?.Y ?? (owner.Position.Y + (int)(48 * screen.Scaling));
        if (saved is null && x + width > area.Right) x = owner.Position.X + (int)(16 * screen.Scaling);
        Position = new PixelPoint(Math.Clamp(x, area.X, Math.Max(area.X, area.Right - width)),
            Math.Clamp(y, area.Y, Math.Max(area.Y, area.Bottom - height)));
        Activate();
    }

    private async void SavePosition()
    {
        var position = Position;
        try
        {
            await _services.UpdateAsync(settings =>
            {
                settings.ToolboxWindowX = position.X;
                settings.ToolboxWindowY = position.Y;
            });
        }
        catch (Exception ex) { LauncherLog.Write("layout", $"工具箱位置保存失败：{ex.Message}"); }
    }

    private void InitializeComponent() => Avalonia.Markup.Xaml.AvaloniaXamlLoader.Load(this);
}
