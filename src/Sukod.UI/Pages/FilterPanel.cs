using Avalonia;
using Avalonia.Controls;

namespace Sukod.UI.Pages;

/// <summary>Wraps filters. Where they are one row that scrolls sideways, those in use come first, so nobody overlooks one.</summary>
public sealed class FilterPanel : WrapPanel
{
    private bool _isOneRow;

    public FilterPanel()
    {
        // a filter that gets the focus stops a little before the edge of the screen
        AddHandler(RequestBringIntoViewEvent, (_, e) => e.TargetRect = e.TargetRect.Inflate(new Thickness(Margin.Left, 0)));
    }

    protected override Size MeasureOverride(Size constraint)
    {
        _isOneRow = double.IsInfinity(constraint.Width);
        return base.MeasureOverride(constraint);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        // the Tab key goes the same way
        foreach (var child in Children)
            child.TabIndex = !_isOneRow || child.Classes.Contains("active") ? 0 : child is Button ? 1 : 2;
        if (!_isOneRow)
            return base.ArrangeOverride(finalSize);
        var left = 0.0;
        foreach (var child in Children.Where(child => child.IsVisible).OrderBy(child => child.TabIndex))
        {
            child.Arrange(new Rect(left, 0, child.DesiredSize.Width, finalSize.Height));
            left += child.DesiredSize.Width + ItemSpacing;
        }

        return finalSize;
    }
}
