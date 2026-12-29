using System.Diagnostics;
using Sukod.Core;

namespace Sukod.UI.Pages;

/// <summary>Finds files with the same content and deletes the copies that the user marks.</summary>
public sealed class DuplicatesPage : Page
{
    /// <summary>How long after a cancel more groups are still made ready, so that a list is on screen within a second.</summary>
    private static readonly TimeSpan ReadyAfterStop = TimeSpan.FromMilliseconds(500);

    private readonly OpenScan _scan;
    private readonly FileList _files;
    private IReadOnlyList<CopyGroup> _found = [];
    private IReadOnlyList<CopyGroup> _listed = [];
    private DuplicateProgress? _progress;
    private DuplicateResult? _result;
    private (string Text, int Count)[] _skipped = [];
    private CopyRow? _selected;
    private int _notMarked;

    public DuplicatesPage(Shell shell, OpenScan scan) : base(shell)
    {
        _scan = scan;
        _files = new FileList(shell, scan);
        scan.Changed += TakeOutDeleted;
    }

    public override string Title => "Duplicates";

    public bool CanSearch => _scan.IsFromThisSystem && !IsSearching;

    public string SearchText => _result is null ? "Find duplicates" : "Search again";

    public bool IsSearching => _progress is not null;

    /// <summary>What the search is doing, what came out of it, or what it is for.</summary>
    public string Headline =>
        _progress is { } progress ? StageText(progress.Stage)
        : _result is null ? "Find files with the same content"
        : _found.Count == 0 ? "No duplicates found"
        : LeftOut > 0 ? "No copy that can be deleted"
        : "No duplicates left";

    public string Explanation =>
        _progress is { } progress ? $"Step {(int)progress.Stage + 1} of {Enum.GetValues<DuplicateStage>().Length}"
        : !_scan.IsFromThisSystem ? "This scan comes from another device, so its files can't be read here."
        : _result is null ? "Files of the same size are read and compared, so this can take a while. Nothing is changed, and files that are only stored online are not downloaded."
        : _found.Count == 0 ? "No two of the files that were compared have the same content."
        : "";

    public long BytesRead => _progress?.BytesRead ?? 0;

    public double ProgressShare => _progress is { } progress ? Texts.Share(progress.FilesDone, progress.FilesTotal) : 0;

    public string ProgressText => _progress is not { } progress ? ""
        : progress.Stage == DuplicateStage.Sizes ? Texts.Files(progress.FilesTotal)
        : $"{Texts.Number(progress.FilesDone)} of {Texts.Files(progress.FilesTotal)}";

    /// <summary>Groups with the most space to free first, each followed by its files.</summary>
    public IReadOnlyList<DuplicateRow> Rows { get; private set; } = [];

    public bool HasRows => Rows.Count > 0;

    public CopyRow? Selected
    {
        get => _selected;
        set
        {
            if (Set(ref _selected, value))
                Changed(nameof(HasSelected));
        }
    }

    public bool HasSelected => _selected is not null;

    public long CanFree { get; private set; }

    public string Summary =>
        $"{(IsPartial ? "At least " : "")}{Texts.Files(_listed.Sum(group => (long)group.Copies.Count))} in {Groups(_listed.Count)}, {ByteSize.Format(CanFree)} can be freed";

    public bool IsPartial => _result is not null && (_result.Cancelled || _scan.IsIncomplete(FileTree.Root));

