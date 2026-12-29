using Avalonia.Platform.Storage;
using Sukod.Core;

namespace Sukod.UI.Pages;

/// <summary>A row with a bar: a category or a folder.</summary>
public sealed record ShareRow(string Name, string Details, long Size, double Share)
{
    public string ShareText => IsUnknown ? "" : Texts.Percent(Share);

    /// <summary>Something inside has an unknown size, so this is the least it can be.</summary>
    public bool IsAtLeast { get; init; }

    /// <summary>Nothing of the size is known.</summary>
    public bool IsUnknown { get; init; }

    public string SizeText => IsAtLeast ? $"at least {Number}" : Number;

    /// <summary>For the eye: "at least" is written once in the card, because it goes for most of its rows. An unknown size still says so itself.</summary>
    public string Number => IsUnknown ? "unknown" : ByteSize.Format(Size);

    /// <summary>What a screen reader says.</summary>
    public string Label => string.Join(", ", new[] { Name, Details, SizeText, ShareText }.Where(part => part.Length > 0));
}

/// <summary>The totals of a scan.</summary>
public sealed class OverviewPage : Page
{
    private const int Rows = 6;

    private readonly OpenScan _scan;
    private readonly LastLoad _load = new();
    private long _hiddenSize, _hiddenFiles;
    private bool _isLoaded;

    public OverviewPage(Shell shell, OpenScan scan) : base(shell)
    {
        _scan = scan;
        scan.Changed += Load;
        Load();
    }

    /// <summary>Completes when the numbers are ready.</summary>
    public Task Loaded { get; private set; } = Task.CompletedTask;

    public override string Title => _scan.Name;

    public string Path => _scan.Tree.RootPath;

    public string ScannedText => IsSaved
        ? $"Saved scan from {Texts.Date(_scan.Result.StartedAt)}"
        : $"Scanned {Texts.Date(_scan.Result.StartedAt)} in {Texts.Time(_scan.Result.Duration)}";

    public bool IsSaved => _scan.SavedAt is not null;

    public long Total => _scan.Tree.Size(FileTree.Root);

    /// <summary>Something has an unknown size, so every number is only the least it can be.</summary>
    public bool IsIncomplete => _scan.IsIncomplete(FileTree.Root);

    public string CountText =>
        $"{Texts.Files(_scan.Tree.FileCount(FileTree.Root))} in {Texts.Folders(_scan.Tree.FolderCount(FileTree.Root))}";

    public bool HasSizeOnDisk => _scan.Result.HasSizeOnDisk;

    public string OnDiskText => $"{ByteSize.Format(_scan.Tree.Allocated(FileTree.Root))} on disk";

    /// <summary>Read out for both, because "at least" is only written once at the top of the card.</summary>
    public string FoundLabel => $"{(IsIncomplete ? "at least " : "")}{CountText}"
        + (HasSizeOnDisk ? $", {Texts.Size(_scan.Tree.Allocated(FileTree.Root), IsIncomplete)} on disk" : "");

    public bool HasUsage => _scan.Result.Usage is not null;

    public double DriveShare => _scan.Result.Usage is { } usage ? Texts.Share(usage.Used, usage.Total) : 0;

    public string DriveText => _scan.Result.Usage is { } usage
        ? $"{ByteSize.Format(usage.Used)} of {ByteSize.Format(usage.Total)} on this drive is used, {ByteSize.Format(usage.Free)} is free"
        : "";

    /// <summary>False while the numbers below are being added up.</summary>
    public bool IsLoaded => _isLoaded;

    /// <summary>What is shown instead of the numbers until they are loaded.</summary>
    public string Status { get; private set; } = Texts.Loading;

    public long HiddenSize => _hiddenSize;

    public string HiddenText => $"{Texts.Files(_hiddenFiles)}, {Texts.Percent(Texts.Share(_hiddenSize, Total))} of what was found";

    public IReadOnlyList<ShareRow> Attributes { get; private set; } = [];

    public IReadOnlyList<ShareRow> Types { get; private set; } = [];

    public IReadOnlyList<ShareRow> LargestFolders { get; private set; } = [];

    /// <summary>Folders that were read to the end have exact sizes, also in a partial scan.</summary>
    public bool HasPartialFolders => LargestFolders.Any(row => row.IsAtLeast);

    public bool KnowsUnaccounted => _scan.Result.Unaccounted is not null;

    /// <summary>Can come out below zero when files changed during the scan.</summary>
    public long Unaccounted => Math.Max(_scan.Result.Unaccounted ?? 0, 0);

    public string UnaccountedText => _scan.Result switch
    {
        { Cancelled: true } => "Not known, because the scan was cancelled",
        { HasSizeOnDisk: false } => "Not known, because this access can't tell sizes on disk",
        { IsLimited: true } => "Used on the drive but not found. A scan with more access can show more of it.",
        _ => "Used on the drive but not found. File system data, snapshots and files that changed during the scan end up here.",
    };

    /// <summary>What couldn't be read. Nothing is missing because of a place that was left out on purpose.</summary>
    public int IssueCount => _scan.Result.UnreadableCount;

    /// <summary>The list also names what was left out.</summary>
    public bool HasIssues => _scan.Result.Issues.Count > 0;

    public string IssueTitle => HasIssues && IssueCount == 0 && !IsCancelled && !IsIncomplete ? "Left out" : "Not readable";

