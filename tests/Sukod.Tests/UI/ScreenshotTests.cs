using Avalonia.Headless.XUnit;
using Sukod.Core;
using Sukod.UI;
using Sukod.UI.Pages;

namespace Sukod.Tests;

/// <summary>Draws every screen in light and dark, on a desktop and on a phone. Set SUKOD_SHOTS to a folder to keep the images.</summary>
public class ScreenshotTests
{
    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task All_screens_can_be_drawn(bool dark, bool phone)
    {
        var suffix = (phone ? "-phone" : "-desktop") + (dark ? "-dark" : "");
        using var gate = new ManualResetEventSlim(true);
        using var platform = new SamplePlatform { Files = new SampleDrive { Gate = gate } };
        var shell = new Shell(platform);
        using var screen = new Screen(new MainView(shell), phone ? 412 : 1280, phone ? 915 : 820, dark);

        await shell.Start.RefreshAsync();
        screen.Capture("start" + suffix);

        gate.Reset();
        var scan = shell.ScanAsync(SamplePlatform.Drive, "System drive", AccessMode.Standard);
        await Task.Delay(250);
        screen.Capture("scanning" + suffix);
        gate.Set();
        await scan;
        var overview = Assert.IsType<OverviewPage>(shell.Page);
        await overview.Loaded;
        screen.Capture("overview" + suffix);

        overview.ShowIssues();
        screen.Capture("issues" + suffix);
        Assert.IsType<IssuesPage>(shell.Page);
        Assert.Equal("Overview", shell.CurrentTab?.Name);

        await overview.Save();
        shell.Show(shell.Start);
        await shell.Start.RefreshAsync();
        screen.Capture("start-saved" + suffix);

        var question = shell.Start.Saved[0].Remove();
        screen.Capture("question" + suffix);
        shell.Back();
        await question;

        shell.OpenSettings();
        screen.Capture("settings" + suffix);
    }
}
