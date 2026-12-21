// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Buffers.Binary;
using System.Text;

namespace Thor.Pdf.Fonts;

/// <summary>
/// Reads which character each glyph of an embedded TrueType or OpenType font draws, from its Unicode 'cmap' subtable
/// (OpenType specification, 'cmap' formats 4 and 12, and 'maxp' for the glyph count). Fonts without a ToUnicode CMap
/// use it. Out-of-range reads give zero, so a cut or lying font gives fewer characters, never an exception.
/// </summary>
internal static class TrueTypeCmap
{
    /// <summary>Most code points read from one font: overlapping groups of a hostile font cannot loop longer.</summary>
    private const int MaxCodePoints = 0x110000;

    /// <summary>
    /// The character each glyph id draws, or null when the font has no Unicode cmap in format 4 or 12. When several
    /// code points draw the same glyph, the lowest printable one wins, since subtables are sorted by code point.
    /// </summary>
    public static string?[]? ReadGlyphCharacters(ReadOnlySpan<byte> font)
    {
        var cmap = FindTable(font, "cmap"u8);
        var subtable = UnicodeSubtable(cmap);
        if (subtable.IsEmpty)
        {
            return null;
        }

        var maxp = FindTable(font, "maxp"u8);
        var glyphs = new string?[maxp.Length >= 6 ? U16(maxp, 4) : 0x10000];
        Read(subtable, glyphs.Length, (c, g) => Map(glyphs, c, g));
        return glyphs;
    }

    /// <summary>
    /// The glyph id each code point draws in the font's best Unicode subtable, empty without one. Glyph 0 and ids from
    /// <paramref name="glyphCount"/> on are left out; the first mapping of a code point wins.
    /// </summary>
    public static Dictionary<int, int> ReadCharacterGlyphs(ReadOnlySpan<byte> font, int glyphCount)
    {
        var characters = new Dictionary<int, int>();
        var subtable = UnicodeSubtable(FindTable(font, "cmap"u8));
        if (!subtable.IsEmpty)
        {
            Read(subtable, glyphCount, (c, g) =>
            {
                if (g > 0 && g < glyphCount)
                {
                    characters.TryAdd(c, g);
                }
            });
        }

        return characters;
    }

    /// <summary>
    /// The code points the best Unicode subtable of the <c>cmap</c> table <paramref name="cmap"/> maps to a glyph other
    /// than 0, as ascending ranges: first and last of each laid end to end. Empty without such a subtable; a code point
    /// out of order (a hostile font) is left out.
    /// </summary>
    public static int[] ReadRanges(ReadOnlySpan<byte> cmap)
    {
        var ranges = new List<int>();
        var subtable = UnicodeSubtable(cmap);
        if (!subtable.IsEmpty)
        {
            Read(subtable, 0x10000, (c, g) =>
            {
                if (g == 0 || (ranges.Count > 0 && c <= ranges[^1]))
                {
                    return;
                }

                if (ranges.Count > 0 && ranges[^1] == c - 1)
                {
                    ranges[^1] = c;
                }
                else
                {
                    ranges.Add(c);
                    ranges.Add(c);
                }
            });
        }

        return [.. ranges];
    }

    private static void Read(ReadOnlySpan<byte> subtable, int glyphCount, Action<int, int> map)
    {
        var budget = MaxCodePoints;
        if (U16(subtable, 0) == 4)
        {
            ReadFormat4(subtable, map, ref budget);
        }
        else
        {
            ReadFormat12(subtable, glyphCount, map, ref budget);
        }
    }

