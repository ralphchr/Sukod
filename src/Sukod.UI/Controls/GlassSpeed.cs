using System.Diagnostics;
using Avalonia.Threading;
using SkiaSharp;

namespace Sukod.UI.Controls;

/// <summary>Measures once, when the first panel is drawn, whether this device can blur in time.</summary>
public static class GlassSpeed
{
    /// <summary>Half a frame at 60 Hz. The rest is left for everything else on screen.</summary>
    private static readonly TimeSpan Budget = TimeSpan.FromMilliseconds(8);

    /// <summary>The first frame waits for the measurement, so it ends after about this long.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromMilliseconds(250);

    /// <summary>Pixels of a large panel: a question on a phone, or on a desktop at 200%.</summary>
    private static readonly SKImageInfo LargePanel = new(1100, 800);

    private static int _started;

    /// <summary>Time of one blur, or null when it isn't known yet or there is no graphics card.</summary>
    public static TimeSpan? BlurTime { get; private set; }

    /// <summary>The best level this device can show without stutter.</summary>
    public static GlassLevel BestLevel { get; private set; } = GlassLevel.Blur;

    /// <summary>Raised on the UI thread when <see cref="BestLevel"/> is known.</summary>
    public static event Action? Measured;

    public static GlassLevel LevelFor(TimeSpan? blurTime) =>
        blurTime <= Budget ? GlassLevel.Blur : GlassLevel.Translucent;

    /// <summary>Time of the fastest round, or null when blurring fails.</summary>
    /// <remarks>The first round also compiles shaders, and apps start while the device is busy, so one slow round proves little.</remarks>
    public static TimeSpan? Fastest(Func<TimeSpan> blurOnce)
    {
        var (fastest, spent) = (TimeSpan.MaxValue, TimeSpan.Zero);
        try
        {
            for (var round = 0; round < 6 && fastest > Budget && spent < Patience; round++)
            {
                var time = blurOnce();
                spent += time;
                if (time < fastest)
                    fastest = time;
            }
        }
        catch (Exception)
        {
            // whatever the graphics driver throws, a panel without blur always works
            return null;
        }

        return fastest;
    }

    internal static void MeasureOnce(GRContext? graphics)
    {
        if (Interlocked.Exchange(ref _started, 1) != 0)
            return;
        var time = graphics is null ? null : MeasureBlur(graphics);
        Dispatcher.UIThread.Post(() =>
        {
            BlurTime = time;
            BestLevel = LevelFor(time);
            Measured?.Invoke();
        });
    }

    private static TimeSpan? MeasureBlur(GRContext graphics)
    {
        SKSurface? surface = null;
        try
        {
            return Fastest(() =>
            {
                surface ??= SKSurface.Create(graphics, true, LargePanel) ?? throw new InvalidOperationException("No room for a surface.");
                using var blur = SKImageFilter.CreateBlur(12, 12);
                using var paint = new SKPaint { ImageFilter = blur, Color = SKColors.Gray };
                var start = Stopwatch.GetTimestamp();
                surface.Canvas.DrawRect(0, 0, LargePanel.Width, LargePanel.Height, paint);
                graphics.Flush(true, true);
                return Stopwatch.GetElapsedTime(start);
            });
        }
        finally
        {
            surface?.Dispose();
        }
    }
}
