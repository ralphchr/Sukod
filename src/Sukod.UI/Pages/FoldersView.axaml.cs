using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace Sukod.UI.Pages;

public partial class FoldersView : UserControl
{
    public FoldersView()
    {
        InitializeComponent();
        List.SelectionChanged += (_, _) => Page.SelectedCount = List.Selection.Count;
        // before the list handles the keys itself
        List.AddHandler(KeyDownEvent, KeyPressed, RoutingStrategies.Tunnel);
        List.DoubleTapped += (_, e) =>
        {
            if ((e.Source as Control)?.DataContext is TreeRow row)
                _ = row.Toggle();
        };
        Delete.Click += (_, _) => DeleteSelected();
    }

    private FoldersPage Page => (FoldersPage)DataContext!;

    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        if (Page.Current is { } row)
            GoTo(row);
    }

    protected override void OnUnloaded(RoutedEventArgs e)
    {
        Page.Current = List.SelectedItem as TreeRow;
        base.OnUnloaded(e);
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
            case Key.Right when row.IsOpen && Page.Rows.IndexOf(row) + 1 is var next && next < Page.Rows.Count:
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
