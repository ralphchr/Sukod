using Avalonia;
using Avalonia.Controls;

namespace Sukod.UI.Controls;

/// <summary>
/// Places its three parts at the left, middle and right. The middle one is at the bottom on narrow screens and when there
/// is no room for it, and starts at the left when the first one is hidden.
/// </summary>
public class FloatingBar : Panel
{
    public static readonly DirectProperty<FloatingBar, bool> IsStackedProperty =
        AvaloniaProperty.RegisterDirect<FloatingBar, bool>(nameof(IsStacked), bar => bar.IsStacked);

    private const double Gap = 12;

    private bool _isStacked;
    private bool _isLow;

    public bool IsStacked
    {
        get => _isStacked;
        private set => SetAndRaise(IsStackedProperty, ref _isStacked, value);
    }

    /// <summary>On a low screen a row at the bottom costs too much, so the middle part goes there only when nothing else is left.</summary>
    public bool IsLow
    {
        get => _isLow;
        set
        {
            _isLow = value;
            InvalidateMeasure();
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (var part in Children)
            part.Measure(availableSize);
        var needed = Children.Where(part => part.IsVisible).Sum(part => part.DesiredSize.Width + Gap) - Gap;
        IsStacked = (availableSize.Width < MainView.Narrow && !IsLow) || needed > availableSize.Width;
        return new Size(availableSize.Width, Children.Max(part => part.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var (left, middle, right) = (Children[0], Children[1], Children[2]);
        left.Arrange(new Rect(left.DesiredSize));
        right.Arrange(new Rect(new Point(finalSize.Width - right.DesiredSize.Width, 0), right.DesiredSize));
        var x = (finalSize.Width - middle.DesiredSize.Width) / 2;
        middle.Arrange(new Rect(IsStacked
            ? new Point(x, finalSize.Height - middle.DesiredSize.Height)
            : !left.IsVisible ? default
            : new Point(Math.Clamp(x, left.DesiredSize.Width + Gap, finalSize.Width - right.DesiredSize.Width - Gap - middle.DesiredSize.Width), 0),
            middle.DesiredSize));
        return finalSize;
    }
}
