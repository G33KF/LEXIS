using System.Globalization;

namespace AleappReader.Core;

/// <summary>The size and extension filters of the Gallery and Documents (Task 105): a range of sizes, typed or filled by a
/// ready range, and the extensions the files shown have.</summary>
public static class FileFilters
{
    /// <summary>Units of 1024 (1 KB = 1024 bytes), as Windows Explorer counts them.</summary>
    public static readonly string[] Units = ["B", "KB", "MB", "GB"];

    /// <summary>Ready ranges: each fills From, To and the unit, which stay editable.</summary>
    public static readonly IReadOnlyList<(string Label, string From, string To, string Unit)> Presets =
    [
        ("< 100 KB", "", "100", "KB"),
        ("100 KB – 1 MB", "100", "1024", "KB"),
        ("1 – 10 MB", "1", "10", "MB"),
        ("10 – 100 MB", "10", "100", "MB"),
        ("> 100 MB", "100", "", "MB"),
    ];

    /// <summary>The bytes of <paramref name="text"/> in <paramref name="unit"/> ("1,5" or "1.5"); null when empty, not a
    /// number or negative (<see cref="IsValid"/> tells the two apart).</summary>
    public static long? Bytes(string? text, string unit)
    {
        var t = (text ?? "").Trim().Replace(',', '.');
        if (t == "" || !double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || v < 0 || double.IsInfinity(v)) return null;
        var i = Math.Max(0, Array.IndexOf(Units, unit));
        return (long)Math.Min(long.MaxValue, Math.Round(v * Math.Pow(1024, i)));
    }

    /// <summary>Empty, or a number not below zero.</summary>
    public static bool IsValid(string? text) => string.IsNullOrWhiteSpace(text) || Bytes(text, "B") is not null;

    /// <summary>Both ends included; an end left empty is open. A size not known (-1) is never in a range that is set.</summary>
    public static bool InRange(long size, long? from, long? to) =>
        from is null && to is null || size >= 0 && (from is null || size >= from) && (to is null || size <= to);

    /// <summary>The extension of a file name, lower case and without the dot; "" when it has none.</summary>
    public static string ExtensionOf(string? name) => Path.GetExtension(name ?? "").TrimStart('.').ToLowerInvariant();
}