    private static void ReadFormat4(ReadOnlySpan<byte> table, Action<int, int> map, ref int budget)
    {
        var segX2 = U16(table, 6);
        if (16 + (4 * segX2) > table.Length)
        {
            return; // Cut arrays would read as zero starts and deltas, mapping characters to unrelated glyphs.
        }

        for (var i = 0; i < segX2 / 2; i++)
        {
            var end = Math.Min(U16(table, 14 + (2 * i)), 0xFFFE);
            var start = U16(table, 16 + segX2 + (2 * i));
            var delta = U16(table, 16 + (2 * segX2) + (2 * i));
            var rangeAt = 16 + (3 * segX2) + (2 * i);
            var rangeOffset = U16(table, rangeAt);
            for (var c = start; c <= end; c++)
            {
                if (--budget < 0)
                {
                    return;
                }

                // idRangeOffset counts bytes from its own slot to the glyph of the segment's first character.
                var glyph = rangeOffset == 0 ? c : U16(table, rangeAt + rangeOffset + (2 * (c - start)));
                if (rangeOffset == 0 || glyph != 0)
                {
                    map(c, (glyph + delta) & 0xFFFF);
                }
            }
        }
    }

    private static void ReadFormat12(ReadOnlySpan<byte> table, int glyphCount, Action<int, int> map, ref int budget)
    {
        var groups = U32(table, 12);
        for (var i = 0L; i < groups && 28 + (12 * i) <= table.Length; i++)
        {
            var at = 16 + (int)(12 * i);
            var start = U32(table, at);
            var end = Math.Min(U32(table, at + 4), 0x10FFFF);
            var first = U32(table, at + 8);
            for (var c = start; c <= end && first + (c - start) < glyphCount; c++)
            {
                if (--budget < 0)
                {
                    return;
                }

                map((int)c, (int)(first + (c - start)));
            }
        }
    }

    private static void Map(string?[] glyphs, int codePoint, int glyph)
    {
        // Glyph 0 draws nothing; control characters often share the space glyph and must not stand for it.
        if (glyph > 0 && glyph < glyphs.Length && glyphs[glyph] is null && codePoint >= 0x20 && codePoint is not (>= 0x7F and <= 0x9F)
            && Rune.IsValid(codePoint))
        {
            glyphs[glyph] = char.ConvertFromUtf32(codePoint);
        }
    }

    /// <summary>The best Unicode subtable: full Unicode (3,10) or (0,4/6) first, then the basic plane (3,1) or (0,x).</summary>
    private static ReadOnlySpan<byte> UnicodeSubtable(ReadOnlySpan<byte> cmap)
    {
        var best = ReadOnlySpan<byte>.Empty;
        var bestRank = int.MaxValue;
        for (var i = 0; i < U16(cmap, 2); i++)
        {
            var record = 4 + (8 * i);
            var rank = (U16(cmap, record), U16(cmap, record + 2)) switch
            {
                (3, 10) or (0, 4 or 6) => 0,
                (3, 1) => 1,
                (0, _) => 2,
                _ => int.MaxValue,
            };
            var offset = U32(cmap, record + 4);
            if (rank < bestRank && offset < cmap.Length && U16(cmap, (int)offset) is 4 or 12)
            {
                best = cmap[(int)offset..];
                bestRank = rank;
            }
        }

        return best;
    }

    internal static ReadOnlySpan<byte> FindTable(ReadOnlySpan<byte> font, ReadOnlySpan<byte> tag)
    {
        for (var i = 0; i < U16(font, 4); i++)
        {
            var record = 12 + (16 * i);
            if (record + 16 > font.Length)
            {
                break;
            }

            if (font.Slice(record, 4).SequenceEqual(tag))
            {
                var offset = U32(font, record + 8);
                return offset < font.Length ? font[(int)offset..][..(int)Math.Min(U32(font, record + 12), font.Length - offset)] : [];
            }
        }

        return [];
    }

    internal static int U16(ReadOnlySpan<byte> data, int at) =>
        at >= 0 && at <= data.Length - 2 ? BinaryPrimitives.ReadUInt16BigEndian(data[at..]) : 0;

    internal static long U32(ReadOnlySpan<byte> data, int at) =>
        at >= 0 && at <= data.Length - 4 ? BinaryPrimitives.ReadUInt32BigEndian(data[at..]) : 0;
}
