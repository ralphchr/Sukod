using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security;

namespace Sukod.Core;

/// <summary>One running scan. Everything the workers share is guarded by the gate.</summary>
internal sealed class ScanRun(ScanRequest request, IProgress<ScanProgress>? progress, CancellationToken cancel)
{
    private static readonly TimeSpan ReportEvery = TimeSpan.FromMilliseconds(100);

    /// <summary>Lets workers hand over what they already read, while still returning well within a second.</summary>
    private static readonly TimeSpan CancelGrace = TimeSpan.FromMilliseconds(300);

    private readonly object _gate = new();
    private readonly FileTree _tree = new(request.Root);
    private readonly List<ScanIssue> _issues = [];
    private readonly FileIdMap _seen = new();
    private readonly List<(int First, int Other)> _hardLinks = [];
    // last in, first out: finishing one branch before the next keeps this short
    private readonly Stack<(int Folder, string ParentPath)> _waiting = new();
    private readonly HashSet<int> _busy = [];
    private readonly TaskCompletionSource _finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private int _workers = Math.Clamp(Environment.ProcessorCount, 2, 8);
    private long _files, _folders, _bytes;
    private string _currentFolder = request.Root;
    private Exception? _failure;
    private bool _interrupted;
    private bool _closed;

    private bool Stopped => _closed || _failure is not null || cancel.IsCancellationRequested;

    public async Task<ScanResult> RunAsync()
    {
        var startedAt = DateTimeOffset.Now;
        _waiting.Push((FileTree.Root, ""));
        for (var i = _workers; i > 0; i--)
            new Thread(Work) { IsBackground = true, Name = "Scan" }.Start();

        using (cancel.Register(WakeAll))
        {
            while (!_finished.Task.IsCompleted && !cancel.IsCancellationRequested)
            {
                await Task.WhenAny(_finished.Task, Task.Delay(ReportEvery, cancel)).ConfigureAwait(false);
                progress?.Report(Snapshot());
            }

            // a worker can be stuck in a slow system call, so don't wait for all of them
            await Task.WhenAny(_finished.Task, Task.Delay(CancelGrace, CancellationToken.None)).ConfigureAwait(false);
        }

        lock (_gate)
        {
            _closed = true;
            if (_failure is not null)
                throw _failure;
            foreach (var folder in _waiting.Select(next => next.Folder).Concat(_busy))
            {
                _interrupted = true;
                _tree.AddFlags(folder, EntryFlags.Unreadable);
            }
        }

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

    private void Work()
    {
        var entries = new List<NewEntry>();
        var issues = new List<ScanIssue>();
        try
        {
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
        catch (Exception ex)
        {
            lock (_gate)
                _failure ??= ex;
            WakeAll();
        }
        finally
        {
            if (Interlocked.Decrement(ref _workers) == 0)
                _finished.SetResult();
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
                if ((entry.Flags & EntryFlags.Link) == 0)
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

    /// <summary>Counts the name whose path sorts first, because which one a worker saw first is chance.</summary>
    private void SettleHardLinks()
    {
        var counted = new Dictionary<int, (int Index, string Path)>();
        foreach (var (first, other) in _hardLinks)
        {
            if (!counted.TryGetValue(first, out var best))
                best = (first, _tree.FullPath(first));
            var next = (Index: other, Path: _tree.FullPath(other));
            if (string.CompareOrdinal(next.Path, best.Path) < 0)
                (best, next) = (next, best);
            _tree.AddFlags(next.Index, EntryFlags.HardLinkCopy);
            counted[first] = best;
        }

        foreach (var (index, _) in counted.Values)
            _tree.AddFlags(index, EntryFlags.HardLinked);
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
                _files, _folders, _bytes, _issues.Count, Volatile.Read(ref _currentFolder), _clock.Elapsed);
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
