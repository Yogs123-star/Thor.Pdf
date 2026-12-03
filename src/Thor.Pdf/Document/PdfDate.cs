// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;

namespace Thor.Pdf.Document;

/// <summary>Dates as PDF writes them in strings (ISO 32000-1, 7.9.4): <c>D:YYYYMMDDHHmmSSOHH'mm'</c>.</summary>
internal static class PdfDate
{
    /// <summary>
    /// Reads a PDF date. Every part after the year may be missing, as may the <c>D:</c> prefix and the apostrophes; a date
    /// without an offset is taken as UTC. Returns null when the text is no date.
    /// </summary>
    public static DateTimeOffset? Parse(string text)
    {
        var s = text.AsSpan().Trim();
        if (s.StartsWith("D:", StringComparison.Ordinal))
        {
            s = s[2..];
        }

        var position = 0;
        if (!TryDigits(s, ref position, 4, out var year))
        {
            return null;
        }

        var month = Optional(s, ref position, 1);
        var day = Optional(s, ref position, 1);
        var hour = Optional(s, ref position, 0);
        var minute = Optional(s, ref position, 0);
        var second = Optional(s, ref position, 0);
        var offset = TimeSpan.Zero;
        if (position < s.Length && s[position] == 'Z')
        {
            // Some writers follow Z with 00'00': it says nothing more.
            position++;
            while (position < s.Length && (char.IsAsciiDigit(s[position]) || s[position] == '\''))
            {
                position++;
            }
        }
        else if (position < s.Length && s[position] is '+' or '-')
        {
            var sign = s[position++] == '-' ? -1 : 1;
            if (!TryDigits(s, ref position, 2, out var offsetHours))
            {
                return null;
            }

            if (position < s.Length && s[position] is '\'' or ':')
            {
                position++;
            }

            var offsetMinutes = Optional(s, ref position, 0);
            if (position < s.Length && s[position] == '\'')
            {
                position++;
            }

            if (offsetHours > 14 || offsetMinutes > 59)
            {
                return null;
            }

            offset = sign * new TimeSpan(offsetHours, offsetMinutes, 0);
        }

        // Anything left (an ISO 8601 date read up to its first dash, say) makes the whole text no PDF date.
        if (position != s.Length || year < 1 || month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month)
            || hour > 23 || minute > 59 || second > 59)
        {
            return null;
        }

        var local = new DateTime(year, month, day, hour, minute, second, DateTimeKind.Unspecified);
        var utc = local.Ticks - offset.Ticks;
        return utc < DateTime.MinValue.Ticks || utc > DateTime.MaxValue.Ticks ? null : new DateTimeOffset(local, offset);
    }

    /// <summary>Writes <paramref name="date"/> as a PDF date, to the second, in its own offset.</summary>
    public static string Format(DateTimeOffset date)
    {
        var text = date.ToString("'D:'yyyyMMddHHmmss", CultureInfo.InvariantCulture);
        if (date.Offset == TimeSpan.Zero)
        {
            return text + "Z";
        }

        var offset = date.Offset.Duration();
        return string.Create(CultureInfo.InvariantCulture, $"{text}{(date.Offset < TimeSpan.Zero ? '-' : '+')}{offset.Hours:D2}'{offset.Minutes:D2}'");
    }

    /// <summary>Reads <paramref name="count"/> digits at <paramref name="position"/>.</summary>
    private static bool TryDigits(ReadOnlySpan<char> s, ref int position, int count, out int value)
    {
        value = 0;
        if (position + count > s.Length)
        {
            return false;
        }

        for (var i = 0; i < count; i++)
        {
            if (!char.IsAsciiDigit(s[position + i]))
            {
                return false;
            }

            value = (value * 10) + (s[position + i] - '0');
        }

        position += count;
        return true;
    }

    /// <summary>Two digits when they are there, else <paramref name="fallback"/>.</summary>
    private static int Optional(ReadOnlySpan<char> s, ref int position, int fallback) =>
        TryDigits(s, ref position, 2, out var value) ? value : fallback;
}
