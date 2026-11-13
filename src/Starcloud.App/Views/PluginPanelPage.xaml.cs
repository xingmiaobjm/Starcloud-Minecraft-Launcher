using Avalonia.Controls;
namespace Starcloud.App.Views;
public partial class PluginPanelPage : UserControl {
    public PluginPanelPage() { InitializeComponent(); }
    private void InitializeComponent() => Avalonia.Markup.Xaml.AvaloniaXamlLoader.Load(this);
}
