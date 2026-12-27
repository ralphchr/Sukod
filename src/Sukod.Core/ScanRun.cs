using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security;

namespace Sukod.Core;

/// <summary>One running scan. Everything the workers share is guarded by the gate.</summary>
internal sealed class ScanRun(ScanRequest request, IProgress<ScanProgress>? progress, CancellationToken cancel)
{
    private readonly object _gate = new();
    private readonly FileTree _tree = new(request.Root);
    private readonly List<ScanIssue> _issues = [];
    private readonly FileIdMap _seen = new();
    private readonly List<(int First, int Other)> _hardLinks = [];
    // files whose names were listed with different details, by their first name, with what a second look at each name gave
    private readonly Dictionary<int, NewEntry?> _unsure = [];
    private readonly Stack<(int Name, int First)> _toReadAgain = new();
    // last in, first out: finishing one branch before the next keeps this short
    private readonly Stack<(int Folder, string ParentPath)> _waiting = new();
    private readonly HashSet<int> _busy = [];
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private long _files, _folders, _bytes;
    private string _currentFolder = request.Root;
    private bool _interrupted;
    private bool _closed;

    private bool Stopped => _closed || cancel.IsCancellationRequested;

    public ScanResult Run()
    {
        // the lister would complete such a path with whatever folder is current
        if (!(OperatingSystem.IsWindows() ? WindowsPath.IsFull(request.Root) : request.Root.StartsWith('/')))
            throw new IOException($"{request.Root} is not a full path.");

        var startedAt = DateTimeOffset.Now;
        _waiting.Push((FileTree.Root, ""));
        try
        {
            using (cancel.Register(WakeAll))
            {
                RunWorkers(Work);
                if (FindUnsure())
                    RunWorkers(ReadAgain);
            }
        }
        finally
        {
            lock (_gate)
                _closed = true;
            WakeAll();
        }

        foreach (var folder in _waiting.Select(next => next.Folder).Concat(_busy))
        {
            _interrupted = true;
            _tree.AddFlags(folder, EntryFlags.Unreadable);
        }

        SettleDetails();
        SettleHardLinks();
        _tree.Complete();
        progress?.Report(Snapshot());
        return new ScanResult
        {
            Tree = _tree,
            Issues = _issues,
            Mode = request.Mode,
            StartedAt = startedAt,
            Duration = _clock.Elapsed,
            Cancelled = _interrupted,
            HasSizeOnDisk = request.Lister.ReportsSizeOnDisk,
            Usage = request.Usage,
            FoundOnDisk = _tree.Allocated(FileTree.Root),
        };
    }

    private void RunWorkers(Action work) =>
        Workers.Run(Math.Clamp(Environment.ProcessorCount, 2, 8), work, () => progress?.Report(Snapshot()), cancel);

    private void Work()
    {
        var entries = new List<NewEntry>();
        var issues = new List<ScanIssue>();
        while (TryTake(out var folder, out var parentPath))
        {
            var path = PathOf(folder, parentPath);
            Volatile.Write(ref _currentFolder, path);
            Exception? error = null;
            try
            {
                request.Lister.List(path, entries, issues, cancel);
            }
            catch (Exception ex)
            {
                error = ex;
            }

            Finish(folder, path, entries, issues, error);
            issues.Clear();
            // don't hold on to the memory of one huge folder
            if (entries.Capacity > 1 << 16)
                entries = [];
            else
                entries.Clear();
        }
    }

    // same as FileTree.FullPath, but without walking up every time, which takes minutes in very deep folders
    private string PathOf(int folder, string parentPath)
    {
        if (folder == FileTree.Root)
            return _tree.RootPath;
        return parentPath[^1] == _tree.Separator
            ? parentPath + _tree.Name(folder)
            : $"{parentPath}{_tree.Separator}{_tree.Name(folder)}";
    }

    private bool TryTake(out int folder, out string parentPath)
    {
        lock (_gate)
        {
            while (_waiting.Count == 0 && _busy.Count > 0 && !Stopped)
                Monitor.Wait(_gate);
            (folder, parentPath) = (0, "");
            if (Stopped || !_waiting.TryPop(out var next))
                return false;
            (folder, parentPath) = next;
            return _busy.Add(folder);
        }
    }

    private void Finish(int folder, string path, List<NewEntry> entries, List<ScanIssue> issues, Exception? error)
    {
        lock (_gate)
        {
            // the scan already returned its result, so this one came too late
            if (_closed)
                return;

            _busy.Remove(folder);
            _interrupted |= cancel.IsCancellationRequested;
            if (error is not null && !(error is OperationCanceledException && cancel.IsCancellationRequested))
            {
                if (folder == FileTree.Root && entries.Count == 0)
                    throw new IOException($"{path} can't be read. {error.Message}", error);
                // the lister may already have given a better reason for this folder
                if (!issues.Exists(issue => issue.Path == path))
                    issues.Add(new ScanIssue(path, ReasonOf(error), error.Message));
            }

            if (error is not null || issues.Exists(issue => issue.Path == path))
                _tree.AddFlags(folder, EntryFlags.Unreadable);
            _issues.AddRange(issues);
            Add(folder, path, CollectionsMarshal.AsSpan(entries));
            Monitor.PulseAll(_gate);
        }
    }

    private void Add(int folder, string path, ReadOnlySpan<NewEntry> entries)
    {
        var first = _tree.AddChildren(folder, entries);
        for (var i = entries.Length - 1; i >= 0; i--)
        {
            ref readonly var entry = ref entries[i];
            if ((entry.Flags & EntryFlags.Folder) != 0)
            {
                _folders++;
                // without details, a folder could just as well be a link
                if ((entry.Flags & (EntryFlags.Link | EntryFlags.Unreadable)) == 0)
                    _waiting.Push((first + i, path));
                continue;
            }

            _files++;
            var known = entry.FileId == 0 ? first + i : _seen.GetOrAdd(entry.FileId, first + i);
            if (known == first + i)
                _bytes += entry.Size;
            else
                _hardLinks.Add((known, first + i));
        }
    }

