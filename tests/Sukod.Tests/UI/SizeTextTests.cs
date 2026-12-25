using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Sukod.UI.Controls;

namespace Sukod.Tests;

public class SizeTextTests
{
    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Unit_is_drawn_after_the_number(bool onField, bool dark)
    {
        var size = new SizeText { Bytes = 546L << 30, Classes = { "figure" } };
        Control view = onField ? new ColourField { Content = size } : new Border { Child = size, Padding = new Thickness(32) };
        using var screen = new Screen(view, 420, 200, dark);
        var pixels = screen.Capture();

        var text = size.Inlines!.Text!;
        Assert.EndsWith("GB", text);
        var unit = size.TextLayout.HitTestTextRange(text.Length - 2, 2).Single();
        var origin = size.TranslatePoint(unit.Position, screen.Window)!.Value;
        var background = pixels[(int)origin.X - 2, (int)origin.Y + 2];
        var best = 0d;
        for (var y = 0; y < unit.Height; y++)
        {
            for (var x = 0; x < unit.Width; x++)
                best = Math.Max(best, Contrast.Between(pixels[(int)origin.X + x, (int)origin.Y + y], background));
        }

        Assert.True(best >= 4.5, $"contrast of the unit is only {best:0.00}");
    }
}
