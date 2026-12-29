using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Sukod.UI.Pages;

public partial class FileListView : UserControl
{
    public FileListView()
    {
        InitializeComponent();
        List.SelectionChanged += (_, _) => CountSelected();
        List.AddHandler(KeyDownEvent, KeyPressed, RoutingStrategies.Tunnel);
        List.DoubleTapped += (_, e) =>
        {
            // the scroll bar is part of the list too, two taps can mark and unmark a row, and two clicks on a box do the same
            if (!List.IsMarking && e.Source is Control { DataContext: FileRow } source && source.FindAncestorOfType<CheckBox>(true) is null)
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
        {
            (files.SelectedCount, files.OnlyRow) = (List.Selection.Count, List.Selection.Count == 1 ? List.SelectedItem as FileRow : null);
            files.AreFiles = !List.Selection.SelectedItems.OfType<FileRow>().Any(row => row.IsFolder);
        }
    }

    private void KeyPressed(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None)
            return;
        // while marking, Enter marks a row
        if (e.Key is Key.Enter && !List.IsMarking)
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
