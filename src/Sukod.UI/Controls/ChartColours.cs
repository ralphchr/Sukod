using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Styling;
using Sukod.Core;

namespace Sukod.UI.Controls;

/// <summary>Theme colours for file categories in charts. The name of the category is always shown too.</summary>
public static class ChartColours
{
    /// <summary>
    /// Keys of a fill and of a text colour that is readable on it. Of all theme colours, these nine are the easiest to
    /// tell apart in both themes, also for people who see red and green alike.
    /// </summary>
    public static (string Fill, string Text) For(FileCategory? category) => category switch
    {
        FileCategory.Pictures => ("VioletDeep", "OnField"),
        FileCategory.Videos => ("EmberDeep", "OnField"),
        FileCategory.Audio => ("EmberGlow", "OnLime"),
        FileCategory.Documents => ("BlueDeep", "OnField"),
        FileCategory.Archives => ("TealDrift", "OnField"),
        FileCategory.Apps => ("VioletGlow", "OnLime"),
        FileCategory.Code => ("BlueGlow", "OnLime"),
        FileCategory.System => ("InkSoft", "Canvas"),
        _ => ("Track", "Ink"),
    };

    internal static IBrush Brush(Control control, string key) =>
        new ImmutableSolidColorBrush((Color)control.FindResource(control.ActualThemeVariant, key)!);

    /// <summary>Drawn over a colour where it stands for several entries, so they never look like a single file.</summary>
    internal static IBrush Stripes(Control control)
    {
        var (none, line) = (Colors.Transparent, Color.FromArgb(110, 255, 255, 255));
        if (control.ActualThemeVariant == ThemeVariant.Dark)
            line = Color.FromArgb(110, 0, 0, 0);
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
        (ItemSpacing, LineSpacing) = (16, 4);
        foreach (var category in Enum.GetValues<FileCategory>())
            Add(category.ToString(), category, false);
        Add("Striped: several items", FileCategory.System, true);
    }

    private void Add(string label, FileCategory? category, bool isGroup) => Children.Add(new StackPanel
    {
        Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8,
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
        context.DrawRectangle(ChartColours.Brush(this, ChartColours.For(_category).Fill), null, new Rect(Bounds.Size), _corner, _corner);
        if (_isStriped)
            context.DrawRectangle(ChartColours.Stripes(this), null, new Rect(Bounds.Size), _corner, _corner);
    }
}
