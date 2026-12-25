using System.Globalization;
using Sukod.Core;

namespace Sukod.Tests;

public class ByteSizeTests
{
    [Theory]
    [InlineData(0, "0 B")]
    [InlineData(1023, "1023 B")]
    [InlineData(1024, "1.0 KB")]
    [InlineData(1536, "1.5 KB")]
    [InlineData(1024 * 1024 - 1, "1.0 MB")]
    [InlineData(-2048, "-2.0 KB")]
    [InlineData(long.MaxValue, "8.0 EB")]
    public void Formats_with_the_right_unit(long bytes, string expected)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        Assert.Equal(expected, ByteSize.Format(bytes));
    }
}
