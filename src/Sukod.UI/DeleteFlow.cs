using Sukod.Core;
using Sukod.UI.Pages;

namespace Sukod.UI;

/// <summary>
/// Asks before anything is deleted, deletes, and reports what really happened. The only way to delete in the app, and
/// only one at a time.
/// </summary>
public static class DeleteFlow
{
    public static Task RunAsync(
        Shell shell, OpenScan scan, IReadOnlyCollection<int> selected, IReadOnlyList<DuplicateGroup>? duplicates = null)
    {
        if (selected.Count == 0)
            return Task.CompletedTask;
        var areFiles = !selected.Any(scan.Tree.IsFolder);
        var work = new Work($"Checking {Texts.Marked(selected.Count, areFiles)}", "Stop");
        return shell.RunAsync(work, () => RunAsync(shell, scan, selected, areFiles, duplicates, work),
            "The deletion stopped because of an error. Scan again to see what is left.");
    }

    private static async Task RunAsync(
        Shell shell, OpenScan scan, IReadOnlyCollection<int> selected, bool areFiles, IReadOnlyList<DuplicateGroup>? duplicates, Work work)
    {
        // finding out what can be recycled can take seconds and can't be interrupted, so after a stop it is left behind
        var (plan, question, permanentQuestion) = await Task.Run(() =>
        {
            var plan = Deletion.Plan(scan.Tree, selected, shell.Platform, duplicates);
            return (plan, Question(scan, plan, areFiles, shell.Platform.SyncedFolders), PermanentQuestion(scan.Tree, plan, areFiles));
        }).WaitAsync(work.Token);

        work.Text = "Waiting for your answer";
        if (!await shell.AskAsync(question) || (plan.PermanentItems.Count > 0 && !await shell.AskAsync(permanentQuestion)))
            return;

        work.Text = $"Deleting {Texts.Marked(plan.Items.Count, areFiles)}";
        try
        {
            var report = await Deletion.ExecuteAsync(
                scan.Tree, plan, shell.Platform, shell.Platform.CreateLister(shell.Start.GrantedLike(scan.Result.Mode)),
                plan.PermanentItems.Count > 0, duplicates, work.Token);
            shell.Notice = Result(shell, scan.Tree, report, areFiles);
        }
        finally
        {
            // also after an error, because something can be gone by then
            scan.ReportChange();
        }
    }

    private static Dialog Question(OpenScan scan, DeletionPlan plan, bool areFiles, IReadOnlyList<string> syncedFolders)
    {
        var tree = scan.Tree;
        var permanent = plan.PermanentItems.ToHashSet();
        // where everything goes to the same place, the text above says it once for all
        var forGood = permanent.Count < plan.Items.Count ? "\nDeleted for good" : "";
        var items = plan.PermanentItems.Select(item => Path(item) + forGood)
            .Concat(plan.Items.Where(item => !permanent.Contains(item)).Select(Path))
            .Concat(plan.Blocked.Select(item => $"{Path(item.Index)}\nStays. {Texts.Block(item.Reason)}")).ToList();
        if (plan.Items.Count == 0)
            return new Dialog("Nothing here can be deleted", "", null) { Items = items };

        var target = permanent.Count == 0 ? "Goes to the Recycle Bin."
            : permanent.Count == plan.Items.Count ? IsAndroid(tree) ? "This is deleted for good." : "This can't go to the Recycle Bin and is deleted for good."
            : $"To the Recycle Bin: {Texts.Marked(plan.Items.Count - permanent.Count, areFiles)}. Deleted for good: {Texts.Marked(permanent.Count, areFiles)}.";
        var notes = new List<string>();
        if (plan.FilesWithOtherNames > 0)
            notes.Add($"{Texts.Files(plan.FilesWithOtherNames)}, {ByteSize.Format(plan.SizeWithOtherNames)}, may have another name and {(plan.FilesWithOtherNames == 1 ? "is not in this size. Without one, it is gone too." : "are not in this size. Any without one are gone too.")}");
        if (plan.HiddenOrSystemFiles > 0)
            notes.Add($"Hidden or system files: {Texts.Number(plan.HiddenOrSystemFiles)}. Apps may stop working without them.");
        if (plan.CloudOnlyFiles > 0)
            notes.Add($"Files stored online only: {Texts.Number(plan.CloudOnlyFiles)}, {ByteSize.Format(plan.CloudOnlySize)}. Deleting them here also removes them online.");
        if (TouchesSyncedFolder(tree, plan.Items, syncedFolders))
            notes.Add("Part of this is in a synced folder. Deleting it here also removes it online.");
        if (scan.SavedAt is not null)
            notes.Add("This is a saved scan. Files that changed since then are left alone.");
        if (plan.Blocked.Count > 0)
            notes.Add($"Left alone because they can't be deleted: {Texts.Number(plan.Blocked.Count)}.");

        var size = Texts.Size(plan.TotalSize, plan.Items.Any(scan.IsIncomplete));
        return new Dialog(
            plan.FileCount > 0 ? $"Delete {Texts.Files(plan.FileCount)}?" : $"Delete {Texts.Items(plan.Items.Count)}?",
            $"{(plan.Items.Count == 1 ? Texts.Name(tree.Name(plan.Items[0])) : Texts.Marked(plan.Items.Count, areFiles))}, {size}. {target}",
            "Delete")
        {
            Notes = notes, Items = items,
        };

        string Path(int index) => Texts.Name(tree.FullPath(index));
    }

