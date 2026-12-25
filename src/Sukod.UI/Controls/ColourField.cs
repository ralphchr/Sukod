using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Sukod.UI.Controls;

public enum FieldTone
{
    Violet,
    Blue,
    Teal,
    Ember,
}

/// <summary>A card with a deep colour that glows and fades into the canvas at its rim. For white text only.</summary>
public class ColourField : ContentControl
{
    public static readonly StyledProperty<FieldTone> ToneProperty = AvaloniaProperty.Register<ColourField, FieldTone>(nameof(Tone));

    public FieldTone Tone
    {
        get => GetValue(ToneProperty);
        set => SetValue(ToneProperty, value);
    }
}

/// <summary>Paints the colours of a <see cref="ColourField"/>.</summary>
public class FieldPaint : Control
{
    public static readonly StyledProperty<FieldTone> ToneProperty = ColourField.ToneProperty.AddOwner<FieldPaint>();

    static FieldPaint() => AffectsRender<FieldPaint>(ToneProperty);

    public FieldPaint() => ActualThemeVariantChanged += (_, _) => InvalidateVisual();

    public FieldTone Tone
    {
        get => GetValue(ToneProperty);
        set => SetValue(ToneProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        var (glow, haze) = (Fade(Colour("Glow"), Strength("FieldGlow")), Fade(Colour("Haze"), Strength("FieldHaze")));
        var canvas = (Color)Find("Canvas");
        var shape = new RoundedRect(new Rect(Bounds.Size), (CornerRadius)Find("CardRadius"));

        // a little smaller than the shape, so no dark line is left where the rim ends
        context.DrawRectangle(new LinearGradientBrush
        {
            StartPoint = RelativePoint.TopLeft,
            EndPoint = RelativePoint.BottomRight,
            GradientStops = [new(Colour("Deep"), 0.3), new(Colour("Drift"), 1)],
        }, null, shape.Deflate(1.5, 1.5));

        // from the inside out: more light at the top right and bottom left, and the last one is the canvas itself
        context.DrawRectangle(null, null, shape, new BoxShadows(Inset(glow, 30, -7, 7),
            [Inset(glow, 26, 6, -7), Inset(haze, 22, -5, 5), Inset(haze, 20, 3, -4), Inset(canvas, Strength("FieldMelt"))]));
    }

    private static BoxShadow Inset(Color colour, double blur, double x = 0, double y = 0) =>
        new() { IsInset = true, Color = colour, Blur = blur, OffsetX = x, OffsetY = y };

    private static Color Fade(Color colour, double strength) => new((byte)(255 * strength), colour.R, colour.G, colour.B);

    private Color Colour(string part) => (Color)Find($"{Tone}{part}");

    private double Strength(string key) => (double)Find(key);

    private object Find(string key) => this.FindResource(ActualThemeVariant, key)!;
}
