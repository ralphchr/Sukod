using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Sukod.UI.Pages;

public partial class FileListView : UserControl
{
    public FileListView()
    {
        InitializeComponent();
        List.SelectionChanged += (_, _) => Selected();
        List.AddHandler(KeyDownEvent, KeyPressed, RoutingStrategies.Tunnel);
        List.DoubleTapped += (_, _) => ShowSelected();
        Show.Click += (_, _) => ShowSelected();
        Delete.Click += (_, _) => DeleteSelected();
    }

    private void Selected()
    {
        // a list that is left clears its selection when the page is already gone
        if (DataContext is not FileList files)
            return;
        files.SelectedCount = List.Selection.Count;
        if (List.SelectedItem is FileRow row)
            files.Mark(row);
    }

    private void KeyPressed(object? sender, KeyEventArgs e)
    {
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