    /// <summary>Everything that can be missing from the list, and why.</summary>
    public string Note
    {
        get
        {
            if (_result is null)
                return "";
            var parts = new List<string>();
            if (IsPartial)
                parts.Add($"{(_result.Cancelled ? "The search was stopped" : "The scan couldn't read everything")}, so there can be more duplicates.");
            if (LeftOut > 0)
                parts.Add($"Not listed: {Groups(LeftOut)} where no file can be deleted to free space, for example system files.");
            if (HasNotCompared)
                parts.Add(NotComparedText());
            return string.Join(" ", parts);
        }
    }

    public int NotCompared => (_result?.Issues.Count ?? 0) + (_result?.Skipped.Count ?? 0);

    public bool HasNotCompared => NotCompared > 0;

    public int MarkedCount { get; private set; }

    public long MarkedSize { get; private set; }

    public bool HasMarks => MarkedCount > 0;

    public double MarkedShare => Texts.Share(MarkedSize, CanFree);

    public string MarkedText => HasMarks ? $"{ByteSize.Format(MarkedSize)} marked for deletion" : "Nothing is marked yet";

    /// <summary>Why a quick choice can leave copies without a mark.</summary>
    public string Hint => "Apps can need their own copy of a file" + (_notMarked == 0 ? ""
        : $". {(_notMarked == 1 ? "1 copy in a program folder was" : $"{Texts.Number(_notMarked)} copies in program folders were")} not marked.");

    /// <summary>False while a deletion is prepared or runs, because the question is about the marks from before.</summary>
    internal bool CanMark => Shell.IsFree;

    public string DeleteText => HasMarks ? $"Delete {Texts.Files(MarkedCount)}, {ByteSize.Format(MarkedSize)}" : "Delete";

    private int LeftOut => _found.Count(group => group is { Copies.Count: > 1, CanFree: 0 });

    public Task SearchAsync()
    {
        if (!CanSearch)
            return Task.CompletedTask;
        var work = new Work(StageText(DuplicateStage.Sizes));
        return Shell.RunAsync(work, () => SearchAsync(work), "The search for duplicates didn't work.");
    }

    public void KeepNewest() => MarkAllExcept(copies => copies.FirstOrDefault());

    /// <summary>A copy with an unknown date is never taken for the oldest.</summary>
    public void KeepOldest() => MarkAllExcept(copies => copies.Where(copy => copy.Modified is not null).MinBy(copy => copy.Modified) ?? copies.FirstOrDefault());

    public void ClearMarks() => MarkAllExcept(null);

    public Task DeleteAsync() => DeleteFlow.RunAsync(Shell, _scan,
        _listed.SelectMany(group => group.Copies).Where(copy => copy.IsMarked).Select(copy => copy.Index).ToArray(),
        _found.Select(group => group.Source).ToArray());

    public void ShowInFolders()
    {
        if (_selected is { } row)
            _files.ShowInFolders(row.File);
    }

    /// <summary>Lists the files that weren't compared, each with its reason.</summary>
    public async Task ShowNotCompared()
    {
        if (_result is not { } result)
            return;
        var rows = await Task.Run(() => (IReadOnlyList<IssueRow>)
        [
            .. result.Issues.Select(issue => new IssueRow(issue.Path, issue.Reason == IssueReason.ReadError ? issue.Detail : Texts.Reason(issue))),
            .. result.Skipped.Select(index => new IssueRow(_scan.Tree.FullPath(index), WhySkipped(index).Reason)),
        ]);
        if (Shell.Page == this)
            Shell.Open(new IssuesPage(Shell, $"{Texts.Files(rows.Count)} not compared", "Any of them can be a duplicate too.", rows));
    }

    internal void MarksChanged()
    {
        MarkedCount = _listed.Sum(group => group.Marked);
        MarkedSize = _listed.Sum(group => group.Marked * group.Source.Size);
        foreach (var name in new[] { nameof(MarkedCount), nameof(MarkedSize), nameof(HasMarks), nameof(MarkedShare), nameof(MarkedText), nameof(DeleteText), nameof(Hint) })
            Changed(name);
    }

    private string NotComparedText()
    {
        var files = Texts.Files(NotCompared);
        if (_skipped.Length == 0)
            return $"{files} couldn't be compared.";
        if (_skipped[0].Count == NotCompared)
            return $"{files} not compared, {_skipped[0].Text}.";
        var parts = _skipped.Select((kind, i) => $"{Texts.Number(kind.Count)}{(i == 0 ? " of them" : "")} {kind.Text}").ToArray();
        return $"{files} not compared, {string.Join(", ", parts[..^1])}{(parts.Length == 1 ? "" : " and ")}{parts[^1]}.";
    }

    private (string Text, string Reason) WhySkipped(int file) =>
        _scan.Tree.Has(file, EntryFlags.CloudOnly) ? ("only stored online", "Only stored online. Reading it would download it.")
        : _scan.Tree.Has(file, EntryFlags.ViewOnly) ? ("view only", "View only. This access can't delete it.")
        : _scan.Tree.Separator == '\\' ? ("in the Recycle Bin", "Already in the Recycle Bin, so it doesn't count as a copy.")
        : ("in the trash", "Already in the trash, so it doesn't count as a copy.");

    private static string Groups(int count) => count == 1 ? "1 group" : $"{Texts.Number(count)} groups";

    private static string StageText(DuplicateStage stage) => stage switch
    {
        DuplicateStage.Sizes => "Looking for files of the same size",
        DuplicateStage.PartialHash => "Comparing the start and end of files",
        _ => "Comparing whole files",
    };

    private async Task SearchAsync(Work work)
    {
        (_result, _found, _skipped) = (null, [], []);
        _progress = new DuplicateProgress(DuplicateStage.Sizes, 0, _scan.Tree.FileCount(FileTree.Root), 0);
        List();
        try
        {
            var sinceStop = new Stopwatch();
            using var stopped = work.Token.Register(sinceStop.Start);
            var platform = Shell.Platform;
            var reader = platform.CreateLister(Shell.Start.GrantedLike(_scan.Result.Mode));
            var result = await DuplicateFinder.FindAsync(_scan.Tree, reader, new Progress<DuplicateProgress>(Report), work.Token);
            (_found, _skipped) = await Task.Run(() => (GroupsOf(result, platform.ProtectedPaths, sinceStop), result.Skipped
                .CountBy(file => WhySkipped(file).Text).OrderByDescending(kind => kind.Value).Select(kind => (kind.Key, kind.Value)).ToArray()));
            _result = _found.Count < result.Groups.Count ? result with { Cancelled = true } : result;
        }
        finally
        {
            _progress = null;
            List();
        }

        void Report(DuplicateProgress progress)
        {
            // the last reports can arrive after the end
            if (!IsSearching)
                return;
            if (!work.IsStopping)
                work.Text = StageText(progress.Stage);
            _progress = progress;
            Changed("");
        }
    }

    private CopyGroup[] GroupsOf(DuplicateResult result, ProtectedPaths rules, Stopwatch sinceStop)
    {
        var (check, isProgram) = (Deletion.Checker(_scan.Tree, rules), Deletion.ProgramChecker(_scan.Tree, rules));
        var groups = new CopyGroup[result.Groups.Count];
        var ready = 0;
        // checking hundreds of thousands of paths can take longer than a cancel may, and the biggest come first
        while (ready < groups.Length && (ready == 0 || sinceStop.Elapsed < ReadyAfterStop))
        {
            var (first, files) = (ready, 0);
            while (ready < groups.Length && files < 10_000)
                files += result.Groups[ready++].Files.Count;
            Parallel.For(first, ready, i => groups[i] = new CopyGroup(this, _scan, result.Groups[i], check, isProgram));
        }

        return [.. groups.Take(ready).OrderByDescending(group => group.CanFree)];
    }

    /// <param name="keep">
    /// Picks the copy to keep, or null to mark nothing. A program or the system can delete its own copy at any time, for
    /// example a temporary one, so it is only offered the others.
    /// </param>
    private void MarkAllExcept(Func<IEnumerable<CopyRow>, CopyRow?>? keep)
    {
        if (!CanMark)
            return;
        foreach (var group in _listed)
            group.MarkAllExcept(keep?.Invoke(group.Copies.Where(copy => !copy.IsProgram)));
        _notMarked = keep is null ? 0 : _listed.Sum(group => group.Copies.Count(copy => copy is { CanGo: true, IsProgram: true }));
        MarksChanged();
    }

    private void TakeOutDeleted()
    {
        foreach (var group in _found)
            group.TakeOutDeleted();
        List();
    }

    private void List()
    {
        _listed = _found.Where(group => group.CanFree > 0).ToArray();
        CanFree = _listed.Sum(group => group.CanFree);
        var rows = new List<DuplicateRow>();
        foreach (var group in _listed)
        {
            rows.Add(group);
            rows.AddRange(group.Copies);
        }

        Rows = rows;
        _selected = null;
        _notMarked = 0;
        MarksChanged();
        Changed("");
    }
}

/// <summary>A row of the list: a group of identical files or one of the files.</summary>
public abstract class DuplicateRow : Observable
{
    public bool IsFile => this is CopyRow;

