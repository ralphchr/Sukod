using Sukod.Droid.Shell;

namespace Sukod.Tests.Windows;

public class MountTableTests
{
    /// <summary>Shortened from a real Android 16, with a card and a partition below /mnt as on many phones.</summary>
    private static readonly MountTable Phone = new("""
        35 34 254:5 / / ro,relatime shared:1 - ext4 /dev/block/dm-5 ro
        36 35 0:18 / /dev rw shared:2 - tmpfs tmpfs rw
        38 35 0:20 / /proc rw shared:4 - proc proc rw
        39 35 0:21 / /sys rw shared:5 - sysfs sysfs rw
        41 35 0:22 / /mnt rw shared:7 - tmpfs tmpfs rw
        43 41 0:22 /user /mnt/androidwritable rw shared:15 master:7 - tmpfs tmpfs rw
        44 35 253:49 / /metadata rw shared:8 - ext4 /dev/block/vdd1 rw
        45 35 254:4 / /vendor ro shared:9 - ext4 /dev/block/dm-4 ro
        46 41 259:9 / /mnt/vendor/persist rw - ext4 /dev/block/sda9 rw
        49 35 0:23 / /apex rw - tmpfs tmpfs rw
        50 49 7:48 / /apex/com.android.art@1 ro - ext4 /dev/block/loop6 ro
        51 49 254:53 / /apex/com.android.bt ro - ext4 /dev/block/dm-53 ro
        52 35 7:8 / /image ro - ext4 /dev/block/loop1 ro
        115 35 0:22 /user/0 /storage rw shared:7 - tmpfs tmpfs rw
        117 35 254:55 / /data rw shared:36 - ext4 /dev/block/dm-55 rw
        119 35 0:37 / /data_mirror rw shared:37 - tmpfs tmpfs rw
        121 119 254:55 /user /data_mirror/data_ce/null rw shared:36 - ext4 /dev/block/dm-55 rw
        234 117 254:55 /data /data/user/0 rw shared:36 - ext4 /dev/block/dm-55 rw
        97 115 0:78 / /storage/emulated rw shared:27 - fuse /dev/fuse rw
        98 41 0:78 / /mnt/user/0/emulated rw shared:27 - fuse /dev/fuse rw
        99 41 254:55 /media /mnt/pass_through/0/emulated rw shared:36 - ext4 /dev/block/dm-55 rw
        100 41 179:1 / /mnt/media_rw/1234-ABCD rw - vfat /dev/block/vold/public:179,1 rw
        101 41 179:1 / /mnt/pass_through/0/1234-ABCD rw - vfat /dev/block/vold/public:179,1 rw
        102 115 0:80 / /storage/1234-ABCD rw - fuse /dev/fuse rw
        103 117 0:90 / /data/with\040space rw - tmpfs tmpfs rw

        """);

    [Fact]
    public void Every_partition_is_scanned_once() => Assert.Equal(
        ["/", "/data", "/metadata", "/mnt/vendor/persist", "/vendor"], Phone.Scanned.Order(StringComparer.Ordinal));

    [Theory]
    [InlineData("/", "proc", "made up by the system (proc)")]
    [InlineData("/", "sys", "made up by the system (sysfs)")]
    [InlineData("/", "dev", "in memory")]
    [InlineData("/", "apex", "files that are counted already")]
    [InlineData("/", "image", "a file that is counted already")]
    [InlineData("/", "storage", "in memory")]
    [InlineData("/", "data_mirror", "in memory")]
    [InlineData("/data/user", "0", "counted in another folder")]
    [InlineData("/data", "with space", "in memory")]
    // a partition is mounted below /mnt, so the scan goes through there, but only to that partition
    [InlineData("/mnt", "pass_through", "in memory")]
    [InlineData("/mnt", "media_rw", "in memory")]
    [InlineData("/mnt", "androidwritable", "in memory")]
    [InlineData("/mnt", "a file", "in memory")]
    [InlineData("/mnt/vendor", "other", "in memory")]
    public void What_is_no_storage_or_counted_elsewhere_is_left_out(string folder, string name, string reason) =>
        Assert.Contains(reason, Phone.WhySkipped(folder, name));

    [Theory]
    [InlineData("/", "data")]
    [InlineData("/", "vendor")]
    [InlineData("/", "system")]
    [InlineData("/", "mnt")]
    [InlineData("/mnt", "vendor")]
    [InlineData("/mnt/vendor", "persist")]
    [InlineData("/mnt/vendor/persist", "file")]
    [InlineData("/data", "media")]
    [InlineData("/data", "data")]
    [InlineData("/data", "user")]
    [InlineData("/data/user", "10")]
    // a scan can also start in a place that a scan of the whole device leaves out
    [InlineData("/data/user/0", "app")]
    [InlineData("/mnt/pass_through/0/emulated", "0")]
    public void Everything_else_is_scanned(string folder, string name) => Assert.Null(Phone.WhySkipped(folder, name));

    [Theory]
    [InlineData("/data/user", true)]
    [InlineData("/data/media/0", false)]
    [InlineData("/dat", false)]
    public void Only_folders_around_mounts_need_a_closer_look(string folder, bool expected) =>
        Assert.Equal(expected, Phone.HasMountsIn(folder));

    [Fact]
    public void A_card_is_never_reached_through_its_second_mount()
    {
        Assert.DoesNotContain(Phone.Scanned, path => path.Contains("1234-ABCD"));
        Assert.Contains("on its own", Phone.WhySkipped("/mnt/pass_through/0", "1234-ABCD"));
    }

    [Fact]
    public void Two_folders_of_one_partition_are_both_scanned_unless_one_contains_the_other()
    {
        var table = new MountTable("""
            1 0 8:1 / / rw - ext4 a rw
            2 1 8:2 /a /one rw - ext4 b rw
            3 1 8:2 /b /two rw - ext4 b rw
            4 1 8:2 /a/inside /three rw - ext4 b rw
            5 1 8:2 /a /again rw - ext4 b rw
            """);
        Assert.Equal(["/", "/one", "/two"], table.Scanned.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_table_that_cannot_be_read_stops_the_scan() =>
        Assert.Throws<IOException>(() => new MountTable("cat: /proc/self/mountinfo: Permission denied"));
}