    public string IssueText => IssueCount > 0 ? $"{Texts.Items(IssueCount)} couldn't be read{(LeftOutCount > 0 ? $", {LeftOutText}" : "")}"
        : (IsCancelled ? "Nothing failed until the scan was cancelled. What comes after that is not known."
            : IsIncomplete ? "Some sizes are unknown."
            : HasIssues ? "Everything was read." : "Everything in this folder was read.") + (HasIssues ? $" {LeftOutText}." : "");

    private int LeftOutCount => _scan.Result.Issues.Count - IssueCount;

    private string LeftOutText => $"{Texts.Items(LeftOutCount)} left out on purpose";

    public bool IsCancelled => _scan.Result.Cancelled;

    public bool CanScanAgain => !IsSaved;

    /// <summary>Only Android tells what its apps use. A saved scan can be of another device.</summary>
    public bool CanShowApps => !IsSaved && Shell.Platform.AppUsageState is not null;

    public void ShowApps() => Shell.Open(new AppsPage(Shell));

    public void ShowIssues() => Shell.Open(new IssuesPage(Shell, IssueCount > 0 ? IssueText : LeftOutText,
        string.Join(" ", new[]
        {
            IssueCount > 0 ? "Whatever has an unknown size is missing from all totals. Files where only the date is invalid are counted." : "",
            IssueCount > 0 && _scan.Result.IsLimited ? "A scan with more access may read more." : "",
            LeftOutCount > 0 ? "What was left out on purpose holds no files of its own or is counted elsewhere, so nothing is missing because of it." : "",
        }.Where(part => part.Length > 0)),
        _scan.Result.Issues.OrderBy(issue => issue.Reason == IssueReason.LeftOut).Select(issue => new IssueRow(issue.Path, Texts.Reason(issue))).ToList()));

    public Task ScanAgain() => Shell.Start.ScanAsync(Path, Title);

    public Task Save() => WriteAsync("Saving the scan", "Scan saved. It is listed under Saved scans.",
        cancel => Shell.SavedScans.SaveAsync(_scan, cancel));

    public Task ExportCsv() => ExportAsync("CSV table", ".csv", ScanExporter.WriteCsvAsync);

    public Task ExportJson() => ExportAsync("JSON file", ".json", ScanExporter.WriteJsonAsync);

    public Task ExportScan() => ExportAsync("Sukod scan", SavedScans.Extension, SavedScans.SaveAsync);

    private async Task ExportAsync(string type, string extension, Func<ScanResult, Stream, CancellationToken, Task> write)
    {
        if (Shell.Storage is not { CanSave: true } storage)
            return;
        var file = await Shell.PickAsync(() => storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export the scan",
            SuggestedFileName = SavedScanFolder.FileName(_scan) + extension,
            FileTypeChoices = [new FilePickerFileType(type) { Patterns = ["*" + extension] }],
        }));
        if (file is null)
            return;
        await WriteAsync("Exporting the scan", $"Exported to {file.Name}",
            cancel => WholeFile.WriteAsync(file, output => write(_scan.Result, output, cancel)));
    }

    private Task WriteAsync(string doing, string done, Func<CancellationToken, Task> write)
    {
        var work = new Work(doing) { FitsWithScan = true };
        return Shell.RunAsync(work, async () =>
        {
            await Task.Run(() => write(work.Token));
            Shell.Notice = new Notice(done) { IsDone = true };
        }, "This couldn't be written.");
    }

    private void Load()
    {
        if (!_isLoaded)
            Status = Texts.Loading;
        Changed("");
        var tree = _scan.Tree;
        Loaded = _load.RunAsync(
            _ => (
                TreeQueries.ByCategory(tree, EntryFilter.Everything),
                TreeQueries.ByAttribute(tree),
                TreeQueries.ByCategory(tree, new EntryFilter { Exclude = EntryFlags.Hidden | EntryFlags.System }),
                TreeQueries.ChildrenBySize(tree, FileTree.Root).Where(tree.IsFolder).Take(Rows).ToArray()),
            found => Use(found.Item1, found.Item2, found.Item3, found.Item4),
            e =>
            {
                (_isLoaded, Status, Attributes, Types, LargestFolders) = (false, Texts.LoadFailed(e), [], [], []);
                Changed("");
            });
    }

    private void Use(IReadOnlyList<BreakdownRow> types, IReadOnlyList<BreakdownRow> attributes, IReadOnlyList<BreakdownRow> plain, int[] folders)
    {
        var tree = _scan.Tree;
        _hiddenSize = Total - plain.Sum(row => row.Size);
        _hiddenFiles = tree.FileCount(FileTree.Root) - plain.Sum(row => row.Files);
        // what couldn't be read can belong to any of these
        var isIncomplete = IsIncomplete;
        Attributes = attributes.Where(row => row.Files > 0)
            .Select(row => Row(row.Label, Texts.Items(row.Files), row.Size) with { IsAtLeast = isIncomplete }).ToList();
        Types = types.Select(row => Row(row.Label, Texts.Files(row.Files), row.Size) with { IsAtLeast = isIncomplete }).ToList();
        LargestFolders = folders.Select(index => Row(tree.Name(index), Texts.Files(tree.FileCount(index)), tree.Size(index)) with
        {
            IsAtLeast = tree.Size(index) > 0 && _scan.IsIncomplete(index),
            IsUnknown = tree.Size(index) == 0 && _scan.IsIncomplete(index),
        }).ToList();
        _isLoaded = true;
        Changed("");
    }

    private ShareRow Row(string name, string details, long size) => new(name, details, size, Texts.Share(size, Total));
}
