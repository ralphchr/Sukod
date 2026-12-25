using System.Text;
using Sukod.Droid.Shell;

namespace Sukod.Tests.Windows;

public class UnixNameTests
{
    [Fact]
    public void Valid_names_are_plain_text()
    {
        const string name = ".nomedia\n é 日本語 📁";
        Assert.Equal(name, UnixName.Decode(Encoding.UTF8.GetBytes(name)));
        Assert.Equal(Encoding.UTF8.GetBytes(name), UnixName.Encode(name));
    }

    [Theory]
    [InlineData(new byte[] { 0xFF })]
    [InlineData(new byte[] { (byte)'a', 0xC3, (byte)'b', 0x80, 0xE2, 0x82 })]
    [InlineData(new byte[] { 0xED, 0xB2, 0x80, 0xF0, 0x9F })]
    public void Invalid_bytes_survive_the_way_there_and_back(byte[] name) =>
        Assert.Equal(name, UnixName.Encode(UnixName.Decode(name)));
}
