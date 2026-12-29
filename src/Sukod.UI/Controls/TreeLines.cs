using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Sukod.UI.Controls;

/// <summary>
/// The lines that lead to one row of a tree, drawn to the left of it: one for every open folder around it, in the colour of
/// that folder, and from the last one a curve into the row.
/// </summary>
public class TreeLines : Control
{
    public static readonly StyledProperty<Thickness> IndentProperty = AvaloniaProperty.Register<TreeLines, Thickness>(nameof(Indent));

    public static readonly StyledProperty<double> StepProperty = AvaloniaProperty.Register<TreeLines, double>(nameof(Step), 1);

    public static readonly StyledProperty<double> ArrowMiddleProperty = AvaloniaProperty.Register<TreeLines, double>(nameof(ArrowMiddle));

    public static readonly StyledProperty<double> ReachProperty = AvaloniaProperty.Register<TreeLines, double>(nameof(Reach));

    public static readonly StyledProperty<IReadOnlyList<string>> ColoursProperty =
        AvaloniaProperty.Register<TreeLines, IReadOnlyList<string>>(nameof(Colours), []);

    private const double Curve = 10;
    private const double Thickness = 1.5;

    static TreeLines()
    {
        AffectsRender<TreeLines>(IndentProperty, StepProperty, ArrowMiddleProperty, ReachProperty, ColoursProperty);
        IsHitTestVisibleProperty.OverrideDefaultValue<TreeLines>(false);
    }

    public TreeLines() => ActualThemeVariantChanged += (_, _) => InvalidateVisual();

    /// <summary>How far the row is moved in.</summary>
    public Thickness Indent
    {
        get => GetValue(IndentProperty);
        set => SetValue(IndentProperty, value);
    }

    /// <summary>How far each folder moves its content in.</summary>
    public double Step
    {
        get => GetValue(StepProperty);
        set => SetValue(StepProperty, value);
    }

    /// <summary>From the start of a row to the middle of its arrow. The line to its content is right below that.</summary>
    public double ArrowMiddle
    {
        get => GetValue(ArrowMiddleProperty);
        set => SetValue(ArrowMiddleProperty, value);
    }

    /// <summary>Where the curve ends, from the start of the row.</summary>
    public double Reach
    {
        get => GetValue(ReachProperty);
        set => SetValue(ReachProperty, value);
    }

    /// <summary>Names of the theme colours of the folders around the row, the nearest one first.</summary>
    public IReadOnlyList<string> Colours
    {
        get => GetValue(ColoursProperty);
        set => SetValue(ColoursProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        // very deep rows stop moving in, and then only the nearest folders have room for a line
        var count = Math.Min(Colours.Count, (int)Math.Round(Indent.Left / Step));
        if (count == 0)
            return;
        // half a point more, so that a line fills one pixel instead of half of two
        var last = ArrowMiddle - Step + 0.5;
        for (var i = 0; i < count; i++)
            context.DrawLine(PenOf(i), new Point(last - i * Step, 0), new Point(last - i * Step, Bounds.Height));
        var middle = Math.Floor(Bounds.Height / 2) + 0.5;
        var curve = Math.Min(Curve, Reach - last);
        var geometry = new StreamGeometry();
        using (var path = geometry.Open())
        {
            path.BeginFigure(new Point(last, middle - curve), false);
            path.ArcTo(new Point(last + curve, middle), new Size(curve, curve), 0, false, SweepDirection.CounterClockwise);
            path.LineTo(new Point(Reach, middle));
            path.EndFigure(false);
        }

        context.DrawGeometry(null, PenOf(0), geometry);

        Pen PenOf(int folder) => new(ChartColours.Line(this, Colours[folder]), Thickness);
    }
}
