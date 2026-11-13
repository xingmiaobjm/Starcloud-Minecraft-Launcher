using Avalonia.Controls;
namespace Starcloud.App.Views.Controls;
public partial class BrandMark : UserControl {
    public static readonly Avalonia.StyledProperty<bool> SmallProperty = Avalonia.AvaloniaProperty.Register<BrandMark, bool>(nameof(Small));
    public bool Small { get => GetValue(SmallProperty); set => SetValue(SmallProperty, value); }
    public BrandMark() { InitializeComponent(); RefreshMark(); }
    private void InitializeComponent() => Avalonia.Markup.Xaml.AvaloniaXamlLoader.Load(this);
    protected override void OnPropertyChanged(Avalonia.AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SmallProperty) RefreshMark();
    }
    private void RefreshMark()
    {
        if (this.FindControl<Viewbox>("FullMark") is { } full) full.IsVisible = !Small;
        if (this.FindControl<Viewbox>("SmallMark") is { } small) small.IsVisible = Small;
    }
}
