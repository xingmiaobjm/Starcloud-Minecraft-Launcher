using Avalonia.Controls;

namespace Starcloud.App.Views;

public partial class PluginNavPage : UserControl
{
    public PluginNavPage() { InitializeComponent(); }
    private void InitializeComponent() => Avalonia.Markup.Xaml.AvaloniaXamlLoader.Load(this);
}