    /// <summary>What a screen reader says.</summary>
    public abstract string Label { get; }
}

/// <summary>Files with the same content. At least one of them always stays.</summary>
public sealed class CopyGroup : DuplicateRow
{
    private readonly DuplicatesPage _page;

    public CopyGroup(DuplicatesPage page, OpenScan scan, DuplicateGroup source, Func<int, DeletionBlock> check, Func<int, bool> isProgram)
    {
        (_page, Scan, Source) = (page, scan, source);
        var copies = new CopyRow[source.Files.Count];
        var order = new (long Newest, bool CanGo, int Index)[copies.Length];
        // the page makes small groups ready at the same time, but one group can have all the files
        if (copies.Length < 1000)
        {
            for (var i = 0; i < copies.Length; i++)
                Add(i);
        }
        else
        {
            Parallel.For(0, copies.Length, Add);
        }

        // of equally old files, one that stays anyway is the best one to keep
        Array.Sort(order, copies);
        Copies = copies;
        CanFree = SpaceToFree();

        void Add(int i)
        {
            var copy = new CopyRow(this, source.Files[i], check(source.Files[i]), isProgram(source.Files[i]));
            (copies[i], order[i]) = (copy, (-(copy.Modified ?? default).Ticks, copy.CanGo, copy.Index));
        }
    }

