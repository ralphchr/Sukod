using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Sukod.UI.Pages;

public partial class DuplicatesView : UserControl
{
    private bool _isUsingKeys;

    public DuplicatesView()
    {
        InitializeComponent();
        Copies.AddHandler(KeyDownEvent, KeyPressed, RoutingStrategies.Tunnel);
        Results.AddHandler(KeyDownEvent, (_, _) => _isUsingKeys = true, RoutingStrategies.Tunnel);
        Results.AddHandler(PointerPressedEvent, (_, _) => _isUsingKeys = false, RoutingStrategies.Tunnel);
        Body.AddHandler(RequestBringIntoViewEvent, KeepOffTheBars);
        Copies.DoubleTapped += (_, e) =>
        {
            // two quick clicks on a box are two changes of its mark, and the scroll bar is part of the list too
            if (e.Source is Control { DataContext: CopyRow } source && source.FindAncestorOfType<CheckBox>(true) is null)
                (DataContext as DuplicatesPage)?.ShowInFolders();
        };
    }

    // as in PageScroller, which can't be used here because it takes the page keys from the list
    private void KeepOffTheBars(object? sender, RequestBringIntoViewEventArgs e)
    {
        if (_isUsingKeys || (e.TargetObject is Control target && target.Classes.Contains(":focus-visible")))
            e.TargetRect = e.TargetRect.Inflate(new Thickness(0, Body.Margin.Top, 0, Body.Margin.Bottom));
    }

    private void KeyPressed(object? sender, KeyEventArgs e)
    {
        if (DataContext is not DuplicatesPage page || e.KeyModifiers != KeyModifiers.None || e.Key is not (Key.Space or Key.Enter or Key.Delete))
            return;
        // Tab leads to a row without selecting it
        if (e.Source is Control { DataContext: CopyRow row })
            page.Selected = row;
        if (e.Key is Key.Delete)
            _ = page.DeleteAsync();
        else if (e.Key is Key.Enter)
            page.ShowInFolders();
        else if (page.Selected is { } selected)
            selected.Mark = !selected.Mark;
        e.Handled = true;
    }
}
