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
    // fingers that rest on a row, with the row if they marked it. One that the system took away can stay in here
    private readonly Dictionary<IPointer, object?> _held = [];
    // of the last press, the only one that can become a long press
    private (IPointer? Finger, object? Row) _pressed;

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
            // the ones that were lifted meant what they marked
            foreach (var finger in _held.Keys.Where(finger => finger.Captured is null || finger == e.Pointer).ToArray())
                _held.Remove(finger);
            _pressed = (e.Pointer, RowOf(e) is { } row ? ItemFromContainer(row) : null);
        }, RoutingStrategies.Tunnel);
        // the end of a long press on a box would unmark the row again, as in UpdateSelectionFromEvent
        AddHandler(PointerReleasedEvent, (_, e) =>
            e.Handled |= _held.ContainsKey(e.Pointer) && (e.Source as Visual)?.FindAncestorOfType<CheckBox>(true) is not null, RoutingStrategies.Tunnel);
        AddHandler(ScrollGestureEvent, (_, _) => Scrolled(), handledEventsToo: true);
    }

    /// <summary>True from a long press until no row is marked any more.</summary>
    public bool IsMarking => SelectionMode.HasFlag(SelectionMode.Toggle);

    protected override Type StyleKeyOverride => typeof(ListBox);

    public override bool UpdateSelectionFromEvent(Control container, RoutedEventArgs e)
    {
        // the end of the long press would unmark the row again
        return !(e is PointerEventArgs { Pointer: var finger } && _held.ContainsKey(finger)) && base.UpdateSelectionFromEvent(container, e);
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
        if (e.HoldingState != HoldingState.Started || RowOf(e) is not { } row || _pressed.Finger is not { } finger)
            return;
        // the rows can change while a finger waits on one, and then the same place shows another entry
        if (ItemFromContainer(row) != _pressed.Row)
            return;
        // a row that was only tapped or opened before, maybe out of sight by now, was never meant for this
        if (!IsMarking)
            Selection.Clear();
        SelectionMode = SelectionMode.Multiple | SelectionMode.Toggle;
        var index = IndexFromContainer(row);
        _held[finger] = Selection.IsSelected(index) ? null : _pressed.Row;
        Selection.Select(index);
    }

    // a finger that rested on a row before it scrolls never meant the row, which may be out of sight soon
    private void Scrolled()
    {
        foreach (var (finger, row) in _held.ToArray())
        {
            _held[finger] = null;
            // gone in the meantime means -1, and that would unmark the first row
            if (row is not null && ItemsView.IndexOf(row) is >= 0 and var index)
                Selection.Deselect(index);
        }
    }

    private static ListBoxItem? RowOf(RoutedEventArgs e) => (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(true);
}
