using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Headless.XUnit;
using Avalonia.Layout;
using Avalonia.Media;
using Sukod.UI.Controls;

namespace Sukod.Tests;

public class GlassTests
{
    private static readonly Rect Panel = new(40, 40, 240, 120);

    /// <summary>Black and white stripes, 10 wide, with one glass panel on top.</summary>
    private static Pixels Stripes(GlassLevel level, bool dark = false, double opacity = 1)
    {
        var canvas = new Canvas();
        for (var x = 0; x < 320; x += 20)
            canvas.Children.Add(new Rectangle { Width = 10, Height = 200, Fill = Brushes.Black, [Canvas.LeftProperty] = x });
        for (var x = 10; x < 320; x += 20)
            canvas.Children.Add(new Rectangle { Width = 10, Height = 200, Fill = Brushes.White, [Canvas.LeftProperty] = x });
        canvas.Children.Add(new Glass
        {
            Opacity = opacity, Width = Panel.Width, Height = Panel.Height, [Canvas.LeftProperty] = Panel.X, [Canvas.TopProperty] = Panel.Y,
        });
        Glass.SetLevel(canvas, level);
        using var screen = new Screen(canvas, 320, 200, dark);
        return screen.Capture($"glass-stripes-{level}{(dark ? "-dark" : "")}{(opacity < 1 ? "-faded" : "")}");
    }

    private static int StripeStrength(Pixels pixels) => Math.Abs(pixels[165, 100].R - pixels[155, 100].R);

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void No_level_lets_sharp_shapes_through(bool dark)
    {
        // black on white has a difference of 255
        Assert.InRange(StripeStrength(Stripes(GlassLevel.Translucent, dark)), 1, 15);
        Assert.InRange(StripeStrength(Stripes(GlassLevel.Blur, dark)), 0, 15);
        Assert.Equal(0, StripeStrength(Stripes(GlassLevel.Solid, dark)));
    }

    [AvaloniaFact]
    public void Blur_stays_inside_the_rounded_corners()
    {
        var (blur, plain) = (Stripes(GlassLevel.Blur), Stripes(GlassLevel.Translucent));
        // inside the panel's box but outside its 28 wide corners
        foreach (var x in new[] { 41, 44, 275, 278 })
        {
            foreach (var y in new[] { 41, 43, 156, 158 })
                Assert.Equal(plain[x, y], blur[x, y]);
        }

        Assert.NotEqual(plain[165, 100], blur[165, 100]);
    }

    [AvaloniaFact]
    public void Rim_fades_together_with_its_panel()
    {
        var (none, faded) = (Stripes(GlassLevel.Blur, opacity: 0), Stripes(GlassLevel.Blur, opacity: 0.1));
        // at a tenth, rim and fill together change a black pixel by about 45, a rim at full strength by far more
        for (var x = (int)Panel.X + 2; x < Panel.Right - 2; x++)
            Assert.InRange(Math.Abs(faded[x, (int)Panel.Y + 60].R - none[x, (int)Panel.Y + 60].R), 0, 60);
    }

    /// <summary>Plays back measured times and counts how many were asked for.</summary>
    private static (GlassLevel Level, int Rounds) Measure(params int[] milliseconds)
    {
        var rounds = 0;
        var time = GlassSpeed.Fastest(() => TimeSpan.FromMilliseconds(milliseconds[rounds++]));
        return (GlassSpeed.LevelFor(time), rounds);
    }

    [Fact]
    public void Measuring_stops_as_soon_as_the_answer_is_clear()
    {
        Assert.Equal((GlassLevel.Blur, 1), Measure(3));
        // compiling shaders slows the first round
        Assert.Equal((GlassLevel.Blur, 2), Measure(120, 4));
        Assert.Equal((GlassLevel.Translucent, 1), Measure(400));
        Assert.Equal((GlassLevel.Translucent, 3), Measure(110, 100, 90));
        Assert.Equal((GlassLevel.Translucent, 6), Measure(20, 20, 20, 20, 20, 20));
    }

    [Fact]
    public void Failing_graphics_turn_blur_off() =>
        Assert.Equal(GlassLevel.Translucent, GlassSpeed.LevelFor(GlassSpeed.Fastest(() => throw new InvalidOperationException())));

    [Fact]
    public void Slow_or_missing_graphics_turn_blur_off()
    {
        Assert.Equal(GlassLevel.Blur, GlassSpeed.LevelFor(TimeSpan.FromMilliseconds(6)));
        Assert.Equal(GlassLevel.Translucent, GlassSpeed.LevelFor(TimeSpan.FromMilliseconds(12)));
        Assert.Equal(GlassLevel.Translucent, GlassSpeed.LevelFor(null));
    }
}
