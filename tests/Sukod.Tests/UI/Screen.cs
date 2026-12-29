using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Sukod.UI.Controls;

namespace Sukod.Tests;

/// <summary>Shows a view without a real window and reads its pixels.</summary>
internal sealed class Screen : IDisposable
{
    private readonly Window _window;

    public Screen(Control content, double width, double height, bool dark = false)
    {
        Application.Current!.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        _window = new Window { Content = content, Width = width, Height = height };
        _window[!Window.BackgroundProperty] = new DynamicResourceExtension("Canvas");
        _window.Show();
    }

    public Window Window => _window;

    /// <summary>Folder for screenshots, or null to keep none.</summary>
    private static string? ShotFolder => Environment.GetEnvironmentVariable("SUKOD_SHOTS");

    /// <summary>Handles everything that is waiting and draws one frame.</summary>
    public void Settle()
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>
    /// A place in a control where a click hits it. That is only known once the new picture is drawn, which can take more than
    /// one round.
    /// </summary>
    public Point PointIn(Visual target, double across = 0.5)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            var place = target.TranslatePoint(new Point(target.Bounds.Width * across, target.Bounds.Height / 2), _window)!.Value;
            if (_window.InputHitTest(place) is Visual hit && (hit == target || target.IsVisualAncestorOf(hit)))
                return place;
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20), $"A click at {place} never hits {target}");
            Settle();
        }
    }

    /// <summary>Nothing of the control may lie behind the floating bar.</summary>
    public void CheckIsClear(Control control)
    {
        var bars = _window.GetVisualDescendants().OfType<FloatingBar>().Single().GetVisualChildren().OfType<Control>()
            .Where(part => part.IsEffectivelyVisible).Select(On).ToList();
        var place = On(control);
        Assert.True(place.Top >= 0 && place.Bottom <= _window.Bounds.Height, $"{place} is not on the screen.");
        Assert.All(bars, bar => Assert.True(place.Bottom <= bar.Top || place.Top >= bar.Bottom, $"{place} is behind {bar}."));

        Rect On(Control part) => new Rect(part.Bounds.Size).TransformToAABB(part.TransformToVisual(_window)!.Value);
    }

    public Pixels Capture(string? name = null)
    {
        // the entry animation would need real time to end
        (_window.Content as Control)?.Classes.Remove("motion");
        Settle();
        Settle();

        var frame = _window.CaptureRenderedFrame() ?? throw new InvalidOperationException("Nothing was drawn.");
        if (name is not null && ShotFolder is { } folder)
            frame.Save(Path.Combine(Directory.CreateDirectory(folder).FullName, name + ".png"), PngBitmapEncoderOptions.Default);
        return new Pixels(frame);
    }

    /// <summary>Fails when a text or button is cut off, shortened, or lies on top of another part of its group.</summary>
    public void CheckFits(params string[] groups)
    {
        foreach (var group in groups)
        {
            var parts = _window.GetVisualDescendants().OfType<Control>().Single(control => control.Classes.Contains(group))
                .GetVisualChildren().OfType<Control>().Where(part => part.IsEffectivelyVisible).Select(part => (Part: part, Area: AreaOf(part))).ToList();
            foreach (var (part, area) in parts)
            {
                Assert.DoesNotContain(parts, other => other.Part != part && other.Area.Intersects(area));
                foreach (var inner in part.GetSelfAndVisualDescendants().OfType<Control>().Where(control => control.IsEffectivelyVisible))
                {
                    if (inner is not (TextBlock or Button or TabStripItem))
                        continue;
                    Assert.True(area.Inflate(0.5).Contains(AreaOf(inner)), $"{group}: {inner} sticks out of its part");
                    Assert.True(new Rect(_window.ClientSize).Contains(AreaOf(inner)), $"{group}: {inner} is outside the window");
                    if (inner is TextBlock text)
                    {
                        Assert.True(text.TextLayout.WidthIncludingTrailingWhitespace <= text.Bounds.Width + 0.5, $"{group}: \"{text.Text}\" is cut off");
                        Assert.DoesNotContain(text.TextLayout.TextLines, line => line.HasCollapsed);
                    }
                }
            }
        }
    }

    /// <summary>Everything the keyboard can reach needs words for a screen reader, not the name of a class.</summary>
    public void CheckNames(string where)
    {
        foreach (var control in _window.GetVisualDescendants().OfType<Control>().Where(control => control is { Focusable: true, IsEffectivelyVisible: true }))
        {
            var name = ControlAutomationPeer.CreatePeerForElement(control).GetName();
            Assert.False(string.IsNullOrWhiteSpace(name), $"{where}: {control} has no name");
            Assert.False(name.Contains(" { ") || name.StartsWith("Sukod."), $"{where}: {control} is called \"{name}\"");
        }
    }

    /// <summary>Compares every text on screen with the pixels that are really drawn behind it.</summary>
    public void CheckText(string where)
    {
        Settle();
        var panels = _window.GetVisualDescendants().OfType<Glass>().Where(glass => glass.IsEffectivelyVisible)
            .Select(glass => (Glass: glass, Area: AreaOf(glass))).ToList();
        var texts = _window.GetVisualDescendants().OfType<TextBlock>()
            .Where(text => text is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, Bounds.Width: > 0 })
            .SelectMany(text => text.TextLayout.HitTestTextRange(0, int.MaxValue).Select(line => (Text: text, Line: line)))
            .Select(line => (line.Text, Area: line.Line.TransformToAABB(line.Text.TransformToVisual(_window)!.Value)))
            // whole lines only, and nothing that is scrolled away or lies below a floating panel or right at its edge
            .Where(line => new Rect(_window.ClientSize).Contains(line.Area)
                && line.Text.GetVisualAncestors().OfType<ScrollContentPresenter>().All(view => AreaOf(view).Contains(line.Area))
                && !panels.Exists(panel => panel.Area.Inflate(4).Intersects(line.Area) && !panel.Glass.IsVisualAncestorOf(line.Text)))
            .ToList();
        Assert.NotEmpty(texts);
        foreach (var (text, _) in texts)
            text.Opacity = 0;
        var pixels = Capture();
        foreach (var (text, _) in texts)
            text.Opacity = 1;

        // most pixels have the same few colours
        var known = new Dictionary<(Color, Color), double>();
        foreach (var (text, area) in texts)
        {
            var brushes = text is SizeText size ? new[] { size.Foreground, size.UnitBrush } : [text.Foreground];
            foreach (var colour in brushes.Select(brush => Assert.IsAssignableFrom<ISolidColorBrush>(brush).Color))
            {
                for (var y = (int)area.Y; y < area.Bottom; y += 2)
                {
                    for (var x = (int)area.X; x < area.Right; x += 2)
                    {
                        var pair = (colour, pixels[x, y]);
                        if (!known.TryGetValue(pair, out var contrast))
                            known[pair] = contrast = Contrast.Between(colour, pair.Item2);
                        if (contrast < Contrast.Readable)
                            Assert.Fail($"{where}: \"{text.Text ?? text.Inlines?.Text}\" has only {contrast:0.00} at {x}, {y}, {colour} on {pair.Item2}");
                    }
                }
            }
        }
    }

    private Rect AreaOf(Control control) => new Rect(control.Bounds.Size).TransformToAABB(control.TransformToVisual(_window)!.Value);

    public void Dispose()
    {
        _window.Close();
        Application.Current!.RequestedThemeVariant = ThemeVariant.Default;
    }
}

