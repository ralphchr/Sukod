using System.Globalization;
using Sukod.Core;

namespace Sukod.UI;

/// <summary>Turns values into the short texts the interface shows.</summary>
public static class Texts
{
    public static string Number(long value) => value.ToString("N0", CultureInfo.CurrentCulture);

    public static string Files(long count) => count == 1 ? "1 file" : $"{Number(count)} files";

    public static string Folders(long count) => count == 1 ? "1 folder" : $"{Number(count)} folders";

    public static string Items(long count) => count == 1 ? "1 item" : $"{Number(count)} items";

    /// <summary>What was marked has the same word on the button, in the question and in the result.</summary>
    public static string Marked(long count, bool areFiles) => areFiles ? Files(count) : Items(count);

    /// <summary>
    /// A name or path inside a button or sentence. Characters that break the line or turn the reading direction around would
    /// change what the rest of it seems to say. Only for the eye, never to find the file.
    /// </summary>
    public static string Name(string name) => string.Concat(name.Select(letter =>
        char.IsControl(letter) || letter is '\u061C' or '\u200E' or '\u200F' or (>= '\u2028' and <= '\u202E') or (>= '\u2066' and <= '\u2069')
            ? '\uFFFD' : letter));

    /// <summary>Size of a file or folder. When nothing of it is known, a 0 would look like an empty file.</summary>
    public static string Size(long bytes, bool isIncomplete) =>
        !isIncomplete ? ByteSize.Format(bytes) : bytes == 0 ? "unknown size" : $"at least {ByteSize.Format(bytes)}";

    /// <summary>Why a card says "at least".</summary>
    public const string AtLeastHint = "Not everything could be read, so the real sizes can be larger.";

    /// <summary>In place of numbers that are not there yet.</summary>
    public const string Loading = "Adding up the files";

    public static string LoadFailed(Exception e) => $"The files couldn't be added up. {e.Message}";

    /// <summary>Share of a whole. Small shares are never shown as 0 so they don't look empty.</summary>
    public static string Percent(double share) => share switch
    {
        <= 0 => "0%",
        < 0.001 => "< 0.1%",
        _ => (share * 100).ToString(share < 0.0995 ? "0.0" : "0", CultureInfo.CurrentCulture) + "%",
    };

    public static double Share(long part, long whole) => whole <= 0 ? 0 : Math.Clamp((double)part / whole, 0, 1);

    public static string Time(TimeSpan time) =>
        time.TotalHours >= 1 ? time.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture)
        : time.ToString(@"m\:ss", CultureInfo.InvariantCulture);

    public static string Day(DateTime utc) => utc.ToLocalTime().ToString("d", CultureInfo.CurrentCulture);

    public static string Date(DateTimeOffset time) => time.LocalDateTime.ToString("g", CultureInfo.CurrentCulture);

    /// <summary>The system's own text is only added where ours doesn't already say the same.</summary>
    public static string Reason(ScanIssue issue) => issue.Reason switch
    {
        IssueReason.AccessDenied => "Access denied",
        IssueReason.InUse => "In use by another program",
        IssueReason.Vanished => "Gone before it could be read",
        IssueReason.BlockedBySystem => "Kept private by Android",
        IssueReason.LeftOut => $"Left out on purpose. {issue.Detail}",
        _ => $"Read error. {issue.Detail}",
    };

    public static string Block(DeletionBlock reason) => reason switch
    {
        DeletionBlock.ScanRoot => "This is the whole scanned place.",
        DeletionBlock.SystemFolder => "The system needs it, or something inside it.",
        DeletionBlock.BootFile => "Needed to start this device.",
        DeletionBlock.MemoryFile => "Used by the system as memory.",
        DeletionBlock.ViewOnly => "This access can only look at it.",
        DeletionBlock.UnknownContent => "Not everything inside could be read, so nobody knows what would be lost.",
        DeletionBlock.LastCopy => "It is the last copy.",
        DeletionBlock.NetworkPath => "It is on a network drive.",
        _ => "",
    };

    public static string Mode(AccessMode mode) => mode switch
    {
        AccessMode.Standard => "Standard access",
        AccessMode.Full => "Full access",
        AccessMode.Shizuku => "Shizuku access",
        _ => "Root access",
    };
}
