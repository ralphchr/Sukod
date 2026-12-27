using Sukod.Core;

namespace Sukod.UI.Pages;

public sealed record AppRow(string Name, string Details, long Size, double Share)
{
    public string SizeText => ByteSize.Format(Size);

    /// <summary>What a screen reader says.</summary>
    public string Label => $"{Name}, {SizeText}, {Details}";
}

/// <summary>How much space each installed app uses. Only Android tells this, and only with the user's permission.</summary>
public sealed class AppsPage(Shell shell) : Page(shell)
{
    private readonly LastLoad _load = new();
    private IReadOnlyList<AppIssue> _missing = [];

    /// <summary>Completes when the sizes are there.</summary>
    public Task Loaded { get; private set; } = Task.CompletedTask;

    public override string Title => "App sizes";

    public bool NeedsAccess { get; private set; }

    /// <summary>Why there is no list, or what was found.</summary>
    public string Summary { get; private set; } = "";

    public IReadOnlyList<AppRow> Rows { get; private set; } = [];

    public bool HasRows => Rows.Count > 0;

    public bool HasMissing => _missing.Count > 0;

    public string MissingText => $"{Apps(_missing.Count)} couldn't be read";

    public override void Shown() => Load("");

    /// <summary>The user is back from the settings of the phone.</summary>
    public void Resumed() => Load(NeedsAccess ? "Usage access is still off, so there is nothing to show." : "");

    public async Task Allow()
    {
        try
        {
            // the settings page of the phone is open now, and the answer comes with Resumed
            if (await Shell.Platform.RequestAppUsageAsync() != AccessRequestResult.SettingsOpened)
                Resumed();
        }
        catch (Exception e)
        {
            Load($"Sukod couldn't ask for access. {e.Message}");
        }
    }

    public void ShowMissing() => Shell.Open(new IssuesPage(Shell, MissingText, "Their space is missing from the total.",
        _missing.Select(app => new IssueRow(app.Package, app.Reason)).ToList()));

    private void Load(string refusal)
    {
        NeedsAccess = Shell.Platform.AppUsageState != AccessState.Granted;
        if (NeedsAccess)
        {
            _load.Cancel();
            Use([], [], refusal);
            Loaded = Task.CompletedTask;
            return;
        }

        if (!HasRows)
            Summary = "Reading the app sizes";
        Changed("");
        Loaded = _load.RunAsync(
            cancel =>
            {
                var (apps, missing) = Shell.Platform.GetAppUsageAsync(cancel).GetAwaiter().GetResult();
                var total = apps.Sum(SizeOf);
                var rows = apps.OrderByDescending(SizeOf).ThenBy(app => app.Name, StringComparer.CurrentCultureIgnoreCase)
                    .Select(app => new AppRow(app.Name,
                        $"app {ByteSize.Format(app.AppBytes)}, data {ByteSize.Format(app.DataBytes)}, cache {ByteSize.Format(app.CacheBytes)}",
                        SizeOf(app), Texts.Share(SizeOf(app), total))).ToList();
                return (rows, missing, Summary: $"{(missing.Count > 0 ? "At least " : "")}{ByteSize.Format(total)} in {Apps(apps.Count)}");
            },
            found => Use(found.rows, found.missing, found.Summary),
            e =>
            {
                // access can be taken away at any time
                NeedsAccess = Shell.Platform.AppUsageState != AccessState.Granted;
                Use([], [], NeedsAccess ? "" : $"The app sizes couldn't be read. {e.Message}");
            });

        static long SizeOf(AppUsage app) => app.AppBytes + app.DataBytes + app.CacheBytes;
    }

    private void Use(IReadOnlyList<AppRow> rows, IReadOnlyList<AppIssue> missing, string summary)
    {
        (Rows, _missing, Summary) = (rows, missing, summary);
        Changed("");
    }

    private static string Apps(int count) => count == 1 ? "1 app" : $"{Texts.Number(count)} apps";
}
