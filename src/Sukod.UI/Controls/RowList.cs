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
    private bool _isHeld;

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
    }

    /// <summary>True from a long press until no row is marked any more.</summary>
    public bool IsMarking => SelectionMode.HasFlag(SelectionMode.Toggle);

    protected override Type StyleKeyOverride => typeof(ListBox);

    public override bool UpdateSelectionFromEvent(Control container, RoutedEventArgs e)
    {
        if (e.RoutedEvent == PointerPressedEvent)
            _isHeld = false;
        // the end of the long press would unmark the row again
        return !_isHeld && base.UpdateSelectionFromEvent(container, e);
    }

    protected override void OnHolding(HoldingRoutedEventArgs e)
    {
        base.OnHolding(e);
        if (e.HoldingState != HoldingState.Started || (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(true) is not { } row)
            return;
        _isHeld = true;
        SelectionMode = SelectionMode.Multiple | SelectionMode.Toggle;
        Selection.Select(IndexFromContainer(row));
    }
}
