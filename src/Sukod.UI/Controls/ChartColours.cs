using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Sukod.Core;

namespace Sukod.UI.Controls;

/// <summary>Theme colours for file categories in charts. The name of the category is always shown too.</summary>
public static class ChartColours
{
    /// <summary>
    /// The colour of a category. Calm ones for what usually takes the most space, and the only warm one for code. Of the
    /// calm theme colours these are the easiest to tell apart in both themes, also for people who see red and green alike.
    /// </summary>
    public static Color Fill(Control control, FileCategory? category) => category switch
    {
        FileCategory.Pictures => Of(control, "VioletDeep"),
        FileCategory.Videos => Of(control, "BlueDeep"),
        FileCategory.Audio => Of(control, "TealGlow"),
        FileCategory.Documents => Of(control, "BlueGlow"),
        FileCategory.Archives => Of(control, "TealDrift"),
        FileCategory.Apps => Of(control, "VioletGlow"),
        FileCategory.Code => Of(control, "EmberGlow"),
        // InkSoft alone looks like Audio in the dark theme to people who see red and green alike
        FileCategory.System => Halfway(Of(control, "Ink"), Of(control, "InkSoft")),
        _ => Of(control, "ChartOther"),
    };

    /// <summary>Key of a text colour that is readable on <see cref="Fill"/>.</summary>
    public static string Text(FileCategory? category) => category switch
    {
        FileCategory.Pictures or FileCategory.Videos or FileCategory.Archives => "OnField",
        FileCategory.System => "Canvas",
        null or FileCategory.Other => "Ink",
        _ => "OnPale",
    };

    internal static IBrush Brush(Control control, string key) => new ImmutableSolidColorBrush(Of(control, key));

    /// <summary>A thin line in a theme colour that only just stands out from the card.</summary>
    internal static IBrush Line(Control control, string key)
    {
        var (colour, card) = (Of(control, key), Of(control, "Card"));
        return new ImmutableSolidColorBrush(Color.FromRgb(Mix(colour.R, card.R), Mix(colour.G, card.G), Mix(colour.B, card.B)));

        static byte Mix(byte colour, byte card) => (byte)(card + (colour - card) * 0.45);
    }

    internal static IBrush Brush(Control control, FileCategory? category) => new ImmutableSolidColorBrush(Fill(control, category));

    private static Color Of(Control control, string key) => (Color)control.FindResource(control.ActualThemeVariant, key)!;

    private static Color Halfway(Color a, Color b) =>
        Color.FromRgb((byte)((a.R + b.R) / 2), (byte)((a.G + b.G) / 2), (byte)((a.B + b.B) / 2));

    /// <summary>Drawn over a colour where it stands for several entries, so they never look like a single file.</summary>
    internal static IBrush Stripes(Control control, FileCategory? category)
    {
        var text = Of(control, Text(category));
        var (none, line) = (new Color(0, text.R, text.G, text.B), new Color(40, text.R, text.G, text.B));
        return new ImmutableLinearGradientBrush(
            [new(0, none), new(0.5, none), new(0.5, line), new(1, line)], spreadMethod: GradientSpreadMethod.Repeat,
            startPoint: new RelativePoint(0, 0, RelativeUnit.Absolute), endPoint: new RelativePoint(4, 4, RelativeUnit.Absolute));
    }

    /// <summary>Follows the theme, unlike <see cref="Brush"/>.</summary>
    internal static void SetText(TextBlock text, string key) => text[!TextBlock.ForegroundProperty] = new DynamicResourceExtension(key);
}

/// <summary>Says which colour stands for what.</summary>
public class ChartLegend : WrapPanel
{
    public ChartLegend()
    {
        // short enough for one line in the smallest window
        (ItemSpacing, LineSpacing) = (14, 4);
        foreach (var category in Enum.GetValues<FileCategory>())
            Add(category.ToString(), category, false);
        Add("Several items", FileCategory.System, true);
    }

    private void Add(string label, FileCategory? category, bool isGroup) => Children.Add(new StackPanel
    {
        Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 6,
        Children = { new ChartSwatch(category, isGroup, 12, 4), new TextBlock { Text = label, Classes = { "small" } } },
    });
}

/// <summary>A small sample of a colour in a chart.</summary>
internal sealed class ChartSwatch : Control
{
    private readonly FileCategory? _category;
    private readonly bool _isStriped;
    private readonly double _corner;

    public ChartSwatch(FileCategory? category, bool isStriped, double size, double corner)
    {
        (_category, _isStriped, _corner, Width, Height) = (category, isStriped, corner, size, size);
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        context.DrawRectangle(ChartColours.Brush(this, _category), null, new Rect(Bounds.Size), _corner, _corner);
        if (_isStriped)
            context.DrawRectangle(ChartColours.Stripes(this, _category), null, new Rect(Bounds.Size), _corner, _corner);
    }
}
