using Avalonia.Controls;
using Avalonia.Controls.Selection;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Sukod.UI.Pages;

public partial class FoldersView : UserControl
{
    public FoldersView()
    {
        InitializeComponent();
        // the default one is slow when thousands of rows are marked
        List.Selection = new SelectionModel<TreeRow> { SingleSelect = false };
        List.SelectionChanged += (_, _) => Selected();
        // before the list handles the keys itself
        List.AddHandler(KeyDownEvent, KeyPressed, RoutingStrategies.Tunnel);
        List.DoubleTapped += (_, e) =>
        {
            // the arrow already took both clicks
            if (e.Source is Control { DataContext: TreeRow row } source && source.FindAncestorOfType<Button>(true) is null)
                _ = row.Toggle();
        };
        Delete.Click += (_, _) => DeleteSelected();
    }

    private FoldersPage Page => (FoldersPage)DataContext!;

    protected override async void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        // the page still knows what was marked when it was left
        Page.SelectedCount = List.Selection.Count;
        if (await Page.RevealAsync() is { } row && IsLoaded)
            GoTo(row);
    }

    private void Selected()
    {
        // a page that is left loses its list first, which clears the selection
        if (DataContext is not FoldersPage page)
            return;
        page.SelectedCount = List.Selection.Count;
        if (List.SelectedItem is TreeRow row)
            page.LookAt(row);
    }

    private void KeyPressed(object? sender, KeyEventArgs e)
    {
        if (List.SelectedItem is not TreeRow row || e.KeyModifiers != KeyModifiers.None)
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
                GoTo(Page.Rows[next]);
                break;
            case Key.Left when row.IsOpen:
                Page.Close(row);
                break;
            case Key.Left or Key.Back:
                if (Page.ParentOf(row) is { } parent)
                    GoTo(parent);
                break;
            case Key.Delete when Page.CanDelete:
                DeleteSelected();
                break;
            default:
                e.Handled = false;
                break;
        }
    }

    private void GoTo(TreeRow row)
    {
        var index = Page.Rows.IndexOf(row);
        if (index < 0)
            return;
        List.SelectedIndex = index;
        List.ScrollIntoView(index);
        // rows out of sight exist only after the next layout
        Dispatcher.UIThread.Post(() => List.ContainerFromIndex(index)?.Focus(NavigationMethod.Directional), DispatcherPriority.Loaded);
    }

    private void DeleteSelected() => _ = Page.DeleteAsync(List.Selection.SelectedItems.OfType<TreeRow>().ToArray());
}
