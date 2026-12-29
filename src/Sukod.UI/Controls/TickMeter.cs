using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Media;

namespace Sukod.UI.Controls;

/// <summary>A row of thin ticks. The filled part is brighter and also taller, so it doesn't depend on colour alone.</summary>
public class TickMeter : Control
{
    public static readonly StyledProperty<double> ValueProperty = AvaloniaProperty.Register<TickMeter, double>(nameof(Value));

    public static readonly StyledProperty<IBrush?> FilledProperty = AvaloniaProperty.Register<TickMeter, IBrush?>(nameof(Filled));

    public static readonly StyledProperty<IBrush?> EmptyProperty = AvaloniaProperty.Register<TickMeter, IBrush?>(nameof(Empty));

    private const double Tick = 3;
    private const double Step = 8;

    static TickMeter() => AffectsRender<TickMeter>(ValueProperty, FilledProperty, EmptyProperty);

    /// <summary>From 0 to 1.</summary>
    public double Value
    {
        get => GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public IBrush? Filled
    {
        get => GetValue(FilledProperty);
        set => SetValue(FilledProperty, value);
    }

    public IBrush? Empty
    {
        get => GetValue(EmptyProperty);
        set => SetValue(EmptyProperty, value);
    }

    /// <summary>Ticks to fill. Anything above 0 fills at least one, and only a full value fills all.</summary>
    public static int FilledTicks(double value, int count) => value switch
    {
        <= 0 => 0,
        >= 1 => count,
        _ => Math.Clamp((int)Math.Round(value * count), Math.Min(1, count), Math.Max(count - 1, 0)),
    };

    /// <summary>As high as it may get, so that it can give way to texts above it.</summary>
    protected override Size MeasureOverride(Size availableSize) => new(0, double.IsFinite(availableSize.Height) ? availableSize.Height : 0);

    public override void Render(DrawingContext context)
    {
        var count = (int)((Bounds.Width + Step - Tick) / Step);
        if (count < 1)
            return;
        // spreads the ticks so the last one ends at the right edge
        var step = count == 1 ? 0 : (Bounds.Width - Tick) / (count - 1);
        var filled = FilledTicks(Value, count);
        for (var i = 0; i < count; i++)
        {
            var height = Bounds.Height * (i < filled ? 1 : 0.6);
            var tick = new Rect(i * step, Bounds.Height - height, Tick, height);
            context.DrawRectangle(i < filled ? Filled : Empty, null, tick, Tick / 2, Tick / 2);
        }
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    // the value is always written next to the meter, so screen readers can skip the drawing
    private sealed class Peer(TickMeter owner) : ControlAutomationPeer(owner)
    {
        protected override bool IsContentElementCore() => false;
    }
}
