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
    private static Pixels Stripes(GlassLevel level, bool dark = false)
    {
        var canvas = new Canvas();
        for (var x = 0; x < 320; x += 20)
            canvas.Children.Add(new Rectangle { Width = 10, Height = 200, Fill = Brushes.Black, [Canvas.LeftProperty] = x });
        for (var x = 10; x < 320; x += 20)
            canvas.Children.Add(new Rectangle { Width = 10, Height = 200, Fill = Brushes.White, [Canvas.LeftProperty] = x });
        canvas.Children.Add(new Glass
        {
            Width = Panel.Width, Height = Panel.Height, [Canvas.LeftProperty] = Panel.X, [Canvas.TopProperty] = Panel.Y,
        });
        Glass.SetLevel(canvas, level);
        using var screen = new Screen(canvas, 320, 200, dark);
        return screen.Capture($"glass-stripes-{level}{(dark ? "-dark" : "")}");
    }

    private static int StripeStrength(Pixels pixels) => Math.Abs(pixels[165, 100].R - pixels[155, 100].R);

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Each_level_hides_more_of_what_is_behind(bool dark)
    {
        var translucent = StripeStrength(Stripes(GlassLevel.Translucent, dark));
        Assert.True(translucent > 60, $"stripes should show through, difference was {translucent}");
        Assert.True(StripeStrength(Stripes(GlassLevel.Blur, dark)) < translucent / 4);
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

    [Fact]
    public void Slow_or_missing_graphics_turn_blur_off()
    {
        Assert.Equal(GlassLevel.Blur, GlassSpeed.LevelFor(TimeSpan.FromMilliseconds(6)));
        Assert.Equal(GlassLevel.Translucent, GlassSpeed.LevelFor(TimeSpan.FromMilliseconds(12)));
        Assert.Equal(GlassLevel.Translucent, GlassSpeed.LevelFor(null));
    }
}