    public OpenScan Scan { get; }

    public DuplicateGroup Source { get; }

    /// <summary>The newest first, unknown dates last.</summary>
    public IReadOnlyList<CopyRow> Copies { get; private set; }

    public int Marked { get; private set; }

    public bool CanMarkMore => Marked < Copies.Count - 1;

    /// <summary>Space that is free again when as few copies as possible are left.</summary>
    public long CanFree { get; private set; }

    public string Name => $"{Texts.Number(Copies.Count)} copies of {ByteSize.Format(Source.Size)}";

    public string CanFreeText => ByteSize.Format(CanFree);

    public override string Label => $"{Name}, {CanFreeText} can be freed";

    public void Mark(CopyRow copy, bool mark)
    {
        if (copy.IsMarked == mark || !copy.CanChange || !_page.CanMark)
            return;
        copy.Set(mark);
        Update();
        _page.MarksChanged();
    }

    /// <param name="keep">The copy to keep, or null to mark nothing.</param>
    public void MarkAllExcept(CopyRow? keep)
    {
        foreach (var copy in Copies)
            copy.Set(keep is not null && copy is { CanGo: true, IsProgram: false } && copy != keep);
        Update();
    }

    public void TakeOutDeleted()
    {
        if (!Copies.Any(IsGone))
            return;
        Copies = Copies.Where(copy => !IsGone(copy)).ToArray();
        CanFree = SpaceToFree();
        // the copy that was to stay can be gone too, when it was deleted on another page
        if (Copies.Count > 0 && Copies.All(copy => copy.IsMarked || copy.IsProgram))
            (Copies.FirstOrDefault(copy => !copy.IsProgram) ?? Copies[0]).Set(false);
        Update();

        bool IsGone(CopyRow copy) => Scan.Tree.Has(copy.Index, EntryFlags.Removed);
    }

    private long SpaceToFree() => Source.Size * Math.Min(Copies.Count(copy => copy.CanGo), Copies.Count - 1);

    private void Update()
    {
        Marked = Copies.Count(copy => copy.IsMarked);
        // the last copy can't be marked, so one mark can change the other rows
        foreach (var copy in Copies)
            copy.Refresh();
    }
}

/// <summary>One of several identical files. Texts are made when the row is drawn.</summary>
public sealed class CopyRow(CopyGroup group, int index, DeletionBlock block, bool isProgram) : DuplicateRow
{
    public int Index { get; } = index;

    public FileRow File => new(group.Scan, Index);

    public DateTime? Modified => group.Scan.Tree.Modified(Index);

    /// <summary>False when it must stay, or when deleting it would free nothing.</summary>
    public bool CanGo => block == DeletionBlock.None && !HasOtherName;

    /// <summary>Kept by a program or the system for itself, so quick choices never mark it and never rely on it.</summary>
    public bool IsProgram => isProgram || block != DeletionBlock.None;

    public bool IsMarked { get; private set; }

    public bool CanChange => CanGo && (IsMarked || group.CanMarkMore);

    /// <summary>The mark, for the box in the row.</summary>
    public bool Mark
    {
        get => IsMarked;
        set => group.Mark(this, value);
    }

    public IReadOnlyList<Badge> Badges => StaysBecause is { } reason ? [new Badge("Stays", reason), .. File.Badges] : File.Badges;

    /// <summary>Second line on narrow screens.</summary>
    public string Details => string.Join(", ", Badges.Select(badge => badge.Text).Append(File.Folder));

    public override string Label => $"{(IsMarked ? "Marked for deletion" : StaysBecause is { } reason ? $"Stays. {reason}" : "Not marked")}, {group.Name}, {File.Label}";

    private bool HasOtherName => group.Scan.Tree.Has(Index, EntryFlags.HardLinked);

    private string? StaysBecause => block != DeletionBlock.None ? Texts.Block(block)
        : HasOtherName ? "The same file has another name too, so deleting this one frees no space."
        : CanChange ? null : "It is the last copy.";

    internal void Set(bool mark) => IsMarked = mark;

    internal void Refresh() => Changed("");
}
