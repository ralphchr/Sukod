using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Sukod.UI.Controls;

namespace Sukod.UI.Pages;

public partial class FoldersView : UserControl
{
    public static readonly StyledProperty<bool> IsPhoneProperty = AvaloniaProperty.Register<FoldersView, bool>(nameof(IsPhone));

    private FoldersPage? _page;
    private EntryChart? _chart;
    // the user marked the current place on this page, instead of only getting there
    private bool _isChosen;

    public FoldersView()
    {
        InitializeComponent();
        List.SelectionChanged += (_, _) => Selected();
        // before the list handles the keys itself
        List.AddHandler(KeyDownEvent, KeyPressed, RoutingStrategies.Tunnel);
        List.DoubleTapped += (_, e) =>
        {
            // the arrow already took both clicks, and two taps can mark and unmark a row
            if (!List.IsMarking && e.Source is Control { DataContext: TreeRow row } source && source.FindAncestorOfType<Button>(true) is null)
                _ = row.Toggle();
        };
        Delete.Click += (_, _) => DeleteSelected();
        Up.Click += (_, _) =>
        {
            Page.Back();
            // at the top the button is off, and the new place is only read out with the focus
            _chart?.Focus();
        };
        Picture.KeyDown += (_, e) =>
        {
            if (e.KeyModifiers != KeyModifiers.None)
                return;
            if (e.Key == Key.Delete && Page.CanDelete)
                DeleteSelected();
            else if (e.Key != Key.Back || !Page.Back())
                return;
            e.Handled = true;
        };
        Picture.SizeChanged += (_, e) => SizeMap(e.NewSize.Height);
        Picture.ScrollChanged += (_, _) => More.IsVisible = Picture.Offset.Y + Picture.Viewport.Height < Picture.Extent.Height - 1;
    }

    private FoldersPage Page => (FoldersPage)DataContext!;

    /// <summary>Set by the style for small windows.</summary>
    public bool IsPhone
    {
        get => GetValue(IsPhoneProperty);
        set => SetValue(IsPhoneProperty, value);
    }

