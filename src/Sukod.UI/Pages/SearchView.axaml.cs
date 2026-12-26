using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Sukod.UI.Pages;

public partial class SearchView : UserControl
{
    public SearchView() => InitializeComponent();

    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        Input.Focus();
    }
}
