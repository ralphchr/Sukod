using System.Text.RegularExpressions;
using Sukod.Droid.Shell;

namespace Sukod.Tests.Windows;

public partial class RootCommandTests
{
    [Fact]
    public void Nsenter_never_reads_the_options_of_the_shell_it_starts()
    {
        var command = RootCommand.For("list 'it'");

        Assert.Contains("nsenter -t 1 -m -- /system/bin/sh -c \"$p\"", command);
        Assert.Equal(Nsenter().Count(command), NsenterWithEnd().Count(command));
        Assert.Contains(@"p='list '\''it'\'''" + "\n", command);
    }

    /// <summary>In another view Android can hide the folders of other apps, and the scan would look complete.</summary>
    [Theory]
    [InlineData("mnt:[1]", "mnt:[1]", true)]
    [InlineData("mnt:[2]", "mnt:[1]", false)]
    [InlineData("", "", false)]
    public async Task Without_nsenter_only_the_view_of_the_first_process_will_do(string own, string first, bool starts)
    {
        var script = $$"""
            nsenter() { return 1; }
            readlink() { case $1 in /proc/1/*) r='{{first}}';; *) r='{{own}}';; esac; [ -n "$r" ] && echo "$r"; }

            """ + RootCommand.For("echo started").Replace("/system/bin/sh", "sh");

        var (_, output) = await GitShell.RunAsync(["-c", script.ReplaceLineEndings("\n")]);

        Assert.Equal(starts, output.Contains("started"));
        Assert.Equal(!starts, output.EndsWith("/hidden\0"));
    }

    [GeneratedRegex(@"\bnsenter ")]
    private static partial Regex Nsenter();

    [GeneratedRegex(@"\bnsenter (-t 1|-m| )+-- ")]
    private static partial Regex NsenterWithEnd();
}
