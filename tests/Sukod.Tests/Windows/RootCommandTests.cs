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

    [GeneratedRegex(@"\bnsenter ")]
    private static partial Regex Nsenter();

    [GeneratedRegex(@"\bnsenter (-t 1|-m| )+-- ")]
    private static partial Regex NsenterWithEnd();
}
