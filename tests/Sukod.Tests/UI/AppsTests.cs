using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Sukod.Core;
using Sukod.UI;
using Sukod.UI.Pages;

namespace Sukod.Tests;

public sealed class AppsTests : IDisposable
{
    private const long MB = 1 << 20;

    private readonly SamplePlatform _platform = new() { AppUsageState = AccessState.NeedsApproval, Apps = Sample, Answer = AccessRequestResult.SettingsOpened };
    private readonly Shell _shell;

    public AppsTests() => _shell = new Shell(_platform);

    public void Dispose() => _platform.Dispose();

    [AvaloniaFact]
    public async Task Only_a_scan_of_this_phone_offers_app_sizes()
    {
        var overview = await ScanAsync();
        Assert.True(overview.CanShowApps);
        _platform.AppUsageState = null;
        Assert.False(overview.CanShowApps);

        _platform.AppUsageState = AccessState.Granted;
        await overview.Save();
        await _shell.Start.RefreshAsync();
        await _shell.Start.Saved[0].Open();
        Assert.False(Assert.IsType<OverviewPage>(_shell.Page).CanShowApps);
    }

    [AvaloniaFact]
    public async Task Access_is_asked_for_only_by_the_button_and_can_be_refused()
    {
        var page = await OpenAsync();
        Assert.Equal((true, "", 0), (page.NeedsAccess, page.Summary, _platform.AppRequests));

        await page.Allow();
        Assert.Equal((true, "", 1), (page.NeedsAccess, page.Summary, _platform.AppRequests));
        await _shell.ResumedAsync();
        Assert.Equal((true, "Usage access is still off, so there is nothing to show."), (page.NeedsAccess, page.Summary));

        _platform.Answer = AccessRequestResult.Declined;
        page.Shown();
        await page.Allow();
        Assert.StartsWith("Usage access is still off", page.Summary);

        _platform.Ask = () => throw new InvalidOperationException("No such page.");
        await page.Allow();
        Assert.Equal((true, "Sukod couldn't ask for access. No such page."), (page.NeedsAccess, page.Summary));

        _platform.AppUsageState = AccessState.Granted;
        await _shell.ResumedAsync();
        await page.Loaded;
        Assert.Equal((false, 4), (page.NeedsAccess, page.Rows.Count));
    }

    [AvaloniaFact]
    public async Task New_window_after_the_visit_to_the_settings_shows_the_apps()
    {
        var page = await OpenAsync();
        await page.Allow();
        Assert.True(page.NeedsAccess);
        _platform.AppUsageState = AccessState.Granted;
        using var screen = new Screen(new MainView(_shell), 412, 915);
        await Wait.UntilAsync(() => page.HasRows);
        Assert.Same(page, _shell.Page);
    }

    [AvaloniaFact]
    public async Task Apps_are_listed_by_all_their_space_and_missing_ones_are_named()
    {
        _platform.AppUsageState = AccessState.Granted;
        var page = await OpenAsync();
        await page.Loaded;

        Assert.Equal("At least 1000.0 MB in 4 apps", page.Summary);
        Assert.Equal([("Sample maps", "600.0 MB"), ("Sample camera with a very long name for a phone", "300.0 MB"), ("Sample notes", "100.0 MB"), ("Sample system part", "0 B")],
            page.Rows.Select(row => (row.Name, row.SizeText)));
        Assert.Equal(("app 100.0 MB, data 450.0 MB, cache 50.0 MB", 0.6), (page.Rows[0].Details, page.Rows[0].Share));
        Assert.Equal((true, "2 apps couldn't be read"), (page.HasMissing, page.MissingText));
        page.ShowMissing();
        Assert.Equal([("sample.gone", "Package not found", "IconWarning"), ("sample.other", "Not allowed", "IconWarning")],
            Assert.IsType<IssuesPage>(_shell.Page).Rows.Select(row => (row.Path, row.Reason, row.Icon)));

        _shell.Back();
        await page.Loaded;
        _platform.Apps = () => new AppUsageList([new("Sample maps", "sample.maps", MB, 0, 0)], []);
        await _shell.ResumedAsync();
        await page.Loaded;
        Assert.Equal(("1.0 MB in 1 app", false), (page.Summary, page.HasMissing));
    }

