using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Styling;
using Sukod.UI.Controls;

namespace Sukod.Tests;

public class ContrastTests
{
    private const double Readable = 4.5;

    private static Color Token(string key, bool dark)
    {
        Assert.True(Application.Current!.TryGetResource(key, dark ? ThemeVariant.Dark : ThemeVariant.Light, out var value), key);
        return (Color)value!;
    }

    [AvaloniaTheory]
    [InlineData("Ink", "Canvas", "Card", "CardRaised", "GlassSolid", "Track")]
    [InlineData("InkSoft", "Canvas", "Card", "CardRaised", "GlassSolid")]
    [InlineData("OnActive", "Active")]
    [InlineData("OnLime", "Lime")]
    [InlineData("Danger", "Canvas", "Card", "CardRaised", "GlassSolid")]
    [InlineData("Warning", "Canvas", "Card", "CardRaised", "GlassSolid")]
    [InlineData("Good", "Canvas", "Card", "CardRaised", "GlassSolid")]
    [InlineData("OnField", "VioletDeep", "BlueDeep", "TealDeep", "EmberDeep")]
    [InlineData("OnFieldSoft", "VioletDeep", "BlueDeep", "TealDeep", "EmberDeep")]
    public void Text_tokens_are_readable(string text, params string[] backgrounds)
    {
        foreach (var dark in new[] { false, true })
        {
            foreach (var background in backgrounds)
            {
                var contrast = Contrast.Between(Token(text, dark), Token(background, dark));
                Assert.True(contrast >= Readable, $"{text} on {background}, dark {dark}: {contrast:0.00}");
            }
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void All_text_on_glass_is_readable_over_every_colour_field(bool dark)
    {
        var (soft, size) = (new TextBlock { Text = "Soft", Classes = { "soft" } }, new SizeText());
        using var screen = new Screen(new Glass { Content = new StackPanel { Children = { soft, size } } }, 200, 100, dark);
        screen.Capture();
        foreach (var brush in new[] { soft.Foreground, size.UnitBrush })
        {
            var text = Assert.IsAssignableFrom<ISolidColorBrush>(brush).Color;
            foreach (var fill in new[] { "GlassFill", "GlassDense" })
            {
                foreach (var behind in new[] { "Canvas", "Card", "Active", "VioletDeep", "BlueDeep", "TealDeep", "EmberDeep" })
                {
                    var contrast = Contrast.Between(text, Contrast.Over(Token(fill, dark), Token(behind, dark)));
                    Assert.True(contrast >= Readable, $"{text} on {fill} over {behind}: {contrast:0.00}");
                }
            }
        }
    }

    [AvaloniaTheory]
    [InlineData(FieldTone.Violet)]
    [InlineData(FieldTone.Blue)]
    [InlineData(FieldTone.Teal)]
    [InlineData(FieldTone.Ember)]
    public void Colour_fields_stay_dark_behind_their_text(FieldTone tone)
    {
        foreach (var dark in new[] { false, true })
        {
            foreach (var (width, height) in new[] { (300, 180), (560, 320), (372, 140) })
            {
                var field = new ColourField { Tone = tone };
                using var screen = new Screen(field, width, height, dark);
                var pixels = screen.Capture($"field-{tone}-{width}{(dark ? "-dark" : "")}");
                var inset = (int)field.Padding.Left;
                var worst = double.MaxValue;
                for (var y = inset; y < height - inset; y += 2)
                {
                    for (var x = inset; x < width - inset; x += 2)
                        worst = Math.Min(worst, Contrast.Between(Token("OnFieldSoft", dark), pixels[x, y]));
                }

                Assert.True(worst >= Readable, $"{tone} {width}x{height}, dark {dark}: {worst:0.00}");
            }
        }
    }
}
