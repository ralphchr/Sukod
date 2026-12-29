using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Selection;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Sukod.UI.Controls;

/// <summary>
/// A list where several rows can be marked, also by touch: a long press starts it, and then every tap marks or unmarks
/// one row until none is left.
/// </summary>
public class RowList : ListBox
{
    private IPointer? _finger;
    private bool _isHeld;
    private object? _pressed;
    private object? _justMarked;

    public RowList()
    {
        // the default one looks for every marked row in the new rows, which takes minutes when thousands are marked
        Selection = new SelectionModel<object> { SingleSelect = false };
        SelectionMode = SelectionMode.Multiple;
        SelectionChanged += (_, _) =>
        {
            if (Selection.Count == 0)
                SelectionMode = SelectionMode.Multiple;
        };
        // before a button in the row takes it
        AddHandler(PointerPressedEvent, (_, e) =>
        {
            // or a second finger would make the list forget the row that the first one still holds
            if (_finger != e.Pointer && _finger?.Captured is not null)
                return;
            (_finger, _isHeld, _pressed) = (e.Pointer, false, RowOf(e) is { } row ? ItemFromContainer(row) : null);
        }, RoutingStrategies.Tunnel);
        AddHandler(ScrollGestureEvent, (_, _) => Scrolled(), handledEventsToo: true);
    }

    /// <summary>True from a long press until no row is marked any more.</summary>
    public bool IsMarking => SelectionMode.HasFlag(SelectionMode.Toggle);

    protected override Type StyleKeyOverride => typeof(ListBox);

    public override bool UpdateSelectionFromEvent(Control container, RoutedEventArgs e)
    {
        // the end of the long press would unmark the row again
        return !(_isHeld && e is PointerEventArgs) && base.UpdateSelectionFromEvent(container, e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        // the list would mark or unmark every row on the way, so while marking only Space and Enter do that
        if (IsMarking && e.KeyModifiers == KeyModifiers.None && e.Key.ToNavigationDirection() is { } direction && direction.IsDirectional()
            && RowOf(e) is { } row && Presenter?.Panel is INavigableContainer panel)
        {
            GetNextControl(panel, direction, row, false)?.Focus(NavigationMethod.Directional);
            e.Handled = true;
            return;
        }

        base.OnKeyDown(e);
    }

    protected override void OnHolding(HoldingRoutedEventArgs e)
    {
        base.OnHolding(e);
        if (e.HoldingState != HoldingState.Started || RowOf(e) is not { } row)
            return;
        // the rows can change while a finger waits on one, and then the same place shows another entry
        if (ItemFromContainer(row) != _pressed)
            return;
        _isHeld = true;
        // a row that was only tapped or opened before, maybe out of sight by now, was never meant for this
        if (!IsMarking)
            Selection.Clear();
        SelectionMode = SelectionMode.Multiple | SelectionMode.Toggle;
        var index = IndexFromContainer(row);
        _justMarked = Selection.IsSelected(index) ? null : _pressed;
        Selection.Select(index);
    }

    // a finger that rested on a row before it scrolls never meant the row, which may be out of sight soon
    private void Scrolled()
    {
        if (!_isHeld || _justMarked is not { } item)
            return;
        _justMarked = null;
        // gone in the meantime means -1, and that would unmark the first row
        if (ItemsView.IndexOf(item) is >= 0 and var index)
            Selection.Deselect(index);
    }

    private static ListBoxItem? RowOf(RoutedEventArgs e) => (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(true);
}
