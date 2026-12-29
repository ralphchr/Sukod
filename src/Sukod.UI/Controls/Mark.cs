using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Sukod.UI.Controls;

/// <summary>The app's mark: a drive that is partly full, drawn with the same ticks as the meters.</summary>
public class Mark : Control
{
    private static readonly double[] Heights = [0.62, 0.62, 0.62, 0.34, 0.34];

    static Mark()
    {
        WidthProperty.OverrideDefaultValue<Mark>(32);
        HeightProperty.OverrideDefaultValue<Mark>(32);
    }

    public override void Render(DrawingContext context)
    {
        var size = Bounds.Width;
        var (bars, dark) = (new SolidColorBrush((Color)this.FindResource("MarkBars")!), new SolidColorBrush((Color)this.FindResource("OnPale")!));
        context.DrawRectangle(dark, null, new Rect(0, 0, size, size), size * 0.28, size * 0.28);
        var (tick, step, bottom) = (size * 0.075, size * 0.13, size * 0.79);
        for (var i = 0; i < Heights.Length; i++)
        {
            var height = size * Heights[i];
            var left = size / 2 + (i - Heights.Length / 2) * step - tick / 2;
            var full = i < 3;
            context.DrawRectangle(full ? bars : Brushes.Gray, null, new Rect(left, bottom - height, tick, height), tick / 2, tick / 2);
        }
    }
}
