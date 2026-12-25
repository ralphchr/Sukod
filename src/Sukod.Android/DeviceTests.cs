#if DEBUG
using System.Diagnostics;
using Android.App;
using Android.OS;
using Android.Runtime;
using Sukod.Core;

namespace Sukod.Droid;

/// <summary>Checks that need a real Android system. Debug builds only; tools/test-android.sh runs them.</summary>
[Instrumentation(Name = "io.github.ralphchr.sukod.DeviceTests")]
public class DeviceTests(nint reference, JniHandleOwnership transfer) : Instrumentation(reference, transfer)
{
    private string _folder = "";

    public override void OnCreate(Bundle? arguments)
    {
        base.OnCreate(arguments);
        _folder = arguments?.GetString("folder") ?? "";
        Start();
    }

    public override void OnStart()
    {
        base.OnStart();
        var results = new Bundle();
        try
        {
            results.PutString("walk", Walk(new AndroidLister(), _folder));
            results.PutString("passed", "yes");
        }
        catch (Exception e)
        {
            results.PutString("passed", "no");
            results.PutString("error", e.ToString());
        }

        Finish(Result.Ok, results);
    }

    /// <summary>Totals that can be compared with find and du.</summary>
    private static string Walk(IFileLister lister, string root)
    {
        long files = 0, folders = 0, links = 0, hidden = 0, size = 0, allocated = 0, failed = 0;
        var issues = new List<ScanIssue>();
        var pending = new Stack<string>([root]);
        var watch = Stopwatch.StartNew();
        while (pending.TryPop(out var folder))
        {
            var entries = new List<NewEntry>();
            try
            {
                lister.List(folder, entries, issues, CancellationToken.None);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                failed++;
            }

            foreach (var entry in entries)
            {
                if ((entry.Flags & EntryFlags.Hidden) != 0)
                    hidden++;
                if ((entry.Flags & EntryFlags.Link) != 0)
                {
                    links++;
                    continue;
                }

                if ((entry.Flags & EntryFlags.Folder) != 0)
                {
                    folders++;
                    pending.Push($"{folder.TrimEnd('/')}/{entry.Name}");
                    continue;
                }

                files++;
                size += entry.Size;
                allocated += entry.Allocated;
            }
        }

        return $"files={files} folders={folders} links={links} hidden={hidden} size={size} allocated={allocated} "
            + $"failed={failed} blocked={issues.Count(i => i.Reason == IssueReason.BlockedBySystem)} "
            + $"otherissues={issues.Count(i => i.Reason != IssueReason.BlockedBySystem)} ms={watch.ElapsedMilliseconds}";
    }
}
#endif
