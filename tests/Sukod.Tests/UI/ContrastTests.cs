using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Sukod.UI.Controls;

namespace Sukod.Tests;

public class ContrastTests
{
    private static Color Token(string key, bool dark)
    {
        Assert.True(Application.Current!.TryGetResource(key, dark ? ThemeVariant.Dark : ThemeVariant.Light, out var value), key);
        return (Color)value!;
    }

    [AvaloniaTheory]
    [InlineData("Ink", "Canvas", "Card", "CardRaised", "GlassSolid", "Track", "Marked", "MarkedAlone")]
    [InlineData("InkCalm", "Card", "Marked", "MarkedAlone")]
    [InlineData("InkSoft", "Canvas", "Card", "CardRaised", "GlassSolid", "Marked", "MarkedAlone")]
    [InlineData("OnActive", "Active")]
    [InlineData("OnField", "Accent")]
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
                Assert.True(contrast >= Contrast.Readable, $"{text} on {background}, dark {dark}: {contrast:0.00}");
            }
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Switch_stands_out_and_shows_its_state_without_a_colour(bool dark)
    {
        var (off, on) = (new ToggleSwitch(), new ToggleSwitch { IsChecked = true });
        using var screen = new Screen(new Border { Classes = { "card" }, Child = new StackPanel { Children = { off, on } } }, 200, 200, dark);
        var pixels = screen.Capture($"switches{(dark ? "-dark" : "")}");
        var card = Token("Card", dark);
        // the edge, and then the middle of where the knob is and of where it isn't
        Assert.True(Contrast.Between(At(off, 1, 22), card) >= 3 && Contrast.Between(At(on, 1, 22), card) >= 3);
        Assert.Equal((true, false), (IsSeen(off, 16), IsSeen(off, 36)));
        Assert.Equal((false, true), (IsSeen(on, 16), IsSeen(on, 36)));
        Assert.NotEqual(At(off, 36, 22), At(on, 16, 22));

        screen.Window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
        Assert.True(off.IsFocused);
        screen.Window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
        screen.Window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
        Assert.True(off.IsChecked);
        off.IsEnabled = false;
        Assert.True(off.Opacity < 1);

        bool IsSeen(ToggleSwitch part, double x) => Contrast.Between(At(part, x, 22), At(part, 26, 10)) >= 3;
        Color At(ToggleSwitch part, double x, double y) => part.TranslatePoint(new Point(x, y), screen.Window)!.Value is var place ? pixels[(int)place.X, (int)place.Y] : default;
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
                    Assert.True(contrast >= Contrast.Readable, $"{text} on {fill} over {behind}: {contrast:0.00}");
                }
            }
        }
    }

    [AvaloniaTheory]
    [InlineData(FieldTone.Violet)]
    [InlineData(FieldTone.Blue)]
    [InlineData(FieldTone.Teal)]
    [InlineData(FieldTone.Ember)]
    public void Colour_fields_are_deep_behind_text_and_pale_elsewhere(FieldTone tone)
    {
        foreach (var dark in new[] { false, true })
        {
            foreach (var (width, height) in new[] { (348, 230), (700, 400), (498, 300) })
            {
                var field = new ColourField
                {
                    Tone = tone, Margin = new Thickness(20),
                    Content = new StackPanel
                    {
                        Children =
                        {
                            new TextBlock { Text = "Total found", Classes = { "title" } },
                            new SizeText { Bytes = 412L << 30, Classes = { "figure" } },
                            new TextBlock { Text = "11,348 files in 363 folders", Classes = { "soft" } },
                        },
                    },
                };
                using var screen = new Screen(field, width + 40, height + 40, dark);
                var name = $"field-{tone}-{width}{(dark ? "-dark" : "")}";
                var pixels = screen.Capture(name);
                screen.CheckText(name);

                // the empty corner is lighter than the text side
                var (corner, deep) = (pixels[20 + width - 40, 40], pixels[80, 20 + height / 2]);
                Assert.True(Contrast.Between(corner, deep) > (dark ? 1.3 : 1.5), $"{name}: {corner} next to {deep}");
            }
        }
    }
}
