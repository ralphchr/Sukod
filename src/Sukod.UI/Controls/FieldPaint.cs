using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.VisualTree;

namespace Sukod.UI.Controls;

/// <summary>
/// Paints a <see cref="ColourField"/>: one deep colour up to the edge, and light clouds that keep away from the text and
/// meters of the card, so white text always has a dark background.
/// </summary>
public class FieldPaint : Control
{
    public static readonly StyledProperty<FieldTone> ToneProperty = ColourField.ToneProperty.AddOwner<FieldPaint>();

    /// <summary>The clouds are so soft that a quarter of the pixels is enough.</summary>
    private const double Scale = 0.25;

    private List<Rect> _content = [];
    private WriteableBitmap? _clouds;

    static FieldPaint() => AffectsRender<FieldPaint>(ToneProperty);

    public FieldPaint()
    {
        RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.HighQuality);
        ActualThemeVariantChanged += (_, _) => Repaint();
        LayoutUpdated += (_, _) => FollowContent();
    }

    public FieldTone Tone
    {
        get => GetValue(ToneProperty);
        set => SetValue(ToneProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        if (Bounds.Width < 1 || Bounds.Height < 1)
            return;
        _clouds ??= Paint(Bounds.Size);
        using var clip = context.PushClip(new RoundedRect(new Rect(Bounds.Size), (CornerRadius)Find("CardRadius")));
        context.DrawImage(_clouds, new Rect(Bounds.Size));
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ToneProperty || change.Property == BoundsProperty)
            Repaint();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Repaint();
    }

    private void Repaint()
    {
        _clouds?.Dispose();
        _clouds = null;
        InvalidateVisual();
    }

    private void FollowContent()
    {
        if (TemplatedParent is not ColourField field)
            return;
        var content = new List<Rect>();
        Collect(field, content);
        Merge(content);
        if (content.SequenceEqual(_content))
            return;
        _content = content;
        Repaint();
    }

    /// <summary>Finds everything that is drawn directly on the colour.</summary>
    private void Collect(Visual parent, List<Rect> content)
    {
        foreach (var visual in parent.GetVisualChildren())
        {
            // light buttons bring their own background
            if (!visual.IsVisible || visual is Button { Background: ISolidColorBrush { Color.A: 255 } })
                continue;
            if (visual is TextBlock { Text.Length: > 0 } or SizeText)
            {
                var text = (TextBlock)visual;
                foreach (var line in text.TextLayout.HitTestTextRange(0, int.MaxValue))
                    Add(text, line.Translate(new Vector(text.Padding.Left, text.Padding.Top)));
            }
            else if (visual is TickMeter or Icon)
            {
                Add(visual, new Rect(visual.Bounds.Size));
            }
            else
            {
                Collect(visual, content);
            }
        }

        void Add(Visual visual, Rect area)
        {
            if (visual.TransformToVisual(this) is { } toField)
                content.Add(area.TransformToAABB(toField));
        }
    }

    /// <summary>Joins neighbours into blocks. Rounded, so a changing number doesn't repaint the card every time.</summary>
    private static void Merge(List<Rect> content)
    {
        const double Near = 8;
        const double Grid = 16;
        for (var i = 0; i < content.Count; i++)
        {
            for (var j = content.Count - 1; j > i; j--)
            {
                if (!content[i].Inflate(Near).Intersects(content[j].Inflate(Near)))
                    continue;
                content[i] = content[i].Union(content[j]);
                content.RemoveAt(j);
                // the block grew, so compare it with all others again
                j = content.Count;
            }
        }

        for (var i = 0; i < content.Count; i++)
        {
            var (from, to) = (content[i].TopLeft / Grid, content[i].BottomRight / Grid);
            content[i] = new Rect(
                new Point(Math.Floor(from.X), Math.Floor(from.Y)) * Grid, new Point(Math.Ceiling(to.X), Math.Ceiling(to.Y)) * Grid);
        }
    }

    private WriteableBitmap Paint(Size size)
    {
        var (width, height) = ((int)Math.Ceiling(size.Width * Scale), (int)Math.Ceiling(size.Height * Scale));
        var clouds = new Clouds(this, size, _content);
        var pixels = new int[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
                pixels[y * width + x] = clouds.At((x + 0.5) / width * size.Width, (y + 0.5) / height * size.Height);
        }

        var bitmap = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        using var target = bitmap.Lock();
        for (var y = 0; y < height; y++)
            Marshal.Copy(pixels, y * width, target.Address + y * target.RowBytes, width);
        return bitmap;
    }

    private Color Colour(string part) => (Color)Find($"{Tone}{part}");

    private object Find(string key) => this.FindResource(ActualThemeVariant, key)!;

    private sealed class Clouds
    {
        /// <summary>A cloud needs this much room to fade out before a text.</summary>
        private const double Reach = 150;

        private readonly Rgb _deep, _drift, _glow, _haze, _blush;
        private readonly double _light, _left, _top, _right, _bottom;
        private readonly Size _size;
        private readonly List<Rect> _content;

        public Clouds(FieldPaint owner, Size size, List<Rect> content)
        {
            (_size, _content) = (size, content);
            (_deep, _drift, _glow) = (new(owner.Colour("Deep")), new(owner.Colour("Drift")), new(owner.Colour("Glow")));
            (_haze, _blush, _light) = (new(owner.Colour("Haze")), new(owner.Colour("Blush")), (double)owner.Find("FieldLight"));

            // the light of each side ends where its first text begins
            var (wide, high) = (Math.Max(size.Width * 0.18, 24), Math.Max(size.Height * 0.22, 24));
            var all = content.Count == 0 ? default : content.Aggregate((a, b) => a.Union(b));
            _left = Math.Clamp(all.X, 1, wide);
            _top = Math.Clamp(all.Y, 1, high);
            _right = Math.Clamp(size.Width - all.Right, 1, wide);
            _bottom = Math.Clamp(size.Height - all.Bottom, 1, high);
        }

        /// <summary>Colour at a point of the card, as blue, green, red and alpha bytes.</summary>
        public int At(double x, double y)
        {
            // 0 on text, 1 far away from all of it
            var open = 1.0;
            foreach (var block in _content)
            {
                var dx = Math.Max(Math.Max(block.X - x, x - block.Right), 0);
                var dy = Math.Max(Math.Max(block.Y - y, y - block.Bottom), 0);
                open *= Smooth(Math.Sqrt(dx * dx + dy * dy) / Reach);
            }

            var (u, v) = (x / _size.Width, y / _size.Height);
            var top = Cloud(u, v, 0.8, 0, 0.6, 0.8);
            var corner = Math.Max(Cloud(u, v, 1, 1, 0.5, 0.6), Cloud(u, v, 0, 1, 0.4, 0.5));
            var rim = 1 - Rim(x / _left) * Rim((_size.Width - x) / _right) * Rim(y / _top) * Rim((_size.Height - y) / _bottom);

            // the lighter a point is, the further it moves from the glow to the palest tones
            var pale = Rgb.Mix(_haze, _blush, Smooth(v * 1.2 - 0.1));
            var light = 1 - (1 - open * Math.Max(top, corner)) * (1 - rim);
            var tone = Rgb.Mix(_glow, pale, Math.Max(Math.Max(top, corner) * open, rim));
            return Rgb.Mix(Rgb.Mix(_deep, _drift, Smooth((u + v) / 2)), tone, light * _light).ToPixel();
        }

        /// <summary>Lets the light fall off quickly at first, so the deep colour starts near the edge without a visible border.</summary>
        private static double Rim(double at)
        {
            var left = 1 - Math.Clamp(at, 0, 1);
            return 1 - 0.8 * left * left * left;
        }

        private static double Cloud(double u, double v, double centreU, double centreV, double radiusU, double radiusV)
        {
            var (x, y) = ((u - centreU) / radiusU, (v - centreV) / radiusV);
            return 1 - Smooth(Math.Sqrt(x * x + y * y));
        }

        private static double Smooth(double value)
        {
            var t = Math.Clamp(value, 0, 1);
            return t * t * (3 - 2 * t);
        }
    }

    private readonly record struct Rgb(double R, double G, double B)
    {
        public Rgb(Color colour) : this(colour.R, colour.G, colour.B)
        {
        }

        public static Rgb Mix(Rgb from, Rgb to, double share) =>
            new(from.R + (to.R - from.R) * share, from.G + (to.G - from.G) * share, from.B + (to.B - from.B) * share);

        public int ToPixel() => 255 << 24 | (int)Math.Round(R) << 16 | (int)Math.Round(G) << 8 | (int)Math.Round(B);
    }
}
