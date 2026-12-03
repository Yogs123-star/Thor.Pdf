// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

namespace Thor.Pdf.Fonts;

/// <summary>
/// Metrics of the 14 standard fonts, derived from the Adobe Core 14 AFM files (see THIRD_PARTY_NOTICES.md).
/// Used when a font dictionary has no <c>/Widths</c>, as allowed for these fonts before PDF 1.5.
/// The data is compiled into raw data by Thor.Pdf.Generators: lookups are binary searches, with no loading step.
/// </summary>
internal sealed class StandardFontMetrics
{
    private const int EncodingSize = 256;

    private static readonly StandardFontMetrics?[] Instances = new StandardFontMetrics?[StandardFontData.FontCount];
    private static readonly string?[] GlyphNames = new string?[StandardFontData.GlyphNameCount];

    private readonly int _font;
    private IReadOnlyList<string?>? _builtInEncoding;

    private StandardFontMetrics(int font) => _font = font;

    public string Name => StandardFontData.FontName(_font);

    /// <summary>Ascender in glyph units (thousandths of the font size).</summary>
    public double Ascender => StandardFontData.Ascenders[_font];

    /// <summary>Descender in glyph units, usually negative.</summary>
    public double Descender => StandardFontData.Descenders[_font];

    /// <summary>Glyph names of the font's built-in encoding: StandardEncoding for the Latin fonts.</summary>
    public IReadOnlyList<string?> BuiltInEncoding
    {
        get
        {
            var encoding = Volatile.Read(ref _builtInEncoding);
            if (encoding is null)
            {
                encoding = ReadBuiltInEncoding();
                encoding = Interlocked.CompareExchange(ref _builtInEncoding, encoding, null) ?? encoding;
            }

            return encoding;
        }
    }

    public bool IsSymbolic => Name is "Symbol" or "ZapfDingbats";

    public double? GetWidth(string? glyphName, string? unicode)
    {
        if (glyphName is not null)
        {
            var first = StandardFontData.FontGlyphStart[_font];
            var ids = StandardFontData.GlyphNameIds[first..StandardFontData.FontGlyphStart[_font + 1]];
            var index = CompiledNameTable.IndexOf(StandardFontData.GlyphNames, StandardFontData.GlyphNameOffsets, ids, glyphName);
            if (index >= 0)
            {
                return StandardFontData.GlyphWidths[first + index];
            }
        }

        if (unicode is { Length: 1 })
        {
            var start = StandardFontData.FontUnicodeStart[_font];
            var keys = StandardFontData.UnicodeKeys[start..StandardFontData.FontUnicodeStart[_font + 1]];
            var index = keys.BinarySearch((ushort)unicode[0]);
            if (index >= 0)
            {
                return StandardFontData.UnicodeWidths[start + index];
            }
        }

        return null;
    }

    /// <summary>Finds the metrics for a font name, mapping common aliases such as Arial or TimesNewRoman.</summary>
    public static StandardFontMetrics? Find(string? baseFont)
    {
        var canonical = Canonicalize(baseFont);
        for (var font = 0; canonical is not null && font < StandardFontData.FontCount; font++)
        {
            if (string.Equals(StandardFontData.FontName(font), canonical, StringComparison.Ordinal))
            {
                return Volatile.Read(ref Instances[font])
                    ?? Interlocked.CompareExchange(ref Instances[font], new StandardFontMetrics(font), null)
                    ?? Instances[font];
            }
        }

        return null;
    }

    internal static string? Canonicalize(string? baseFont)
    {
        if (string.IsNullOrEmpty(baseFont))
        {
            return null;
        }

        var name = FontNames.StripSubsetPrefix(baseFont).ToLowerInvariant();
        var bold = name.Contains("bold", StringComparison.Ordinal) || name.Contains("black", StringComparison.Ordinal)
            || name.Contains("heavy", StringComparison.Ordinal);
        var italic = name.Contains("italic", StringComparison.Ordinal) || name.Contains("oblique", StringComparison.Ordinal);
        if (name.Contains("courier", StringComparison.Ordinal))
        {
            return "Courier" + Style(bold, italic, "Oblique", string.Empty);
        }

        if (name.Contains("helvetica", StringComparison.Ordinal) || name.Contains("arial", StringComparison.Ordinal))
        {
            return "Helvetica" + Style(bold, italic, "Oblique", string.Empty);
        }

        if (name.Contains("times", StringComparison.Ordinal))
        {
            return "Times" + Style(bold, italic, "Italic", "-Roman");
        }

        if (name.Contains("dingbats", StringComparison.Ordinal))
        {
            return "ZapfDingbats";
        }

        return name.StartsWith("symbol", StringComparison.Ordinal) ? "Symbol" : null;
    }

    private static string Style(bool bold, bool italic, string italicWord, string regular) => (bold, italic) switch
    {
        (true, true) => "-Bold" + italicWord,
        (true, false) => "-Bold",
        (false, true) => "-" + italicWord,
        _ => regular,
    };

    /// <summary>Builds the shared, read-only list of glyph names by code; callers cannot change the cached copy.</summary>
    private System.Collections.ObjectModel.ReadOnlyCollection<string?> ReadBuiltInEncoding()
    {
        var encoding = new string?[EncodingSize];
        var ids = StandardFontData.BuiltInEncoding.Slice(_font * EncodingSize, EncodingSize);
        for (var code = 0; code < EncodingSize; code++)
        {
            encoding[code] = ids[code] == 0 ? null : GlyphName(ids[code] - 1);
        }

        return Array.AsReadOnly(encoding);
    }

    private static string GlyphName(int id)
    {
        var cached = Volatile.Read(ref GlyphNames[id]);
        if (cached is not null)
        {
            return cached;
        }

        var name = CompiledNameTable.GetName(StandardFontData.GlyphNames, StandardFontData.GlyphNameOffsets, id);
        return Interlocked.CompareExchange(ref GlyphNames[id], name, null) ?? name;
    }
}

/// <summary>Helpers for font names.</summary>
internal static class FontNames
{
    /// <summary>Removes the six-letter subset tag of embedded subsets, as in <c>ABCDEF+Calibri</c>.</summary>
    public static string StripSubsetPrefix(string name) =>
        name.Length > 7 && name[6] == '+' && !name.AsSpan(0, 6).ContainsAnyExceptInRange('A', 'Z') ? name[7..] : name;
}
