using Sukod.Core;
using Sukod.UI.Pages;

namespace Sukod.UI;

/// <summary>Asks before anything is deleted, deletes, and reports what really happened. The only way to delete in the app.</summary>
public static class DeleteFlow
{
    public static async Task RunAsync(
        Shell shell, OpenScan scan, IReadOnlyCollection<int> selected, IReadOnlyList<DuplicateGroup>? duplicates = null)
    {
        var tree = scan.Tree;
        var (plan, onlineOnly) = await Task.Run(() =>
        {
            var plan = Deletion.Plan(tree, selected, shell.Platform, duplicates);
            return (plan, plan.Items.Sum(item => OnlineOnlyFiles(tree, item)));
        });

        var blocked = plan.Blocked.Select(item => $"{tree.FullPath(item.Index)}\n{Texts.Block(item.Reason)}").ToList();
        if (plan.Items.Count == 0)
        {
            await shell.AskAsync(new Dialog("Nothing here can be deleted", "", null) { Items = blocked });
            return;
        }

        if (!await shell.AskAsync(Question(scan, plan, onlineOnly, blocked))
            || (plan.PermanentItems.Count > 0 && !await shell.AskAsync(PermanentQuestion(plan))))
            return;

        using var cancel = new CancellationTokenSource();
        shell.Notice = new Notice($"Deleting {Texts.Items(plan.Items.Count)}", "Stop", cancel.Cancel);
        var report = await Deletion.ExecuteAsync(
            tree, plan, shell.Platform, shell.Platform.CreateLister(shell.Start.GrantedLike(scan.Result.Mode)),
            plan.PermanentItems.Count > 0, duplicates, cancel.Token);
        shell.Notice = Result(shell, tree, report);
        if (report.Deleted.Count > 0)
            scan.ReportChange();
    }

    private static Dialog Question(OpenScan scan, DeletionPlan plan, int onlineOnly, IReadOnlyList<string> blocked)
    {
        var tree = scan.Tree;
        var names = plan.Items.Count == 1 ? tree.Name(plan.Items[0]) : Texts.Items(plan.Items.Count);
        var target = plan.PermanentItems.Count == 0 ? "Goes to the Recycle Bin."
            : plan.PermanentItems.Count == plan.Items.Count ? "This can't go to the Recycle Bin."
            : $"{Texts.Items(plan.PermanentItems.Count)} can't go to the Recycle Bin.";

        var notes = new List<string>();
        if (plan.HiddenOrSystemFiles > 0)
            notes.Add($"Hidden or system files: {Texts.Number(plan.HiddenOrSystemFiles)}. Apps may stop working without them.");
        if (onlineOnly > 0)
            notes.Add($"Files stored online only: {Texts.Number(onlineOnly)}. Deleting them here also removes them online.");
        if (scan.SavedAt is not null)
            notes.Add("This is a saved scan. Files that changed since then are left alone.");
        if (blocked.Count > 0)
            notes.Add($"Left alone because they can't be deleted: {Texts.Number(blocked.Count)}.");

        return new Dialog(
            plan.FileCount > 0 ? $"Delete {Texts.Files(plan.FileCount)}?" : $"Delete {Texts.Items(plan.Items.Count)}?",
            $"{names}, {ByteSize.Format(plan.TotalSize)} in total. {target}", "Delete")
        {
            Notes = notes, Items = blocked,
        };
    }

    private static Dialog PermanentQuestion(DeletionPlan plan) => new(
        "Delete for good?",
        OperatingSystem.IsAndroid()
            ? $"Android has no Recycle Bin. {Texts.Files(plan.FileCount)} will be gone at once, and Sukod can't bring anything back. Make sure you have a copy of what you still need."
            : $"{Texts.Items(plan.PermanentItems.Count)} will be gone at once, and Sukod can't bring anything back.",
        "Delete for good")
    {
        IsDangerous = true,
    };

    /// <summary>What really happened, in a few short sentences.</summary>
    public static string Summary(FileTree tree, DeletionReport report)
    {
        // an item can be gone and still be listed as failed, when recycling it went wrong
        var gone = report.Deleted.Select(tree.FullPath).ToHashSet();
        var notRecycled = report.Failed.Count(issue => gone.Contains(issue.Path));
        var stillThere = report.Failed.Count - notRecycled;

        var parts = new List<string>();
        if (report.Cancelled)
            parts.Add("Stopped.");
        parts.Add($"{Texts.Items(report.Deleted.Count)} deleted.");
        if (report.FreedSize > 0)
            parts.Add($"{ByteSize.Format(report.FreedSize)} freed.");
        if (report.RecycledSize > 0)
            parts.Add($"{ByteSize.Format(report.RecycledSize)} moved to the Recycle Bin. Empty it to free the space.");
        if (notRecycled > 0)
            parts.Add($"{Texts.Items(notRecycled)} gone without reaching the Recycle Bin.");
        if (stillThere > 0)
            parts.Add($"{Texts.Items(stillThere)} couldn't be deleted.");
        return string.Join(" ", parts);
    }

    private static Notice Result(Shell shell, FileTree tree, DeletionReport report)
    {
        var text = Summary(tree, report);
        return report.Failed.Count == 0 ? new Notice(text) : new Notice(text, "Show", () =>
        {
            shell.Notice = null;
            shell.Open(new IssuesPage(shell, "Problems while deleting", text,
                report.Failed.Select(issue => new IssueRow(issue.Path, issue.Detail)).ToList()));
        });
    }

    private static int OnlineOnlyFiles(FileTree tree, int item) => tree.IsFolder(item)
        ? tree.Descendants(item).Count(inside => tree.Has(inside, EntryFlags.CloudOnly) && !tree.IsFolder(inside))
        : tree.Has(item, EntryFlags.CloudOnly) ? 1 : 0;
}
