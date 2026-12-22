using System.Globalization;
using System.Text.RegularExpressions;

namespace Rewind.Core.Keys;

/// <summary>
/// Turns the forum post's "valid until …" text ("end of February 2027", "February 28, 2027",
/// "2027-02-28") into the last day the MakeMKV beta key works.
/// </summary>
public static partial class BetaKeyExpiry
{
    public static DateOnly? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var t = text.Trim();
        var c = CultureInfo.InvariantCulture;

        if (EndOf().Match(t) is { Success: true } m &&
            DateTime.TryParseExact($"{m.Groups["month"].Value} {m.Groups["year"].Value}", ["MMMM yyyy", "MMM yyyy"], c, DateTimeStyles.None, out var month))
        {
            return new DateOnly(month.Year, month.Month, DateTime.DaysInMonth(month.Year, month.Month));
        }

        string[] formats = ["yyyy-MM-dd", "MMMM d, yyyy", "MMMM d yyyy", "d MMMM yyyy", "MMM d, yyyy", "d MMM yyyy", "MMMM yyyy"];
        var cleaned = Ordinal().Replace(t, "$1");
        if (DateTime.TryParseExact(cleaned, formats, c, DateTimeStyles.AllowWhiteSpaces, out var d))
        {
            // "February 2027" alone means through the end of that month.
            return cleaned.Any(char.IsDigit) && !DayInText().IsMatch(cleaned) && cleaned.Split(' ').Length == 2
                ? new DateOnly(d.Year, d.Month, DateTime.DaysInMonth(d.Year, d.Month))
                : DateOnly.FromDateTime(d);
        }
        return null;
    }

    /// <summary>Whole days left, counting today; negative once expired.</summary>
    public static int DaysLeft(DateOnly expiry, DateOnly today) => expiry.DayNumber - today.DayNumber;

    [GeneratedRegex(@"end of (?<month>[A-Za-z]+),?\s+(?<year>\d{4})", RegexOptions.IgnoreCase)]
    private static partial Regex EndOf();

    [GeneratedRegex(@"(\d+)(st|nd|rd|th)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Ordinal();

    [GeneratedRegex(@"(^|\s)\d{1,2}(,|\s)")]
    private static partial Regex DayInText();
}
