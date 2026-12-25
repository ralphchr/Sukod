using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Threading;
using SkiaSharp;

namespace Sukod.UI.Controls;

/// <summary>Bends what is behind a glass panel near its rim, like the edge of a lens.</summary>
/// <remarks>Needs the panel's backdrop to be volatile: it reads pixels next to the ones it draws.</remarks>
public class GlassLens : Control
{
    public static readonly StyledProperty<CornerRadius> CornerRadiusProperty = Border.CornerRadiusProperty.AddOwner<GlassLens>();

    /// <summary>Longest time one blur may take before panels stop blurring.</summary>
    public static readonly TimeSpan Budget = TimeSpan.FromMilliseconds(4);

    private const float Band = 14;
    private const float Bend = 12;

    private const string Source = """
        uniform shader behind;
        uniform float2 size;
        uniform float radius;
        uniform float band;
        uniform float bend;

        float inside(float2 p) {
            float2 q = abs(p - size * 0.5) - size * 0.5 + radius;
            return radius - length(max(q, float2(0))) - min(max(q.x, q.y), 0);
        }

        half4 main(float2 p) {
            float rim = 1 - clamp(inside(p) / band, 0, 1);
            float2 inward = float2(inside(p + float2(1, 0)) - inside(p - float2(1, 0)),
                                   inside(p + float2(0, 1)) - inside(p - float2(0, 1)));
            float steep = length(inward);
            if (rim <= 0 || steep < 0.01) return half4(0);
            return behind.eval(p + inward / steep * bend * rim * rim);
        }
        """;

    private static readonly SKRuntimeEffect? Lens = SKRuntimeEffect.CreateShader(Source, out _);
    private static bool _measured;

    static GlassLens() => AffectsRender<GlassLens>(CornerRadiusProperty);

    /// <summary>Raised once on the UI thread with the time one blur of this panel takes, or null without a graphics card.</summary>
    public static event Action<TimeSpan?>? Measured;

    public CornerRadius CornerRadius
    {
        get => GetValue(CornerRadiusProperty);
        set => SetValue(CornerRadiusProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        var radius = Math.Min(CornerRadius.TopLeft, Math.Min(Bounds.Width, Bounds.Height) / 2);
        context.Custom(new Draw(new Rect(Bounds.Size), (float)radius));
    }

    private static void MeasureOnce(GRContext? graphics, SKSizeI size)
    {
        if (_measured)
            return;
        _measured = true;
        var time = graphics is null ? (TimeSpan?)null : MeasureBlur(graphics, size);
        Dispatcher.UIThread.Post(() => Measured?.Invoke(time));
    }

    private static TimeSpan? MeasureBlur(GRContext graphics, SKSizeI size)
    {
        using var surface = SKSurface.Create(graphics, true, new SKImageInfo(size.Width, size.Height));
        if (surface is null)
            return null;
        using var blur = SKImageFilter.CreateBlur(12, 12);
        using var paint = new SKPaint { ImageFilter = blur, Color = SKColors.Gray };
        var clock = new Stopwatch();
        // the first round also compiles shaders, so only the later ones count
        for (var round = 0; round < 4; round++)
        {
            if (round == 1)
                clock.Start();
            surface.Canvas.DrawRect(0, 0, size.Width, size.Height, paint);
            graphics.Flush(true, true);
        }

        return clock.Elapsed / 3;
    }

    private sealed class Draw(Rect bounds, float radius) : ICustomDrawOperation
    {
        public Rect Bounds => bounds;

        public bool HitTest(Point p) => false;

        public bool Equals(ICustomDrawOperation? other) => false;

        public void Dispose()
        {
        }

        public void Render(ImmediateDrawingContext context)
        {
            if (Lens is null || context.TryGetFeature<ISkiaSharpApiLeaseFeature>() is not { } feature)
                return;
            using var lease = feature.Lease();
            var canvas = lease.SkCanvas;
            var toPixels = canvas.TotalMatrix;
            var area = SKRectI.Ceiling(toPixels.MapRect(new SKRect(0, 0, (float)bounds.Width, (float)bounds.Height)));
            area.Intersect(canvas.DeviceClipBounds);
            if (lease.SkSurface is not { } surface || area.IsEmpty || !toPixels.TryInvert(out var toLocal))
                return;

            MeasureOnce(lease.GrContext, area.Size);
            using var behind = surface.Snapshot(area);
            if (behind is null)
                return;
            using var pixels = behind.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp,
                new SKSamplingOptions(SKFilterMode.Linear), toLocal.PreConcat(SKMatrix.CreateTranslation(area.Left, area.Top)));
            using var uniforms = new SKRuntimeEffectUniforms(Lens)
            {
                ["size"] = new SKPoint((float)bounds.Width, (float)bounds.Height),
                ["radius"] = radius,
                ["band"] = Band,
                ["bend"] = Bend,
            };
            using var children = new SKRuntimeEffectChildren(Lens) { ["behind"] = pixels };
            using var shader = Lens.ToShader(uniforms, children);
            using var paint = new SKPaint { Shader = shader };
            canvas.DrawRect(0, 0, (float)bounds.Width, (float)bounds.Height, paint);
        }
    }
}
