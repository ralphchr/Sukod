using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Sukod.Core;

namespace Sukod.Droid.Shell;

/// <summary>
/// Lists folders through Shizuku or root where the app itself has no access. Everything found that way is view only:
/// the app can't delete it and never reads what is in the files.
/// </summary>
internal sealed partial class ShellLister : IFileLister
{
    // shortcut: starts two processes per folder, about 5 ms on the emulator. A helper program of our own would be faster.
    private readonly ConcurrentBag<(ShellSession Session, MountTable Mounts)> _idle = [];
    private readonly Func<ShellSession> _open;
    private readonly IFileLister? _own;
    private readonly TimeSpan _keep;
    private readonly Timer _closing;
    private volatile string? _stuck;

    /// <param name="open">Starts another copy of the listing program. May take a while and throws when access is gone.</param>
    /// <param name="own">Lists what the app can reach itself, or null when it can't see all files in shared storage.</param>
    /// <param name="keep">How long programs stay ready after the last folder. Nothing tells a lister that a scan is over.</param>
    public ShellLister(Func<ShellSession> open, IFileLister? own, TimeSpan? keep = null)
    {
        (_open, _own, _keep) = (open, own, keep ?? TimeSpan.FromSeconds(5));
        _closing = new Timer(_ =>
        {
            while (_idle.TryTake(out var shell))
                shell.Session.Dispose();
        });
    }

    public bool ReportsSizeOnDisk => true;

    public void List(string folder, List<NewEntry> entries, List<ScanIssue> issues, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if (!folder.StartsWith('/') || folder.Contains('\0'))
            throw new ArgumentException("This is not a full path.", nameof(folder));
        if (IsOwn(folder))
        {
            _own!.List(folder, entries, issues, cancel);
            return;
        }

        if (!_idle.TryTake(out var shell))
            shell = Start(cancel);
        var first = entries.Count;
        string errors;
        try
        {
            errors = shell.Session.List(folder, entries, cancel);
        }
        catch
        {
            // the rest of the answer would be taken for the next one
            shell.Session.Dispose();
            throw;
        }
        finally
        {
            // entries are kept after an error as well
            LeaveOut(shell.Mounts, folder, CollectionsMarshal.AsSpan(entries)[first..], issues);
        }

        _idle.Add(shell);
        _closing.Change(_keep, Timeout.InfiniteTimeSpan);
        if (errors.Length == 0)
            return;
        var failure = Failure(errors);
        if (!AboutEntry().IsMatch(errors))
            throw failure;
        issues.Add(new ScanIssue(
            folder,
            failure is UnauthorizedAccessException ? IssueReason.AccessDenied
            : failure is DirectoryNotFoundException ? IssueReason.Vanished
            : IssueReason.ReadError,
            errors));
    }

    private (ShellSession, MountTable) Start(CancellationToken cancel)
    {
        // or each of the other folders would wait as long
        if (_stuck is { } reason)
            throw new TimeoutException(reason);
        var session = _open();
        try
        {
            return (session, new MountTable(session.ReadMounts(cancel)));
        }
        catch (Exception e)
        {
            session.Dispose();
            if (e is TimeoutException)
                _stuck = e.Message;
            throw;
        }
    }

    private static void LeaveOut(MountTable mounts, string folder, Span<NewEntry> entries, List<ScanIssue> issues)
    {
        // shared storage is made of mounts itself, and a scan of the whole device never gets there
        if (SharedStorage.Contains(folder) || !mounts.HasMountsIn(folder))
            return;
        foreach (ref var entry in entries)
        {
            if (mounts.WhySkipped(folder, entry.Name) is not { } reason)
                continue;
            entry = entry with { Size = 0, Allocated = 0, Flags = entry.Flags | EntryFlags.Link };
            issues.Add(new ScanIssue($"{folder.TrimEnd('/')}/{entry.Name}", IssueReason.LeftOut, reason));
        }
    }

    public NewEntry? Read(string folder, string name, CancellationToken cancel)
    {
        if (IsOwn(folder))
            return _own!.Read(folder, name, cancel);
        var entries = new List<NewEntry>();
        var issues = new List<ScanIssue>();
        List(folder, entries, issues, cancel);
        if (issues.Find(issue => issue.Path == folder) is { } problem)
            throw new IOException(problem.Detail);
        var index = entries.FindIndex(entry => entry.Name == name);
        return index < 0 ? null : entries[index];
    }

    public Stream OpenRead(string path) =>
        IsOwn(path) ? _own!.OpenRead(path)
        // not UnauthorizedAccessException, because the list would then only say "Access denied"
        : throw new IOException("With this access Sukod looks at names and sizes, but never into files.");

    private bool IsOwn(string path) => _own is not null && SharedStorage.Contains(path) && !SharedStorage.IsInPrivate(path);

    private static Exception Failure(string errors)
    {
        var text = errors.TrimEnd();
        return text.EndsWith("Permission denied") || text.EndsWith("Operation not permitted") ? new UnauthorizedAccessException(text)
            : text.EndsWith("No such file or directory") ? new DirectoryNotFoundException(text)
            : new IOException(text);
    }

    /// <summary>Errors about the folder itself name it as "." or come from the shell.</summary>
    [GeneratedRegex(@"^(find|stat): '?\./")]
    private static partial Regex AboutEntry();
}