internal sealed class Pixels
{
    private readonly byte[] _data;
    private readonly int _stride;
    private readonly bool _blueFirst;

    public Pixels(WriteableBitmap frame)
    {
        using var locked = frame.Lock();
        _stride = locked.RowBytes;
        _blueFirst = locked.Format == Avalonia.Platform.PixelFormat.Bgra8888;
        _data = new byte[_stride * locked.Size.Height];
        Marshal.Copy(locked.Address, _data, 0, _data.Length);
    }

    public Color this[int x, int y]
    {
        get
        {
            var at = y * _stride + x * 4;
            var (first, green, last) = (_data[at], _data[at + 1], _data[at + 2]);
            return _blueFirst ? Color.FromRgb(last, green, first) : Color.FromRgb(first, green, last);
        }
    }
}

internal static class Contrast
{
    /// <summary>Lowest contrast at which normal text is easy to read.</summary>
    public const double Readable = 4.5;

    public static double Between(Color text, Color background)
    {
        var (a, b) = (Luminance(Over(text, background)), Luminance(background));
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    /// <summary>The colour that is seen when a see-through colour lies on an opaque one.</summary>
    public static Color Over(Color top, Color bottom)
    {
        byte Mix(byte t, byte b) => (byte)Math.Round((t * top.A + b * (255 - top.A)) / 255.0);
        return Color.FromRgb(Mix(top.R, bottom.R), Mix(top.G, bottom.G), Mix(top.B, bottom.B));
    }

    private static double Luminance(Color colour)
    {
        static double Linear(byte channel)
        {
            var value = channel / 255.0;
            return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Linear(colour.R) + 0.7152 * Linear(colour.G) + 0.0722 * Linear(colour.B);
    }
}
