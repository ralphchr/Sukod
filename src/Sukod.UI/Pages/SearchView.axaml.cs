using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Sukod.UI.Pages;

public partial class SearchView : UserControl
{
    private SearchPage? _page;

    public SearchView() => InitializeComponent();

    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        _page = (SearchPage)DataContext!;
        _page.PropertyChanged += PageChanged;
        FocusText();
    }

    protected override void OnUnloaded(RoutedEventArgs e)
    {
        base.OnUnloaded(e);
        // it stays when this view is gone
        _page!.PropertyChanged -= PageChanged;
    }

    private void PageChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SearchPage.WantsText))
            FocusText();
    }

    private void FocusText()
    {
        if (!_page!.WantsText)
            return;
        _page.WantsText = false;
        Input.Focus();
    }
}