    private static Dialog PermanentQuestion(FileTree tree, DeletionPlan plan, bool areFiles) => new(
        "Delete for good?", PermanentText(plan, areFiles, IsAndroid(tree)), "Delete for good")
    {
        IsDangerous = true, Items = plan.PermanentItems.Select(item => Texts.Name(tree.FullPath(item))).ToList(),
    };

    // only scans of this device can delete, and Windows never has this one
    private static bool IsAndroid(FileTree tree) => tree.Separator == '/';

    public static string PermanentText(DeletionPlan plan, bool areFiles, bool isAndroid) => isAndroid
        ? $"Android has no Recycle Bin. {(plan.FileCount > 0 ? Texts.Files(plan.FileCount) : Texts.Items(plan.Items.Count))} will be gone at once, and Sukod can't bring anything back. Make sure you have a copy of what you still need."
        : $"{Texts.Marked(plan.PermanentItems.Count, areFiles)} will be gone at once, and Sukod can't bring anything back.";

    /// <summary>True when an item is in a synced folder or has one inside.</summary>
    public static bool TouchesSyncedFolder(FileTree tree, IReadOnlyList<int> items, IReadOnlyList<string> syncedFolders)
    {
        var compare = tree.Separator == '\\' ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return syncedFolders.Count > 0 && items.Select(tree.FullPath)
            .Any(path => syncedFolders.Any(folder => IsInside(path, folder) || IsInside(folder, path)));

        // whole names only: X:\Sync2 is not in X:\Sync
        bool IsInside(string path, string folder) =>
            $"{path.TrimEnd(tree.Separator)}{tree.Separator}".StartsWith($"{folder.TrimEnd(tree.Separator)}{tree.Separator}", compare);
    }

    /// <summary>What really happened, in a few short sentences.</summary>
    public static string Summary(FileTree tree, DeletionReport report, bool areFiles)
    {
        // an item can be gone and still be listed as failed, when recycling it went wrong
        var gone = report.Deleted.Select(tree.FullPath).ToHashSet();
        var notRecycled = report.Failed.Count(issue => gone.Contains(issue.Path));
        var stillThere = report.Failed.Count - notRecycled;

        var parts = new List<string>();
        if (report.Cancelled)
            parts.Add("Stopped.");
        parts.Add($"{Texts.Marked(report.Deleted.Count - notRecycled, areFiles)} deleted.");
        if (report.FreedSize > 0)
            parts.Add($"{ByteSize.Format(report.FreedSize)} freed.");
        if (report.RecycledSize > 0)
            parts.Add($"{ByteSize.Format(report.RecycledSize)} moved to the Recycle Bin. Empty it to free the space.");
        if (notRecycled > 0)
            parts.Add($"{(IsAndroid(tree) ? "Also gone" : "Gone, but not in the Recycle Bin")}: {Texts.Marked(notRecycled, areFiles)}.");
        if (stillThere > 0)
            parts.Add($"{Texts.Marked(stillThere, areFiles)} couldn't be deleted.");
        return string.Join(" ", parts);
    }

    private static Notice Result(Shell shell, FileTree tree, DeletionReport report, bool areFiles)
    {
        var text = Summary(tree, report, areFiles);
        return report.Failed.Count == 0 ? new Notice(text) { IsDone = !report.Cancelled } : new Notice(text, "Show", () =>
        {
            shell.Notice = null;
            shell.Open(new IssuesPage(shell, "Problems while deleting", text,
                report.Failed.Select(issue => new IssueRow(issue.Path, issue.Detail)).ToList()));
        });
    }
}
