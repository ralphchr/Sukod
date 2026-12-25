using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;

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

    public Pixels Capture(string? name = null)
    {
        // long enough for entry animations to end
        for (var i = 0; i < 25; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(16);
        }

        var frame = _window.CaptureRenderedFrame() ?? throw new InvalidOperationException("Nothing was drawn.");
        if (name is not null && ShotFolder is { } folder)
            frame.Save(Path.Combine(Directory.CreateDirectory(folder).FullName, name + ".png"), PngBitmapEncoderOptions.Default);
        return new Pixels(frame);
    }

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
