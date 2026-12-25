using System.Globalization;

namespace Sukod.Core;

/// <summary>Formats byte counts with 1024-based units, as Windows Explorer does.</summary>
public static class ByteSize
{
    private static readonly string[] Units = ["B", "KB", "MB", "GB", "TB", "PB", "EB"];

    /// <summary>Splits a size so the number and its unit can be styled separately.</summary>
    public static (string Number, string Unit) Split(long bytes)
    {
        double value = bytes;
        var unit = 0;
        // 1023.95 would round up to "1024.0", so step to the next unit first
        while (Math.Abs(value) >= 1023.95 && unit < Units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return (value.ToString(unit == 0 ? "0" : "0.0", CultureInfo.CurrentCulture), Units[unit]);
    }

    public static string Format(long bytes)
    {
        var (number, unit) = Split(bytes);
        return $"{number} {unit}";
    }
}
