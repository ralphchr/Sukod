using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Sukod.Core;

namespace Sukod.UI.Controls;

/// <summary>The biggest entries of a folder and all others together, as slices of a ring with a numbered line for each.</summary>
public class PieChart : EntryChart
{
    private const int Biggest = 6;
    private const double RowHeight = 44;
    private const double Space = 24;

    private readonly Ring _ring;
    private readonly TextBlock _least = new() { Text = "at least", Classes = { "small", "soft" }, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly SizeText _total = new() { Classes = { "figure" }, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock _name = new() { Classes = { "small", "soft", "cut" }, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly StackPanel _middle;
    private List<Row> _rows = [];

    public PieChart()
    {
        _ring = new Ring(this);
        _middle = new StackPanel { Children = { _least, _total, _name }, IsHitTestVisible = false };
        Children.Add(_ring);
        Children.Add(_middle);
    }

    /// <summary>Height that is on screen at once. The lines beside the ring can need more and scroll.</summary>
    public double Seen
    {
        get;
        set
        {
            field = value;
            InvalidateMeasure();
        }
    } = double.PositiveInfinity;

    protected override IReadOnlyList<ChartItem> Items => _rows;

    protected override Action Prepare(FileTree tree, FolderContent content, int folder, Size area, CancellationToken cancel)
    {
        var shares = ChildShares.Of(content, folder, Biggest, cancel);
        var total = shares.Sum(share => share.Size);
        return () =>
        {
            Clear();
            _rows = shares.Select((share, i) => new Row(this, tree, share, i + 1, Texts.Share(share.Size, total))).ToList();
            Children.AddRange(_rows);
            _total.Bytes = total;
            _least.IsVisible = IsPartial;
            _name.Text = folder == FileTree.Root ? tree.RootPath : tree.Name(folder);
            _ring.IsVisible = _middle.IsVisible = _rows.Count > 0;
        };
    }

    protected override void Clear()
    {
        Children.RemoveAll(_rows);
        _rows = [];
        _ring.IsVisible = _middle.IsVisible = false;
    }

    protected override bool ShowsTotal => true;

    protected override ChartItem? Next(ChartItem from, Key arrow) =>
        _rows.ElementAtOrDefault(_rows.IndexOf((Row)from) + (arrow is Key.Right or Key.Down ? 1 : -1));

    protected override ChartItem? ItemAt(RoutedEventArgs e)
    {
        var slice = e switch
        {
            PointerEventArgs pointer => _ring.SliceAt(pointer.GetPosition(_ring)),
            TappedEventArgs tap => _ring.SliceAt(tap.GetPosition(_ring)),
            _ => null,
        };
        return slice ?? base.ItemAt(e);
    }

    protected override void MarksChanged()
    {
        base.MarksChanged();
        _ring.InvalidateVisual();
    }

    protected override double MeasurePicture(Size room)
    {
        var (ring, rows) = Places(room);
        _ring.Measure(ring.Size);
        _total.FontSize = ring.Width / 8;
        _middle.Measure(Hole(ring).Size);
        foreach (var row in _rows)
            row.Measure(rows.Size.WithHeight(RowHeight));
        return Math.Max(ring.Bottom, rows.Bottom);
    }

    protected override void ArrangePicture(Rect area)
    {
        var (ring, rows) = Places(area.Size);
        // the same space above and below when there is more room than needed
        var down = Math.Max(0, area.Height - Math.Max(ring.Bottom, rows.Bottom)) / 2;
        _ring.Arrange(ring.Translate(new Vector(0, down)));
        var hole = Hole(ring);
        _middle.Arrange(new Rect(hole.X, hole.Center.Y - _middle.DesiredSize.Height / 2 + down, hole.Width, _middle.DesiredSize.Height));
        for (var i = 0; i < _rows.Count; i++)
            _rows[i].Arrange(new Rect(rows.X, rows.Y + i * RowHeight + down, rows.Width, RowHeight));
    }

    /// <summary>The ring beside its lines, or above them where it is narrow.</summary>
    private (Rect Ring, Rect Rows) Places(Size room)
    {
        var height = _rows.Count * RowHeight;
        if (room.Width < 560)
        {
            var small = double.IsFinite(room.Height) ? Math.Clamp(room.Height - height - Space / 2, 160, 240) : 240;
            return (new Rect((room.Width - small) / 2, 0, small, small), new Rect(0, small + Space / 2, room.Width, height));
        }

        var size = Math.Clamp(Math.Min(Math.Min(room.Height, Seen), room.Width * 0.4), 180, 360);
        var most = Math.Max(size, height);
        var width = Math.Min(room.Width - size - Space * 2, 520);
        // both together in the middle
        var left = (room.Width - size - Space * 2 - width) / 2;
        var top = Math.Max(Math.Min(most, Seen) - size, 0) / 2;
        return (new Rect(left, top, size, size), new Rect(left + size + Space * 2, (most - height) / 2, width, height));
    }

    /// <summary>A square inside the ring where text has room.</summary>
    private static Rect Hole(Rect ring) => ring.Deflate(ring.Width * 0.25);

    /// <summary>All slices, clockwise from the top.</summary>
    private sealed class Ring(PieChart chart) : Control
    {
        // a marked slice sticks out by this much
        private const double Grown = 6;
        private const double Gap = 2;

        private double Outer => Bounds.Width / 2 - Grown;

        private double Inner => Outer * 0.66;

        public ChartItem? SliceAt(Point place)
        {
            var (x, y) = (place.X - Bounds.Width / 2, place.Y - Bounds.Height / 2);
            var distance = Math.Sqrt(x * x + y * y);
            if (!IsVisible || distance < Inner || distance > Outer + Grown)
                return null;
            var turn = Math.Atan2(x, -y) / Math.Tau;
            turn = turn < 0 ? turn + 1 : turn;
            foreach (var row in chart._rows)
            {
                if (turn < row.Share)
                    return row;
                turn -= row.Share;
            }

            return null;
        }

        public override void Render(DrawingContext context)
        {
            // also reacts to the pointer next to a slice, so that leaving one is noticed
            context.DrawRectangle(Brushes.Transparent, null, new Rect(Bounds.Size));
            var start = 0.0;
            foreach (var row in chart._rows)
            {
                Draw(context, row, start);
                start += row.Share;
            }

            if (start == 0)
                Stroke(context, ChartColours.Brush(this, "Track"), Outer, 0, 1);
        }

        private void Draw(DrawingContext context, Row row, double start)
        {
            var outer = row.IsMarked || row.IsPointed ? Outer + Grown : Outer;
            // too thin to see. Its two ends would be the same point, and the arc between them could go in any direction
            if (row.Share * Math.Tau * Outer < 0.1)
                return;
            Stroke(context, ChartColours.Brush(this, row.Category), outer, start, row.Share);
            if (row.IsGroup)
                Stroke(context, ChartColours.Stripes(this, row.Category), outer, start, row.Share);

            var middle = (Inner + Outer) / 2;
            if (row.IsGroup || row.Share * Math.Tau * middle < 26)
                return;
            var number = new FormattedText(
                row.Number, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface(TextElement.GetFontFamily(this), weight: FontWeight.Medium), 15, ChartColours.Brush(this, ChartColours.Text(row.Category)));
            var place = At(middle, start + row.Share / 2);
            context.DrawText(number, new Point(place.X - number.Width / 2, place.Y - number.Height / 2));
        }

        private void Stroke(DrawingContext context, IBrush brush, double outer, double start, double share)
        {
            var (radius, pen) = ((Inner + outer) / 2, new Pen(brush, outer - Inner));
            if (share > 0.9999)
            {
                context.DrawEllipse(null, pen, new Rect(Bounds.Size).Center, radius, radius);
                return;
            }

            // very thin slices keep at least half of their width
            var gap = Math.Min(Gap / (Math.Tau * radius), share / 2);
            var arc = new StreamGeometry();
            using (var draw = arc.Open())
            {
                draw.BeginFigure(At(radius, start + gap / 2), false);
                draw.ArcTo(At(radius, start + share - gap / 2), new Size(radius, radius), 0, share - gap > 0.5, SweepDirection.Clockwise);
                draw.EndFigure(false);
            }

            context.DrawGeometry(null, pen, arc);
        }

        private Point At(double radius, double turn) => new(
            Bounds.Width / 2 + radius * Math.Sin(turn * Math.Tau), Bounds.Height / 2 - radius * Math.Cos(turn * Math.Tau));
    }

    /// <summary>What a slice is, with the same number and colour.</summary>
    private sealed class Row : ChartItem
    {
        public Row(EntryChart chart, FileTree tree, ChildShare share, int number, double part)
            : base(chart, tree, share.Index, share.Size, share.IsIncomplete, share.Others, part, share.Category, LabelOf(tree, share))
        {
            Number = number.ToString(CultureInfo.CurrentCulture);
            Padding = new Thickness(8, 0, 12, 0);
            var badge = new Panel { Children = { new ChartSwatch(Category, IsGroup, 24, 12) }, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
            if (!IsGroup)
            {
                var text = new TextBlock
                {
                    Text = Number, Classes = { "small", "strong" }, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                };
                ChartColours.SetText(text, ChartColours.Text(Category));
                badge.Children.Add(text);
            }

            var name = Lines(Label, Kind(tree, share));
            var size = Lines(SizeText, ShareText);
            size.Margin = new Thickness(16, 0, 0, 0);
            foreach (var line in size.Children)
                line.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(name, 1);
            Grid.SetColumn(size, 2);
            Child = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Children = { badge, name, size } };
        }

        public string Number { get; }

        public override void Render(DrawingContext context)
        {
            var fill = IsMarked ? ChartColours.Brush(this, "Track") : IsPointed ? ChartColours.Brush(this, "Hairline") : Brushes.Transparent;
            context.DrawRectangle(fill, null, new Rect(Bounds.Size), 12, 12);
            if (IsFocused || IsPlace)
                context.DrawRectangle(null, new Pen(ChartColours.Brush(this, "Ink"), 2), new Rect(Bounds.Size).Deflate(1), 11, 11);
        }

        private static StackPanel Lines(string first, string second) => new()
        {
            VerticalAlignment = VerticalAlignment.Center,
            Children = { new TextBlock { Text = first, Classes = { "strong", "cut" } }, new TextBlock { Text = second, Classes = { "small", "soft", "cut" } } },
        };

        private static string LabelOf(FileTree tree, ChildShare share) =>
            !share.IsOthers ? tree.Name(share.Index) : Others(share.Others);

        private static string Kind(FileTree tree, ChildShare share)
        {
            if (!share.IsOthers && !tree.IsFolder(share.Index))
                return TreeQueries.CategoryOf(tree.Name(share.Index)).ToString();
            var mostly = share.Category is { } category ? Mostly(category) : share.IsIncomplete ? "unknown content" : "no size";
            return share.IsOthers ? char.ToUpperInvariant(mostly[0]) + mostly[1..] : $"Folder, {mostly}";
        }
    }
}
