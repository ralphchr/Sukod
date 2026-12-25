using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Sukod.Core;

namespace Sukod.UI.Controls;

/// <summary>A folder as tiles that are as big as their content. Folders show what is inside them, coloured by file category.</summary>
public class TreemapView : EntryChart
{
    private const double Smallest = 12;
    private const double Corner = 8;
    private const double Between = 1.5;

    private readonly Mosaic _mosaic = new();
    private readonly ChartLegend _legend = new();
    private List<Tile> _tiles = [];
    private Size _laidOutFor;

    public TreemapView()
    {
        Children.Add(_mosaic);
        Children.Add(_legend);
    }

    protected override IReadOnlyList<ChartItem> Items => _tiles;

    protected override Action Prepare(FileTree tree, int folder, EntryFilter filter, Size area, CancellationToken cancel)
    {
        var layout = Treemap.LayOut(tree, folder, area.Width, area.Height - LegendRoom, filter, Smallest, cancel);
        var total = layout.TakeWhile(tile => tile.Depth == 1).Sum(tile => tile.Size);
        var pieces = Piece.From(tree, layout);
        return () =>
        {
            Children.RemoveAll(_tiles);
            // the content of deeper folders comes after all entries of this one
            _tiles = layout.TakeWhile(tile => tile.Depth == 1).Select(tile => new Tile(this, tree, tile, Texts.Share(tile.Size, total))).ToList();
            Children.AddRange(_tiles);
            _mosaic.Pieces = pieces;
            _mosaic.InvalidateVisual();
        };
    }

    protected override ChartItem? Next(ChartItem from, Key arrow)
    {
        // tiles have no gaps between them, so the one right behind the middle of this edge is the neighbour
        const double behind = 0.01;
        var place = ((Tile)from).Place;
        var target = arrow switch
        {
            Key.Left => new Point(place.X - behind, place.Center.Y),
            Key.Right => new Point(place.Right + behind, place.Center.Y),
            Key.Up => new Point(place.Center.X, place.Y - behind),
            _ => new Point(place.Center.X, place.Bottom + behind),
        };
        return _tiles.Find(tile => CanSee(tile) && tile.Place.ContainsExclusive(target));
    }

    protected override bool CanSee(ChartItem item) => ((Tile)item).Place is { Width: >= 4, Height: >= 4 };

    protected override double MeasurePicture(Size room)
    {
        _legend.Measure(new Size(room.Width, double.PositiveInfinity));
        var height = double.IsFinite(room.Height) ? room.Height : Math.Clamp(room.Width * 0.6, 320, 560) + LegendRoom;
        _mosaic.Measure(room);
        foreach (var tile in _tiles)
            tile.Measure(tile.Place.Size);
        return height;
    }

    protected override void ArrangePicture(Rect area)
    {
        _legend.Arrange(new Rect(0, area.Bottom - _legend.DesiredSize.Height, area.Width, _legend.DesiredSize.Height));
        _mosaic.Arrange(new Rect(0, 0, area.Width, Math.Max(area.Height - LegendRoom, 0)));
        foreach (var tile in _tiles)
            tile.Arrange(tile.Place);
        if (area.Size == _laidOutFor)
            return;
        _laidOutFor = area.Size;
        // children can't change in the middle of a layout
        Dispatcher.UIThread.Post(Refresh);
    }

    private double LegendRoom => _legend.DesiredSize.Height + 12;

    /// <summary>A tile without anything inside it, ready to draw.</summary>
    private readonly record struct Piece(Rect Place, int Depth, FileCategory? Category, bool IsSeveral, Rect Around)
    {
        public static List<Piece> From(FileTree tree, IReadOnlyList<TreemapTile> layout)
        {
            var opened = layout.Where(tile => tile.Depth > 1).Select(tile => tile.IsGroup ? tile.Index : tree.Parent(tile.Index)).ToHashSet();
            var places = layout.Where(tile => tile.Depth == 1 && !tile.IsGroup).ToDictionary(tile => tile.Index, PlaceOf);
            var around = default(Rect);
            var pieces = new List<Piece>();
            foreach (var tile in layout)
            {
                // everything inside one of the outer folders follows its first level
                if (tile.Depth == 1)
                    around = PlaceOf(tile);
                else if (tile.Depth == 2)
                    around = places[tile.IsGroup ? tile.Index : tree.Parent(tile.Index)];
                var isFolder = !tile.IsGroup && tree.IsFolder(tile.Index);
                if (!isFolder || !opened.Contains(tile.Index))
                    pieces.Add(new Piece(PlaceOf(tile), tile.Depth, tile.Category, tile.IsGroup || isFolder, around));
            }

            return pieces;
        }
    }

