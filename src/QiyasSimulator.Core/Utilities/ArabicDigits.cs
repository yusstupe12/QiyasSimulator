using System.Text;

namespace QiyasSimulator.Core.Utilities;

/// <summary>
/// Centralized Eastern Arabic (Arabic-Indic) numeral conversion utility (0-9 -> ٠-٩)
/// ensuring 100% consistent Arabic digit display across timers, counters, metadata,
/// review grids, diagnostics, and mathematical expressions.
/// </summary>
public static class ArabicDigits
{
    public static string Convert(string? input)
    {
        if (string.IsNullOrEmpty(input))
            return string.Empty;

        var sb = new StringBuilder(input.Length);
        foreach (char c in input)
        {
            sb.Append(c is >= '0' and <= '9' ? (char)('\u0660' + (c - '0')) : c);
        }
        return sb.ToString();
    }

    public static string Format(int value) => Convert(value.ToString());

    public static string Format(long value) => Convert(value.ToString());

    public static string Format(double value, string format = "F1") => Convert(value.ToString(format));

    public static string FormatTimer(TimeSpan remaining)
    {
        if (remaining < TimeSpan.Zero) remaining = TimeSpan.Zero;
        int totalMinutes = (int)Math.Floor(remaining.TotalMinutes);
        return Convert($"{totalMinutes:D2}:{remaining.Seconds:D2}");
    }

    public static string FormatDateTime(DateTime dt)
    {
        return Convert(dt.ToLocalTime().ToString("yyyy/MM/dd  HH:mm"));
    }

    public static string ToAscii(string? input)
    {
        if (string.IsNullOrEmpty(input))
            return string.Empty;

        var sb = new StringBuilder(input.Length);
        foreach (char c in input)
        {
            if (c is >= '\u0660' and <= '\u0669')
                sb.Append((char)('0' + (c - '\u0660')));
            else if (c is >= '\u06F0' and <= '\u06F9')
                sb.Append((char)('0' + (c - '\u06F0')));
            else
                sb.Append(c);
        }
        return sb.ToString();
    }
}
