using Avalonia.Controls;
using Avalonia.Controls.Selection;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Sukod.UI.Pages;

public partial class FileListView : UserControl
{
    public FileListView()
    {
        InitializeComponent();
        // the default one looks for every marked row in the new rows, which takes minutes when thousands are marked
        List.Selection = new SelectionModel<FileRow> { SingleSelect = false };
        List.SelectionChanged += (_, _) => CountSelected();
        List.AddHandler(KeyDownEvent, KeyPressed, RoutingStrategies.Tunnel);
        List.DoubleTapped += (_, e) =>
        {
            // the scroll bar is part of the list too
            if (e.Source is Control { DataContext: FileRow })
                ShowSelected();
        };
        Show.Click += (_, _) => ShowSelected();
        Delete.Click += (_, _) => DeleteSelected();
    }

    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        // the page still knows what was marked when it was left
        CountSelected();
    }

    private void CountSelected()
    {
        // a list that is left clears its selection when the page is already gone
        if (DataContext is FileList files)
            files.SelectedCount = List.Selection.Count;
    }

    private void KeyPressed(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None)
            return;
        if (e.Key is Key.Enter)
            ShowSelected();
        else if (e.Key is Key.Delete)
            DeleteSelected();
        else
            return;
        e.Handled = true;
    }

    private void ShowSelected()
    {
        if (DataContext is FileList files && List.SelectedItem is FileRow row)
            files.ShowInFolders(row);
    }

    private void DeleteSelected()
    {
        if (DataContext is FileList { CanDelete: true, HasSelection: true } files)
            _ = files.DeleteAsync(List.Selection.SelectedItems.OfType<FileRow>().ToArray());
    }
}
