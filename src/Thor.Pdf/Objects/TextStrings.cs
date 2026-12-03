// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Text;

namespace Thor.Pdf.Objects;

/// <summary>Decoding of PDF text strings (ISO 32000-1, 7.9.2.2).</summary>
internal static class TextStrings
{
    public static string Decode(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            return ReplaceLoneSurrogates(Encoding.BigEndianUnicode.GetString(bytes[2..]));
        }

        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            return Encoding.UTF8.GetString(bytes[3..]);
        }

        var chars = new char[bytes.Length];
        for (var i = 0; i < bytes.Length; i++)
        {
            chars[i] = PdfDocEncoding.ToChar(bytes[i]);
        }

        return new string(chars);
    }

    /// <summary>Replaces UTF-16 surrogates that are not part of a pair with U+FFFD, so that later Unicode processing cannot fail.</summary>
    public static string ReplaceLoneSurrogates(string text)
    {
        if (!text.AsSpan().ContainsAnyInRange('\uD800', '\uDFFF'))
        {
            return text;
        }

        var chars = text.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            if (char.IsHighSurrogate(chars[i]) && i + 1 < chars.Length && char.IsLowSurrogate(chars[i + 1]))
            {
                i++;
            }
            else if (char.IsSurrogate(chars[i]))
            {
                chars[i] = '\uFFFD';
            }
        }

        return new string(chars);
    }
}

/// <summary>PDFDocEncoding (ISO 32000-1, Annex D.2): Latin-1 except for a few ranges.</summary>
internal static class PdfDocEncoding
{
    private static readonly char[] Range18 = ['\u02D8', '\u02C7', '\u02C6', '\u02D9', '\u02DD', '\u02DB', '\u02DA', '\u02DC'];

    private static readonly char[] Range80 =
    [
        '\u2022', '\u2020', '\u2021', '\u2026', '\u2014', '\u2013', '\u0192', '\u2044',
        '\u2039', '\u203A', '\u2212', '\u2030', '\u201E', '\u201C', '\u201D', '\u2018',
        '\u2019', '\u201A', '\u2122', '\uFB01', '\uFB02', '\u0141', '\u0152', '\u0160',
        '\u0178', '\u017D', '\u0131', '\u0142', '\u0153', '\u0161', '\u017E', '\uFFFD',
    ];

    public static char ToChar(byte b) => b switch
    {
        >= 0x18 and <= 0x1F => Range18[b - 0x18],
        >= 0x80 and <= 0x9F => Range80[b - 0x80],
        0xA0 => '\u20AC',
        _ => (char)b,
    };
}
