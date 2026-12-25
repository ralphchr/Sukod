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
    private readonly FileIdSet _seen = new();
    // last in, first out: finishing one branch before the next keeps this short
    private readonly Stack<int> _waiting = new();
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
        _waiting.Push(FileTree.Root);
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
            foreach (var folder in _waiting.Concat(_busy))
            {
                _interrupted = true;
                _tree.AddFlags(folder, EntryFlags.Unreadable);
            }
        }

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
        };
    }

    private void Work()
    {
        var entries = new List<NewEntry>();
        var issues = new List<ScanIssue>();
        try
        {
            while (TryTake(out var folder))
            {
                var path = _tree.FullPath(folder);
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

    private bool TryTake(out int folder)
    {
        lock (_gate)
        {
            while (_waiting.Count == 0 && _busy.Count > 0 && !Stopped)
                Monitor.Wait(_gate);
            folder = 0;
            return !Stopped && _waiting.TryPop(out folder) && _busy.Add(folder);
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
            Add(folder, CollectionsMarshal.AsSpan(entries));
            Monitor.PulseAll(_gate);
        }
    }

    private void Add(int folder, Span<NewEntry> entries)
    {
        foreach (ref var entry in entries)
        {
            if ((entry.Flags & EntryFlags.Folder) != 0)
            {
                _folders++;
                continue;
            }

            _files++;
            if (entry.FileId != 0 && !_seen.Add(entry.FileId))
                entry = entry with { Flags = entry.Flags | EntryFlags.HardLinkCopy };
            else
                _bytes += entry.Size;
        }

        var first = _tree.AddChildren(folder, entries);
        for (var i = entries.Length - 1; i >= 0; i--)
        {
            if ((entries[i].Flags & (EntryFlags.Folder | EntryFlags.Link)) == EntryFlags.Folder)
                _waiting.Push(first + i);
        }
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
