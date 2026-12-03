// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace Thor.Pdf.Fonts;

/// <summary>
/// Maps glyph names to Unicode with the Adobe Glyph List (BSD-3-Clause, see THIRD_PARTY_NOTICES.md)
/// plus the algorithmic forms <c>uniXXXX</c>, <c>uXXXX</c>, suffixes such as <c>a.sc</c> and ligatures such as <c>f_f_i</c>.
/// The lists are compiled into raw data by Thor.Pdf.Generators: nothing is parsed or loaded at runtime.
/// </summary>
internal static class GlyphList
{
    /// <summary>One string per entry, created on first use, so that repeated lookups do not allocate.</summary>
    private static readonly string?[] Values = new string?[GlyphListData.Count];

    private static readonly string?[] DingbatValues = new string?[ZapfDingbatsData.Count];

    /// <summary>
    /// For the ZapfDingbats font only: its names <c>a1</c> to <c>a191</c> through the ITC Zapf Dingbats Glyph List
    /// (BSD-3-Clause), other names such as <c>space</c> through <see cref="ToUnicode"/>. Callers apply it to every font
    /// that <see cref="StandardFontMetrics.Find"/> takes for ZapfDingbats, so to any font whose name holds "dingbats":
    /// such a font that is not Zapf's yet names its glyphs <c>aN</c> would get Zapf's characters, a risk accepted since
    /// those names are Zapf's own convention.
    /// </summary>
    public static string? ZapfDingbatsToUnicode(string? glyphName)
    {
        var index = CompiledNameTable.IndexOf(ZapfDingbatsData.Names, ZapfDingbatsData.NameOffsets, glyphName);
        return index >= 0 ? ValueAt(DingbatValues, ZapfDingbatsData.Values, ZapfDingbatsData.ValueOffsets, index) : ToUnicode(glyphName);
    }

    public static string? ToUnicode(string? glyphName)
    {
        if (string.IsNullOrEmpty(glyphName))
        {
            return null;
        }

        var index = CompiledNameTable.IndexOf(GlyphListData.Names, GlyphListData.NameOffsets, glyphName);
        if (index >= 0)
        {
            return ValueAt(Values, GlyphListData.Values, GlyphListData.ValueOffsets, index);
        }

        var dot = glyphName.IndexOf('.', StringComparison.Ordinal);
        if (dot > 0)
        {
            return ToUnicode(glyphName[..dot]);
        }

        if (glyphName.Contains('_', StringComparison.Ordinal))
        {
            return ComposeLigature(glyphName);
        }

        return ParseUniForm(glyphName) ?? ParseUForm(glyphName);
    }

    private static string ValueAt(string?[] cache, ReadOnlySpan<ushort> values, ReadOnlySpan<ushort> offsets, int index)
    {
        var cached = Volatile.Read(ref cache[index]);
        if (cached is not null)
        {
            return cached;
        }

        var units = values[offsets[index]..offsets[index + 1]];
        var value = new string(MemoryMarshal.Cast<ushort, char>(units));
        return Interlocked.CompareExchange(ref cache[index], value, null) ?? value;
    }

    private static string? ComposeLigature(string glyphName)
    {
        var builder = new StringBuilder();
        foreach (var part in glyphName.Split('_', StringSplitOptions.RemoveEmptyEntries))
        {
            var mapped = ToUnicode(part);
            if (mapped is null)
            {
                return null;
            }

            builder.Append(mapped);
        }

        return builder.Length > 0 ? builder.ToString() : null;
    }

    private static string? ParseUniForm(string glyphName)
    {
        if (!glyphName.StartsWith("uni", StringComparison.Ordinal) || glyphName.Length < 7 || (glyphName.Length - 3) % 4 != 0)
        {
            return null;
        }

        var builder = new StringBuilder();
        for (var i = 3; i < glyphName.Length; i += 4)
        {
            if (!int.TryParse(glyphName.AsSpan(i, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value)
                || value is >= 0xD800 and <= 0xDFFF)
            {
                return null;
            }

            builder.Append((char)value);
        }

        return builder.ToString();
    }

    private static string? ParseUForm(string glyphName)
    {
        if (glyphName.Length is < 5 or > 7 || glyphName[0] != 'u'
            || !int.TryParse(glyphName.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value)
            || value > 0x10FFFF || value is >= 0xD800 and <= 0xDFFF)
        {
            return null;
        }

        return char.ConvertFromUtf32(value);
    }
}