    /// <summary>
    /// Finds files whose names don't agree. After a change, Windows corrects the listing only for the name that was
    /// used for it, so the others can show an old size for years.
    /// </summary>
    /// <remarks>When only one name is inside the scan, nothing in a listing tells that its details are old.</remarks>
    private bool FindUnsure()
    {
        lock (_gate)
        {
            foreach (var (first, other) in _hardLinks)
            {
                if (DetailsOf(first) != DetailsOf(other) && _unsure.TryAdd(first, null))
                    _toReadAgain.Push((first, first));
            }

            // all names, because the second look also corrects the listing, which is compared before a deletion
            foreach (var (first, other) in _hardLinks)
            {
                if (_unsure.ContainsKey(first))
                    _toReadAgain.Push((other, first));
            }

            return _toReadAgain.Count > 0;
        }
    }

    private (long, long, DateTime?) DetailsOf(int file) => (_tree.Size(file), _tree.Allocated(file), _tree.Modified(file));

    private void ReadAgain()
    {
        while (true)
        {
            string folder, name, path;
            int first;
            lock (_gate)
            {
                if (Stopped || !_toReadAgain.TryPop(out var next))
                    return;
                (folder, name, path, first) =
                    (_tree.FullPath(_tree.Parent(next.Name)), _tree.Name(next.Name), _tree.FullPath(next.Name), next.First);
            }

            NewEntry? found = null;
            Exception? error = null;
            try
            {
                found = request.Lister.Read(folder, name, cancel) ?? throw new FileNotFoundException("It was gone when it was read again.");
            }
            catch (Exception ex)
            {
                error = ex;
            }

            lock (_gate)
            {
                if (_closed)
                    return;
                // something else took the name since it was listed, and its details say nothing about this file
                if (found is { } same && _seen.Find(same.FileId) != first)
                    (found, error) = (null, new FileNotFoundException("It was replaced while the scan was running."));
                // names can still disagree, when the file is being changed or is only stored online: the latest date
                // counts, whichever name was read first
                if (found is { } now && (_unsure[first] is not { } known
                    || (now.Modified, now.Size, now.Allocated).CompareTo((known.Modified, known.Size, known.Allocated)) > 0))
                    _unsure[first] = now;
                else if (error is not null && !cancel.IsCancellationRequested)
                    _issues.Add(new ScanIssue(path, ReasonOf(error), error.Message));
            }
        }
    }

    /// <summary>Gives all names of an unsure file the same details, or none when they are still not known.</summary>
    private void SettleDetails()
    {
        foreach (var (first, found) in _unsure)
        {
            _interrupted |= found is null && cancel.IsCancellationRequested;
            _bytes += (found?.Size ?? 0) - _tree.Size(first);
            Settle(first, found);
        }

        foreach (var (first, other) in _hardLinks)
        {
            if (_unsure.TryGetValue(first, out var found))
                Settle(other, found);
        }

        void Settle(int file, NewEntry? found) =>
            _tree.SetDetails(file, found?.Size ?? 0, found?.Allocated ?? 0, found?.Modified ?? 0);
    }

    /// <summary>Counts the name whose path sorts first, because which one a worker saw first is chance.</summary>
    private void SettleHardLinks()
    {
        var counted = new Dictionary<int, int>();
        foreach (var (first, other) in _hardLinks)
        {
            var best = counted.GetValueOrDefault(first, first);
            var (winner, loser) = SortsBefore(other, best) ? (other, best) : (best, other);
            _tree.AddFlags(loser, EntryFlags.HardLinkCopy);
            counted[first] = winner;
        }

        foreach (var index in counted.Values)
            _tree.AddFlags(index, EntryFlags.HardLinked);
    }

    /// <summary>
    /// Compares two full paths by the first part that differs. A scan can have a million hard links, and putting
    /// all those paths together would take longer than a cancel may.
    /// </summary>
    private bool SortsBefore(int a, int b)
    {
        var (fileA, fileB) = (a, b);
        var (partA, partB) = (a, b);
        while (a != b)
        {
            // a parent always has the lower index, so this stops at the folder both are in
            if (a > b)
                (partA, a) = (a, _tree.Parent(a));
            else
                (partB, b) = (b, _tree.Parent(b));
        }

        return string.CompareOrdinal(Part(partA, fileA), Part(partB, fileB)) < 0;

        // "a\x" sorts after "a b", so the separator behind a folder counts too
        string Part(int part, int file) => part == file ? _tree.Name(part) : _tree.Name(part) + _tree.Separator;
    }

    private void WakeAll()
    {
        lock (_gate)
            Monitor.PulseAll(_gate);
    }

    private ScanProgress Snapshot()
    {
        lock (_gate)
            return new ScanProgress(
                _files, _folders, _bytes, _issues.Count(issue => issue.Reason != IssueReason.LeftOut), Volatile.Read(ref _currentFolder), _clock.Elapsed);
    }

    internal static IssueReason ReasonOf(Exception error) => error switch
    {
        UnauthorizedAccessException or SecurityException => IssueReason.AccessDenied,
        FileNotFoundException or DirectoryNotFoundException or DriveNotFoundException => IssueReason.Vanished,
        // sharing violation and lock violation
        IOException { HResult: unchecked((int)0x80070020) or unchecked((int)0x80070021) } => IssueReason.InUse,
        _ => IssueReason.ReadError,
    };
}
