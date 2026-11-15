using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Starcloud.App.Services;
using Starcloud.App.ViewModels;
using Stellaria.Controls.Controls;
using System.Diagnostics;

namespace Starcloud.App.Views.Controls;

public partial class LocalVersionRow : UserControl
{
    public static readonly StyledProperty<bool> DetailedProperty = AvaloniaProperty.Register<LocalVersionRow, bool>(nameof(Detailed));
    public bool Detailed { get => GetValue(DetailedProperty); set => SetValue(DetailedProperty, value); }

    /// <summary>是否启用跟手光斑；折叠成小卡片时关闭，保持纯卡片外观。</summary>
    public static readonly StyledProperty<bool> ShowHoverGlowProperty =
        AvaloniaProperty.Register<LocalVersionRow, bool>(nameof(ShowHoverGlow), true);
    public bool ShowHoverGlow { get => GetValue(ShowHoverGlowProperty); set => SetValue(ShowHoverGlowProperty, value); }

    private readonly Border _rowContent;
    private readonly Grid _rowGrid;
    private readonly StackPanel _badges;
    private readonly HoverSurface _glow;

    public LocalVersionRow()
    {
        AvaloniaXamlLoader.Load(this);
        _rowContent = this.FindControl<Border>("RowContent")!;
        _rowGrid = this.FindControl<Grid>("RowGrid")!;
        _badges = this.FindControl<StackPanel>("Badges")!;
        _glow = this.FindControl<HoverSurface>("VersionRowGlow")!;
        _glow.IsVisible = ShowHoverGlow;
        if (ContextMenu is { } menu)
            menu.Closed += (_, _) =>
            {
                menu.PlacementTarget = null;
                menu.Placement = PlacementMode.Pointer;
            };
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ShowHoverGlowProperty && _glow is not null)
        {
            _glow.IsVisible = ShowHoverGlow;
        }
        if (change.Property == DetailedProperty)
        {
            if (_rowContent is not null)
                _rowContent.Padding = new Thickness(Detailed ? 12 : 10, 8);
            InvalidateMeasure();
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        // Reserve the actual flag/action widths first. Long category chips may be
        // clipped on a narrow card, but must not consume the entire name column.
        var naturalSize = new Size(double.PositiveInfinity, double.PositiveInfinity);
        _badges.Measure(naturalSize);
        var reservedWidth = _rowContent.Padding.Left + _rowContent.Padding.Right + 32 + 12 + 12;
        foreach (var control in _rowGrid.Children)
        {
            if (Grid.GetColumn(control) < 5) continue;
            control.Measure(naturalSize);
            reservedWidth += control.DesiredSize.Width;
        }
        var remainingWidth = Math.Max(0, availableSize.Width - reservedWidth);
        var nameWidth = Math.Min(Detailed ? 300 : 260,
            Math.Max(Math.Min(80, remainingWidth), remainingWidth - _badges.DesiredSize.Width));
        var length = new GridLength(nameWidth);
        if (_rowGrid.ColumnDefinitions[2].Width != length)
            _rowGrid.ColumnDefinitions[2].Width = length;
        return base.MeasureOverride(availableSize);
    }
    private static LauncherViewModel State => AppServices.Instance.State;
    private async void Launch_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is LocalVersionItem item) await State.LaunchVersionAsync(item);
    }
    private void Detail_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is LocalVersionItem item) State.RequestNavigation("version-detail", item.Id);
    }
    private void More_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Control button && ContextMenu is { } menu)
        {
            menu.PlacementTarget = button;
            menu.Placement = PlacementMode.BottomEdgeAlignedRight;
            menu.Open(this);
        }
        e.Handled = true;
    }
    private void Delete_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is LocalVersionItem item) State.RequestDelete(item);
        e.Handled = true;
    }
    private async void Pin_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is LocalVersionItem item) await State.ToggleFlagAsync(item, false);
    }
    private async void Favorite_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is LocalVersionItem item) await State.ToggleFlagAsync(item, true);
    }
    private async void OpenFolder_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not LocalVersionItem item) return;
        var kind = (sender as MenuItem)?.Tag as string;
        var gameRoot = item.Isolated ? item.VersionDirectory : item.RootDirectory;
        var path = kind == "saves" ? Path.Combine(gameRoot, "saves")
            : kind == "mods" ? Path.Combine(gameRoot, "mods") : item.VersionDirectory;
        await OpenDirectoryAsync(path);
    }

    internal static async Task OpenDirectoryAsync(string path)
    {
        try
        {
            await Task.Run(async () =>
            {
                if (!Directory.Exists(path)) throw new DirectoryNotFoundException($"目录不存在：{path}");
                var info = new ProcessStartInfo
                {
                    FileName = OperatingSystem.IsWindows() ? path : OperatingSystem.IsMacOS() ? "open" : "xdg-open",
                    UseShellExecute = OperatingSystem.IsWindows(),
                    CreateNoWindow = true,
                };
                if (!OperatingSystem.IsWindows()) info.ArgumentList.Add(path);
                using var process = Process.Start(info) ?? throw new InvalidOperationException("无法打开文件管理器。");
                if (!OperatingSystem.IsWindows())
                {
                    await process.WaitForExitAsync();
                    if (process.ExitCode != 0) throw new InvalidOperationException($"文件管理器返回错误 {process.ExitCode}。");
                }
            });
        }
        catch (Exception ex) { State.ReportError($"打开目录失败：{ex.Message}"); }
    }
}
