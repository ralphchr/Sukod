namespace Sukod.Droid.Shell;

internal static class RootCommand
{
    /// <summary>
    /// What su runs: first the files that loop devices show, which MountTable needs, and then the listing program in the
    /// view of the system's first process. The su command can also start in the app's own view, in which Android hides
    /// the folders of other apps.
    /// </summary>
    public static string For(string program) =>
        "grep -sH '' /sys/block/loop*/loop/backing_file; ls -d /sys/block/dm-*/slaves/loop* 2>/dev/null\n"
        + $"p='{program.Replace("'", @"'\''")}'\n"
        // without "--" nsenter takes the -c of the shell for one of its own options and refuses to start
        + "nsenter -t 1 -m -- true 2>/dev/null && exec nsenter -t 1 -m -- /system/bin/sh -c \"$p\"\n"
        + "exec /system/bin/sh -c \"$p\"";
}