    [AvaloniaFact]
    public async Task Errors_and_access_that_is_taken_away_are_shown()
    {
        _platform.AppUsageState = AccessState.Granted;
        _platform.Apps = () => throw new IOException("The service doesn't answer.");
        var page = await OpenAsync();
        await page.Loaded;
        Assert.Equal((false, "The app sizes couldn't be read. The service doesn't answer."), (page.NeedsAccess, page.Summary));

        _platform.Apps = () =>
        {
            _platform.AppUsageState = AccessState.NeedsApproval;
            throw new UnauthorizedAccessException("Usage access is turned off.");
        };
        page.Shown();
        await page.Loaded;
        Assert.Equal((true, false), (page.NeedsAccess, page.HasRows));
    }

    [AvaloniaFact]
    public async Task List_that_arrives_after_access_was_turned_off_is_not_shown()
    {
        using var gate = new ManualResetEventSlim();
        _platform.AppUsageState = AccessState.Granted;
        _platform.Apps = () =>
        {
            gate.Wait(TimeSpan.FromSeconds(20));
            return Sample();
        };
        var page = await OpenAsync();
        var reading = page.Loaded;
        _platform.AppUsageState = AccessState.NeedsApproval;
        await _shell.ResumedAsync();
        gate.Set();
        await reading;
        Assert.Equal((true, false, false, ""), (page.NeedsAccess, page.HasRows, page.HasMissing, page.Summary));
    }

    [AvaloniaTheory]
    [InlineData(360, 640, false)]
    [InlineData(360, 640, true)]
    [InlineData(760, 360, false)]
    [InlineData(1280, 820, false)]
    public async Task App_sizes_fit_on_every_screen(int width, int height, bool dark)
    {
        var overview = await ScanAsync();
        using var screen = new Screen(new MainView(_shell), width, height, dark);
        await overview.Loaded;
        screen.Capture();
        var button = screen.Window.GetVisualDescendants().OfType<Button>().Single(button => button is { Name: "ShowApps" });
        button.BringIntoView();
        Check("overview");
        var page = await OpenAsync(overview);
        Check("access");
        _platform.AppUsageState = AccessState.Granted;
        await _shell.ResumedAsync();
        await page.Loaded;
        Check("list");

        void Check(string place)
        {
            var name = $"apps-{place}-{width}{(dark ? "-dark" : "")}";
            screen.Capture(name);
            screen.CheckFits("bar");
            screen.CheckNames(name);
            screen.CheckRings(name);
            screen.CheckText(name);
        }
    }

    private static AppUsageList Sample() => new(
        [
            new("Sample notes", "sample.notes", 60 * MB, 30 * MB, 10 * MB),
            new("Sample maps", "sample.maps", 100 * MB, 450 * MB, 50 * MB),
            new("Sample system part", "sample.system", 0, 0, 0),
            new("Sample camera with a very long name for a phone", "sample.camera", 200 * MB, 100 * MB, 0),
        ],
        [new("sample.gone", "Package not found"), new("sample.other", "Not allowed")]);

    private async Task<OverviewPage> ScanAsync()
    {
        await _shell.ScanAsync(SamplePlatform.Drive, "System drive", AccessMode.Standard);
        return Assert.IsType<OverviewPage>(_shell.Page);
    }

    private async Task<AppsPage> OpenAsync(OverviewPage? overview = null)
    {
        (overview ?? await ScanAsync()).ShowApps();
        return Assert.IsType<AppsPage>(_shell.Page);
    }
}
