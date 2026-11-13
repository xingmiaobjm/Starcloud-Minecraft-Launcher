using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Starcloud.App.Views;

public partial class RoomsPage : UserControl
{
    public RoomsPage()
    {
        InitializeComponent();
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }
}
