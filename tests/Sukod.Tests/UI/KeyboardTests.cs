using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Sukod.Core;
using Sukod.UI;
using Sukod.UI.Controls;
using Sukod.UI.Pages;

namespace Sukod.Tests;

public sealed class KeyboardTests : IDisposable
{
    private readonly ManualResetEventSlim _gate = new(true);
    private readonly SamplePlatform _platform;
    private readonly Shell _shell;
    private readonly MainView _view;
    private readonly Screen _screen;

    public KeyboardTests()
    {
        _platform = new SamplePlatform { Files = new SampleDrive { Gate = _gate } };
        _shell = new Shell(_platform);
        _view = new MainView(_shell);
        _screen = new Screen(_view, 1280, 820);
    }

    private Control? Focused => _screen.Window.FocusManager.GetFocusedElement() as Control;

    public void Dispose()
    {
        _screen.Dispose();
        _platform.Dispose();
        _gate.Dispose();
    }

    [AvaloniaFact]
    public async Task Scan_can_be_started_and_cancelled_with_the_keyboard_alone()
    {
        await _shell.Start.RefreshAsync();
        _screen.Capture();
        _view.GetVisualDescendants().OfType<Button>().First(button => button.Content is "Scan").Focus();
        _gate.Reset();

        Press(Key.Enter);
        Assert.IsType<ScanningPage>(_shell.Page);
        _screen.Capture();
        Press(Key.Tab);
        Assert.Equal("Cancel", Assert.IsType<Button>(Focused).Content);

        Press(Key.Escape);
        await Wait.UntilAsync(() => _shell.Page is not ScanningPage);
        Assert.True(_shell.IsCancelled);
        _screen.Capture();
        Press(Key.Tab);
        Assert.Equal("Scan again", Assert.IsType<Button>(Focused).Content);
    }

    [AvaloniaTheory]
    [InlineData(360, 640)]
    [InlineData(800, 360)]
    [InlineData(1280, 500)]
    public async Task Focus_is_never_behind_the_floating_bar(int width, int height)
    {
        await _shell.ScanAsync(SamplePlatform.Drive, "System drive", AccessMode.Standard);
        await ((OverviewPage)_shell.Page).Save();
        await _shell.Start.RefreshAsync();
        (_screen.Window.Width, _screen.Window.Height) = (width, height);
        foreach (var show in new Action[] { () => _shell.Show(_shell.Start), () => _shell.Show(_shell.Tabs[1].Page), _shell.OpenSettings })
        {
            show();
            _screen.Capture();
            var scroll = _view.GetVisualDescendants().OfType<PageScroller>().Single();
            var seen = new HashSet<Control>();
            for (var i = 0; i < 60; i++)
            {
                Press(Key.Tab, i < 30 ? RawInputModifiers.None : RawInputModifiers.Shift);
                _screen.Settle();
                if (Focused is not { } focused || !scroll.IsVisualAncestorOf(focused))
                    continue;
                _screen.CheckIsClear(focused);
                seen.Add(focused);
            }

            Assert.NotEmpty(seen);
        }
    }

    [AvaloniaFact]
    public async Task Escape_works_before_anything_has_the_focus()
    {
        _shell.OpenSettings();
        _screen.Window.FocusManager.Focus(null);
        Press(Key.Escape);
        Assert.Same(_shell.Start, _shell.Page);
        await _shell.Start.RefreshAsync();
    }

    [AvaloniaFact]
    public async Task View_that_left_its_window_hears_no_more_keys()
    {
        // Android puts a new view into its window when the screen is turned
        _screen.Settle();
        _screen.Window.Content = null;
        _shell.OpenSettings();
        Press(Key.Escape);
        Assert.IsType<SettingsPage>(_shell.Page);
        _screen.Window.Content = new MainView(_shell);
        Press(Key.Escape);
        Assert.Same(_shell.Start, _shell.Page);
        await _shell.Start.RefreshAsync();
    }

    private void Press(Key key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        _screen.Window.KeyPress(key, modifiers, PhysicalKey.None, null);
        _screen.Window.KeyRelease(key, modifiers, PhysicalKey.None, null);
    }
}
