using System.Diagnostics;
using Avalonia.Threading;
using SkiaSharp;

namespace Sukod.UI.Controls;

/// <summary>Measures once, with the first panel that is drawn, whether this device can blur in time.</summary>
public static class GlassSpeed
{
    /// <summary>Half a frame at 60 Hz. The rest is left for everything else on screen.</summary>
    private static readonly TimeSpan Budget = TimeSpan.FromMilliseconds(8);

    private static int _started;

    /// <summary>Time of one blur, or null when it isn't known yet or there is no graphics card.</summary>
    public static TimeSpan? BlurTime { get; private set; }

    /// <summary>The best level this device can show without stutter.</summary>
    public static GlassLevel BestLevel { get; private set; } = GlassLevel.Blur;

    /// <summary>Raised on the UI thread when <see cref="BestLevel"/> is known.</summary>
    public static event Action? Measured;

    public static GlassLevel LevelFor(TimeSpan? blurTime) =>
        blurTime <= Budget ? GlassLevel.Blur : GlassLevel.Translucent;

    internal static void MeasureOnce(GRContext? graphics, SKSizeI size)
    {
        if (Interlocked.Exchange(ref _started, 1) != 0)
            return;
        var time = graphics is null ? null : MeasureBlur(graphics, size);
        Dispatcher.UIThread.Post(() =>
        {
            BlurTime = time;
            BestLevel = LevelFor(time);
            Measured?.Invoke();
        });
    }

    private static TimeSpan? MeasureBlur(GRContext graphics, SKSizeI size)
    {
        using var surface = SKSurface.Create(graphics, true, new SKImageInfo(size.Width, size.Height));
        if (surface is null)
            return null;
        using var blur = SKImageFilter.CreateBlur(12, 12);
        using var paint = new SKPaint { ImageFilter = blur, Color = SKColors.Gray };
        // the first round also compiles shaders, and apps start while the device is busy, so the fastest round counts
        var fastest = TimeSpan.MaxValue;
        for (var round = 0; round < 6; round++)
        {
            var start = Stopwatch.GetTimestamp();
            surface.Canvas.DrawRect(0, 0, size.Width, size.Height, paint);
            graphics.Flush(true, true);
            var time = Stopwatch.GetElapsedTime(start);
            if (time < fastest)
                fastest = time;
        }

        return fastest;
    }
}