    private static Rect PlaceOf(TreemapTile tile) => new(tile.X, tile.Y, tile.Width, tile.Height);

    private static Rect Shrink(Rect place, double by) => place.Deflate(new Thickness(Math.Min(by, place.Width / 4), Math.Min(by, place.Height / 4)));

    /// <summary>Draws all tiles at once, because thousands of controls would be slow.</summary>
    private sealed class Mosaic : Control
    {
        public List<Piece> Pieces { get; set; } = [];

        public override void Render(DrawingContext context)
        {
            var fills = Enum.GetValues<FileCategory>().ToDictionary(category => category, category => ChartColours.Brush(this, ChartColours.For(category).Fill));
            var stripes = ChartColours.Stripes(this);
            foreach (var around in Pieces.GroupBy(piece => piece.Around))
            {
                // clear gaps between the outer entries only, so each folder stays one shape
                using (context.PushClip(new RoundedRect(Shrink(around.Key, Between), Corner)))
                {
                    foreach (var piece in around)
                    {
                        var (place, corner) = piece.Depth == 1 ? (piece.Place, 0) : (Shrink(piece.Place, 0.5), 2);
                        context.DrawRectangle(fills[piece.Category ?? FileCategory.Other], null, place, corner, corner);
                        if (piece.IsSeveral)
                            context.DrawRectangle(stripes, null, place, corner, corner);
                    }
                }
            }
        }
    }

    /// <summary>One entry of the folder: the part of the mosaic that can be marked, with its name when there is room.</summary>
    private sealed class Tile : ChartItem
    {
        public Tile(EntryChart chart, FileTree tree, TreemapTile tile, double share)
            : base(chart, tile.Index, tile.Size, tile.Grouped, share, tile.Category, LabelOf(tree, tile))
        {
            Place = PlaceOf(tile);
            const double lineHeight = 18, margin = 8;
            var room = Place.Size.Deflate(new Thickness(margin));
            // colours and stripes change from place to place there, so the name gets a surface of its own
            var needsPlate = tile.IsGroup || tree.IsFolder(tile.Index);
            if (room.Width < 56 || room.Height < lineHeight + (needsPlate ? 8 : 0))
                return;

            var text = new StackPanel { Children = { new TextBlock { Text = Label, Classes = { "small", "strong", "cut" } } } };
            if (room.Height >= lineHeight * 2 + 8)
                text.Children.Add(new TextBlock { Text = ByteSize.Format(tile.Size), Classes = { "small", "cut" } });
            foreach (var line in text.Children.OfType<TextBlock>())
                ChartColours.SetText(line, needsPlate ? "Ink" : ChartColours.For(Category).Text);
            Child = needsPlate ? Plate(text) : text;
            (Child.Margin, Child.HorizontalAlignment, Child.VerticalAlignment) =
                (new Thickness(margin), Avalonia.Layout.HorizontalAlignment.Left, Avalonia.Layout.VerticalAlignment.Top);
        }

        public Rect Place { get; }

        public override void Render(DrawingContext context)
        {
            var shape = Shrink(new Rect(Bounds.Size), Between);
            // a see-through fill also makes the whole tile react to the pointer
            context.DrawRectangle(Brushes.Transparent, null, new Rect(Bounds.Size));
            var ink = ChartColours.Brush(this, "Ink");
            if (IsPointed)
            {
                using (context.PushOpacity(0.12))
                    context.DrawRectangle(ink, null, shape, Corner, Corner);
            }

            if (!IsMarked)
                return;
            // two lines, so one of them stands out from any colour
            context.DrawRectangle(null, new Pen(ink, 3), Shrink(shape, 1.5), Corner, Corner);
            context.DrawRectangle(null, new Pen(ChartColours.Brush(this, "Canvas"), 2), Shrink(shape, 4), Corner - 3, Corner - 3);
        }

        private static Border Plate(Control text) => new()
        {
            Child = text, Padding = new Thickness(8, 4), CornerRadius = new CornerRadius(6),
            [!Border.BackgroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Card"),
        };

        private static string LabelOf(FileTree tree, TreemapTile tile) =>
            !tile.IsGroup ? tree.Name(tile.Index) : tile.Grouped == 1 ? "1 small item" : $"{Texts.Number(tile.Grouped)} small items";
    }
}
