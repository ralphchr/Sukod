using Avalonia;
using Avalonia.Controls;

namespace Sukod.UI.Controls;

/// <summary>Places cards on twelve columns, with equal heights in a row. When it is narrow, every card gets a full row.</summary>
public class TilePanel : Panel
{
    public static readonly AttachedProperty<int> SpanProperty =
        AvaloniaProperty.RegisterAttached<TilePanel, Control, int>("Span", Columns);

    public static readonly StyledProperty<double> GapProperty = AvaloniaProperty.Register<TilePanel, double>(nameof(Gap), 16);

    private const int Columns = 12;
    private const double Narrow = 720;

    static TilePanel()
    {
        AffectsParentMeasure<TilePanel>(SpanProperty);
        AffectsMeasure<TilePanel>(GapProperty);
    }

    public double Gap
    {
        get => GetValue(GapProperty);
        set => SetValue(GapProperty, value);
    }

    public static int GetSpan(Control element) => element.GetValue(SpanProperty);

    public static void SetSpan(Control element, int value) => element.SetValue(SpanProperty, value);

    protected override Size MeasureOverride(Size availableSize) => Place(availableSize.Width, false);

    protected override Size ArrangeOverride(Size finalSize)
    {
        Place(finalSize.Width, true);
        return finalSize;
    }

    private Size Place(double width, bool arrange)
    {
        var column = (width + Gap) / Columns;
        var row = new List<(Control Tile, double X, double Width)>();
        double x = 0, y = 0;

        void EndRow()
        {
            if (row.Count == 0)
                return;
            var height = row.Max(cell => cell.Tile.DesiredSize.Height);
            if (arrange)
            {
                foreach (var (tile, left, tileWidth) in row)
                    tile.Arrange(new Rect(left, y, tileWidth, height));
            }

            y += height + Gap;
            x = 0;
            row.Clear();
        }

        foreach (var tile in Children.Where(child => child.IsVisible))
        {
            var span = width < Narrow ? Columns : Math.Clamp(GetSpan(tile), 1, Columns);
            // half a pixel of room for rounding
            if (x + span * column > width + Gap + 0.5)
                EndRow();
            var tileWidth = Math.Max(span * column - Gap, 0);
            if (!arrange)
                tile.Measure(new Size(tileWidth, double.PositiveInfinity));
            row.Add((tile, x, tileWidth));
            x += span * column;
        }

        EndRow();
        return new Size(width, Math.Max(y - Gap, 0));
    }
}
