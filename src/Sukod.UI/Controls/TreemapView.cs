using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Sukod.Core;

namespace Sukod.UI.Controls;

/// <summary>A folder as tiles that are as big as their content. Folders show what is inside them, coloured by file category.</summary>
public class TreemapView : EntryChart
{
    private const double Smallest = 12;
    // each is a control of its own, for the keyboard and screen readers, and with a name it takes the window up to 0.25 ms
    private const int Most = 200;
    private const double Corner = 8;
    private const double Between = 1.5;

    private readonly Mosaic _mosaic = new();
    private readonly ChartLegend _legend = new();
    private List<Tile> _tiles = [];

    public TreemapView()
    {
        Children.Add(_mosaic);
        Children.Add(_legend);
    }

    protected override IReadOnlyList<ChartItem> Items => _tiles;

    protected override Action Prepare(FileTree tree, FolderContent content, int folder, Size area, CancellationToken cancel)
    {
        var layout = Treemap.LayOut(content, folder, area.Width, PictureHeight(area.Height), Smallest, Most, cancel);
        var total = layout.TakeWhile(tile => tile.Depth == 1).Sum(tile => tile.Size);
        var pieces = Piece.From(tree, layout);
        return () =>
        {
            Clear();
            // the content of deeper folders comes after all entries of this one
            _tiles = layout.TakeWhile(tile => tile.Depth == 1).Select(tile => new Tile(this, tree, tile, Texts.Share(tile.Size, total))).ToList();
            Children.AddRange(_tiles);
            // keeps its place, because the tiles were made for the room it leaves
            _legend.Opacity = _tiles.Count > 0 && HasLegend(area.Height) ? 1 : 0;
            _mosaic.Pieces = pieces;
        };
    }

