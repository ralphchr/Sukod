using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace Sukod.UI.Pages;

public partial class SearchView : UserControl
{
    private SearchPage? _page;
    private object? _filters;

    public SearchView()
    {
        InitializeComponent();
        // most mice only turn up and down
        Filters.PointerWheelChanged += (_, e) =>
        {
            var before = Filters.Offset;
            Filters.Offset -= new Vector(e.Delta.Y * 50, 0);
            e.Handled = Filters.Offset != before;
        };
    }

    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        _page = (SearchPage)DataContext!;
        _filters = ChosenFilters();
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
        else if (ChosenFilters() is var filters && !filters.Equals(_filters))
            ShowFilters(filters);
    }

    private object ChosenFilters() => (_page!.Place, _page.Kind, _page.Size, _page.Date, _page.Mark);

    /// <summary>The filters in use have moved to the front of their row.</summary>
    private void ShowFilters(object filters)
    {
        _filters = filters;
        Row.InvalidateArrange();
        Dispatcher.UIThread.Post(() =>
        {
            Filters.Offset = default;
            Row.Children.FirstOrDefault(filter => filter.IsFocused)?.BringIntoView();
        }, DispatcherPriority.Loaded);
    }

    private void FocusText()
    {
        if (!_page!.WantsText)
            return;
        _page.WantsText = false;
        Input.Focus();
    }
}
