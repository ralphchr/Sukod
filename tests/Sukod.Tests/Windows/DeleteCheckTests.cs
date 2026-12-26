using Sukod.Core;
using Sukod.Droid.Shell;

namespace Sukod.Tests.Windows;

public class DeleteCheckTests
{
    private static readonly NewEntry File = new("a", 5, 4096, 1000, EntryFlags.None, 7);
    private static readonly NewEntry Renumbered = File with { FileId = 8 };

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_unchanged_file_needs_one_look(bool onCard) => Assert.True(IsUnchanged(File, onCard, File));

    [Fact]
    public void Another_number_means_another_file_except_on_cards()
    {
        Assert.False(IsUnchanged(File, onCard: false, Renumbered));
        Assert.True(IsUnchanged(File, onCard: true, Renumbered, Renumbered));
    }

    [Fact]
    public void A_second_difference_on_a_card_is_a_change()
    {
        Assert.False(IsUnchanged(File, onCard: true, Renumbered, File with { FileId = 9 }));
        Assert.False(IsUnchanged(File, onCard: true, Renumbered, Renumbered with { Size = 6 }));
        Assert.False(IsUnchanged(File, onCard: true, Renumbered, Renumbered with { Modified = 1001 }));
    }

    [Fact]
    public void Another_size_date_or_kind_is_a_change_at_once()
    {
        foreach (var number in (UInt128[])[7, 8])
        {
            Assert.False(IsUnchanged(File, onCard: true, File with { Size = 6, FileId = number }));
            Assert.False(IsUnchanged(File, onCard: true, File with { Modified = 1001, FileId = number }));
            Assert.False(IsUnchanged(File, onCard: true, File with { Flags = EntryFlags.Link, FileId = number }));
            Assert.False(IsUnchanged(File, onCard: true, File with { Flags = EntryFlags.Folder, FileId = number }));
        }
    }

    /// <summary>Fails when more looks are taken than given here.</summary>
    private static bool IsUnchanged(NewEntry expected, bool onCard, params NewEntry[] looks)
    {
        var next = 0;
        var result = DeleteCheck.IsUnchanged(expected, () => looks[next++], onCard);
        Assert.Equal(looks.Length, next);
        return result;
    }
}