    protected override void Clear()
    {
        Children.RemoveAll(_tiles);
        (_tiles, _mosaic.Pieces, _legend.Opacity) = ([], [], 0);
        _mosaic.InvalidateVisual();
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

    protected override bool DependsOnSize => true;

    protected override bool CanSee(ChartItem item) => ((Tile)item).Place is { Width: >= 4, Height: >= 4 };

    protected override double MeasurePicture(Size room)
    {
        _legend.Measure(new Size(LegendWidth(room), double.PositiveInfinity));
        var height = double.IsFinite(room.Height) ? room.Height : Math.Clamp(room.Width * 0.6, 320, 560) + LegendRoom;
        _mosaic.Measure(room);
        foreach (var tile in _tiles)
            tile.Measure(tile.Place.Size);
        return height;
    }

    protected override void ArrangePicture(Rect area)
    {
        _legend.Arrange(new Rect(0, area.Bottom - _legend.DesiredSize.Height, LegendWidth(area.Size), _legend.DesiredSize.Height));
        _mosaic.Arrange(new Rect(0, 0, area.Width, PictureHeight(area.Height)));
        foreach (var tile in _tiles)
            tile.Arrange(tile.Place);
    }

    // never under the scroll bar of a small screen
    private static double LegendWidth(Size room) => Math.Max(room.Width - 8, 0);

    private double LegendRoom => _legend.DesiredSize.Height + 12;

    // the picture is worth more than the names of its colours
    private bool HasLegend(double height) => height - LegendRoom >= 100;

    private double PictureHeight(double height) => HasLegend(height) ? height - LegendRoom : height;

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

    // small tiles would look like dots
    private static double CornerOf(Rect place, double most) => Math.Min(most, Math.Min(place.Width, place.Height) / 6);

    /// <summary>Draws all tiles at once, because thousands of controls would be slow.</summary>
    private sealed class Mosaic : Control
    {
        public List<Piece> Pieces { get; set; } = [];

        public override void Render(DrawingContext context)
        {
            var fills = Enum.GetValues<FileCategory>().ToDictionary(
                category => category, category => (Colour: ChartColours.Brush(this, category), Stripes: ChartColours.Stripes(this, category)));
            foreach (var around in Pieces.GroupBy(piece => piece.Around))
            {
                // clear gaps between the outer entries only, so each folder stays one shape
                var outer = Shrink(around.Key, Between);
                using (context.PushClip(new RoundedRect(outer, CornerOf(outer, Corner))))
                {
                    foreach (var piece in around)
                    {
                        var place = piece.Depth == 1 ? piece.Place : Shrink(piece.Place, 0.5);
                        var corner = piece.Depth == 1 ? 0 : CornerOf(place, 2);
                        var fill = fills[piece.Category ?? FileCategory.Other];
                        context.DrawRectangle(fill.Colour, null, place, corner, corner);
                        if (piece.IsSeveral)
                            context.DrawRectangle(fill.Stripes, null, place, corner, corner);
                    }
                }
            }
        }
    }

    /// <summary>One entry of the folder: the part of the mosaic that can be marked, with its name when there is room.</summary>
    private sealed class Tile : ChartItem
    {
        public Tile(EntryChart chart, FileTree tree, TreemapTile tile, double share)
            : base(chart, tree, tile.Index, tile.Size, tile.IsIncomplete, tile.Grouped, share, tile.Category, LabelOf(tree, tile))
        {
            Place = PlaceOf(tile);
            const double lineHeight = 18, margin = 8;
            var room = Place.Size.Deflate(new Thickness(margin));
            // colours and stripes change from place to place there, so the name gets a surface of its own
            var needsPlate = tile.IsGroup || tree.IsFolder(tile.Index);
            if (room.Width < 56 || room.Height < lineHeight + (needsPlate ? 8 : 0))
                return;

            var text = new StackPanel { Children = { new TextBlock { Text = Label, Classes = { "small", "strong", "cut" } } } };
            // half a number would be a wrong one, and a character needs about 7 px
            if (room.Height >= lineHeight * 2 + 8 && room.Width - (needsPlate ? 16 : 0) >= SizeText.Length * 7)
                text.Children.Add(new TextBlock { Text = SizeText, Classes = { "small", "cut" } });
            foreach (var line in text.Children.OfType<TextBlock>())
                ChartColours.SetText(line, needsPlate ? "Ink" : ChartColours.Text(Category));
            Child = needsPlate ? Plate(text) : text;
            (Child.Margin, Child.HorizontalAlignment, Child.VerticalAlignment) =
                (new Thickness(margin), Avalonia.Layout.HorizontalAlignment.Left, Avalonia.Layout.VerticalAlignment.Top);
        }

        public Rect Place { get; }

        public override void Render(DrawingContext context)
        {
            var shape = Shrink(new Rect(Bounds.Size), Between);
            var corner = CornerOf(shape, Corner);
            // a see-through fill also makes the whole tile react to the pointer
            context.DrawRectangle(Brushes.Transparent, null, new Rect(Bounds.Size));
            var ink = ChartColours.Brush(this, "Ink");
            if (IsPointed)
            {
                using (context.PushOpacity(0.12))
                    context.DrawRectangle(ink, null, shape, corner, corner);
            }

            if (!IsMarked && !IsPlace)
                return;
            // two lines, so one of them stands out from any colour, and the outer one is not covered where a tile is thin
            if (IsMarked)
                context.DrawRectangle(null, new Pen(ChartColours.Brush(this, "Canvas"), 2), Shrink(shape, 4), corner * 0.6, corner * 0.6);
            context.DrawRectangle(null, new Pen(ink, 3), Shrink(shape, 1.5), corner, corner);
        }

        private static Border Plate(Control text) => new()
        {
            Child = text, Padding = new Thickness(8, 4), CornerRadius = new CornerRadius(6),
            [!Border.BackgroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Card"),
        };

        private static string LabelOf(FileTree tree, TreemapTile tile) =>
            !tile.IsGroup ? tree.Name(tile.Index) : Others(tile.Grouped);
    }
}