    /// <summary>
    /// Whether the current place is marked, in the list and in the pictures. On a phone only the user marks something, and any
    /// other way to a place just shows where it is, so that Delete stays off.
    /// </summary>
    private bool IsPlaceMarked => !IsPhone || _isChosen;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        // a window that gets larger marks nothing by itself
        if (change.Property != IsPhoneProperty || _page is not { } page || IsPlaceMarked)
            return;
        if (_chart is not null)
        {
            ShowPlace(_chart);
        }
        else if (List.SelectedItem is TreeRow row)
        {
            var (folder, selected) = (page.Scan.Folder, page.Scan.Selected);
            List.Selection.Clear();
            page.LookAt(folder, selected);
            GoTo(row, List.IsKeyboardFocusWithin, false);
        }
    }

    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        // the page still knows what was marked when it was left
        CountSelected(Page);
        _page = Page;
        _page.PropertyChanged += PageChanged;
        _ = ShowPlaceAsync(true);
    }

    protected override void OnUnloaded(RoutedEventArgs e)
    {
        base.OnUnloaded(e);
        // it stays when this view is gone
        _page?.PropertyChanged -= PageChanged;
    }

    private void PageChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(FoldersPage.IsList))
            _ = ShowPlaceAsync(false);
        else if (e.PropertyName == "")
            _chart?.Refresh();
        else if (e.PropertyName == nameof(FoldersPage.Place)
            && (_chart is null || (_chart.Folder, _chart.Selected) != (_page!.Scan.Folder, _page.Scan.Selected)))
        {
            // the user didn't do that in the picture
            _isChosen = false;
            if (_chart is not null)
                ShowPlace(_chart);
        }
    }

    private void ShowPlace(EntryChart chart)
    {
        var scan = Page.Scan;
        chart.Folder = scan.Folder;
        chart.Place = IsPlaceMarked ? null : scan.Selected;
        chart.Selected = IsPlaceMarked ? scan.Selected : null;
        // an open folder that was marked in the list is not marked inside of it
        _isChosen &= scan.Selected is not null;
    }

    /// <summary>Each view starts where the one before it was.</summary>
    private async Task ShowPlaceAsync(bool takeFocus)
    {
        ShowChart(Page.View switch { FolderView.Map => new TreemapView(), FolderView.Ring => new PieChart(), _ => null });
        if (Page.IsList && await Page.RevealAsync() is { } row && IsLoaded && Page.IsList
            // a huge folder takes a moment, and Delete must never get more than the user marked in it
            && List.Selection.Count == 0)
        {
            var isChosen = _isChosen;
            // the folder around the place stands in for it while its rows are on their way or when it was closed again
            var isMarked = IsPlaceMarked && row.Index == (Page.Scan.Selected ?? Page.Scan.Folder);
            // the row gets the focus instead of a mark
            GoTo(row, takeFocus || (!isMarked && !IsUsingKeys()), isMarked);
            _isChosen = isChosen;
        }

        bool IsUsingKeys() => TopLevel.GetTopLevel(this)?.FocusManager.GetFocusedElement() is Control focused && focused.Classes.Contains(":focus-visible");
    }

    private void ShowChart(EntryChart? chart)
    {
        _chart = chart;
        Picture.Content = chart;
        SizeMap(Picture.Bounds.Height);
        var page = Page;
        page.Marked = null;
        if (chart is null)
            return;
        // or old marks, maybe out of sight, would still be there when the list comes back
        List.Selection.Clear();
        var scan = page.Scan;
        chart.Tree = scan.Tree;
        chart.IsIncomplete = scan.IsIncomplete;
        ShowPlace(chart);
        chart.PlaceChanged += (_, _) =>
        {
            page.LookAt(chart.Folder, chart.Selected);
            _isChosen = chart.Selected is not null;
        };
        // or a small tile that the arrow keys reach could stay under the fade
        chart.AddHandler(RequestBringIntoViewEvent, (_, e) =>
        {
            if (e.TargetObject is Control tile && tile.Classes.Contains(":focus-visible"))
                e.TargetRect = e.TargetRect.Inflate(new Thickness(0, 0, 0, More.Height));
        });
        chart.PropertyChanged += (_, e) =>
        {
            // the picture before this one also says that nothing is marked any more
            if (e.Property == EntryChart.MarkedProperty && chart == _chart)
                page.Marked = chart.Marked;
        };
    }

    /// <summary>Fills the page, but never gets too low to read. The ring knows its height itself.</summary>
    private void SizeMap(double room)
    {
        if (_chart is TreemapView map)
            map.Height = Math.Max(room, Picture.Bounds.Width < 560 ? 440 : 240);
    }

    private void Selected()
    {
        // a page that is left loses its list first, which clears the selection
        if (DataContext is not FoldersPage page)
            return;
        CountSelected(page);
        // behind a picture the list still loses rows, but the place belongs to the picture
        if (!page.IsList)
            return;
        if (List.SelectedItem is TreeRow row)
            page.LookAt(row);
        else if (page.Scan.Selected is not null)
            page.LookAt(page.Scan.Folder);
        _isChosen = List.Selection.Count > 0;
    }

    private void CountSelected(FoldersPage page) =>
        (page.SelectedCount, page.OnlyRow) = (List.Selection.Count, List.Selection.Count == 1 ? (List.SelectedItem as TreeRow)?.Index : null);

    private void KeyPressed(object? sender, KeyEventArgs e)
    {
        var isMarked = List.SelectedItem is TreeRow;
        // while marking, the row with the focus is not always a marked one, and Enter marks it
        if ((List.SelectedItem ?? (e.Source as Control)?.DataContext) is not TreeRow row
            || e.KeyModifiers != KeyModifiers.None || (List.IsMarking && e.Key != Key.Delete))
            return;
        e.Handled = true;
        switch (e.Key)
        {
            case Key.Enter when row.CanOpen:
                _ = row.Toggle();
                break;
            case Key.Right when row is { CanOpen: true, IsOpen: false }:
                _ = Page.OpenAsync(row);
                break;
            // the rows of a huge folder can still be on their way
            case Key.Right when row.IsOpen && Page.Rows.IndexOf(row) + 1 is var next
                && next < Page.Rows.Count && Page.Rows[next].Depth > row.Depth:
                GoTo(Page.Rows[next], mark: isMarked);
                break;
            case Key.Left when row.IsOpen:
                Page.Close(row);
                break;
            case Key.Left or Key.Back:
                if (Page.ParentOf(row) is { } parent)
                    GoTo(parent, mark: isMarked);
                break;
            case Key.Delete when Page.CanDelete && isMarked:
                DeleteSelected();
                break;
            default:
                e.Handled = false;
                break;
        }
    }

    private void GoTo(TreeRow row, bool takeFocus = true, bool mark = true)
    {
        var index = Page.Rows.IndexOf(row);
        if (index < 0)
            return;
        if (mark)
            List.SelectedIndex = index;
        List.ScrollIntoView(index);
        // rows out of sight exist only after the next layout
        if (takeFocus)
            Dispatcher.UIThread.Post(() => List.ContainerFromIndex(index)?.Focus(NavigationMethod.Directional), DispatcherPriority.Loaded);
    }

    private void DeleteSelected() =>
        _ = Page.IsList ? Page.DeleteAsync(List.Selection.SelectedItems.OfType<TreeRow>().ToArray()) : Page.DeleteMarkedAsync();
}
