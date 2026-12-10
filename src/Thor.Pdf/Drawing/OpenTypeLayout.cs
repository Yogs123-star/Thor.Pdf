// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using static Thor.Pdf.Fonts.TrueTypeCmap;

namespace Thor.Pdf.Drawing;

/// <summary>
/// The two OpenType features a line of Latin, Greek or Cyrillic text needs: standard ligatures (GSUB <c>liga</c>,
/// lookup type 4) and pair kerning (GPOS <c>kern</c>, lookup type 2, both formats; or the legacy <c>kern</c> table,
/// format 0). Lookups wrapped in extension lookups are read too.
/// </summary>
// shortcut: the lookups are those of one script (see Lookups), their lookup flags (marks ignored and the like) are not read, and only the first glyph's x advance of a pair is applied. Contextual lookups,
// other features and complex scripts (Indic, Thai…) are not shaped.
internal sealed class OpenTypeLayout
{
    private const int MaxLigatureLength = 16;

    /// <summary>Ligatures by their first glyph: the glyphs that follow it and the glyph that replaces them, in lookup order.</summary>
    private readonly Dictionary<int, List<(int[] Following, int Glyph)>> _ligatures = [];

    /// <summary>
    /// The kerning lookups, each its single pairs merged (the first subtable that has a pair decides it within a lookup)
    /// and its class subtables in order: the lookups' adjustments add up.
    /// </summary>
    private readonly List<(Dictionary<int, int> Pairs, List<PairSubtable> Classes)> _pairs = [];
    private readonly Dictionary<int, int> _legacyKerning = [];

    private OpenTypeLayout()
    {
    }

    /// <summary>Whether the font has standard ligatures.</summary>
    public bool HasLigatures => _ligatures.Count > 0;

    /// <summary>Whether the font kerns pairs of glyphs.</summary>
    public bool HasKerning => _pairs.Count > 0 || _legacyKerning.Count > 0;

    /// <summary>The ligatures and kerning of a font; null when it has neither, or its tables cannot be read.</summary>
    public static OpenTypeLayout? Read(ReadOnlySpan<byte> font)
    {
        var layout = new OpenTypeLayout();
        try
        {
            var gsub = FindTable(font, "GSUB"u8);
            foreach (var lookup in Lookups(gsub, "liga"u8))
            {
                foreach (var (type, subtable) in Subtables(gsub, lookup, extensionType: 7))
                {
                    if (type == 4)
                    {
                        layout.ReadLigatures(gsub, subtable);
                    }
                }
            }

            var gpos = FindTable(font, "GPOS"u8);
            foreach (var lookup in Lookups(gpos, "kern"u8))
            {
                var merged = (Pairs: new Dictionary<int, int>(), Classes: new List<PairSubtable>());
                foreach (var (type, subtable) in Subtables(gpos, lookup, extensionType: 9))
                {
                    if (type == 2 && PairSubtable.Read(gpos, subtable, merged.Pairs) is { } classes)
                    {
                        merged.Classes.Add(classes);
                    }
                }

                if (merged.Pairs.Count > 0 || merged.Classes.Count > 0)
                {
                    layout._pairs.Add(merged);
                }
            }

            if (layout._pairs.Count == 0)
            {
                layout.ReadLegacyKerning(FindTable(font, "kern"u8));
            }
        }
        catch (Exception e) when (e is ArgumentOutOfRangeException or ArgumentException)
        {
            return null; // A table cut short: the font is drawn without its features.
        }

        return layout.HasLigatures || layout.HasKerning ? layout : null;
    }

    /// <summary>Replaces the glyph runs of <paramref name="glyphs"/> that form a ligature by it, their text joined.</summary>
    public void Ligate(List<ShapedGlyph> glyphs)
    {
        for (var i = 0; i < glyphs.Count; i++)
        {
            if (!_ligatures.TryGetValue(glyphs[i].Glyph, out var candidates))
            {
                continue;
            }

            foreach (var (rest, ligature) in candidates)
            {
                var matches = i + rest.Length < glyphs.Count;
                for (var k = 0; matches && k < rest.Length; k++)
                {
                    matches = glyphs[i + 1 + k].Glyph == rest[k];
                }

                if (!matches)
                {
                    continue;
                }

                var last = glyphs[i + rest.Length];
                glyphs[i] = new ShapedGlyph(ligature, glyphs[i].Start, last.Start + last.Length - glyphs[i].Start, 0);
                glyphs.RemoveRange(i + 1, rest.Length);
                break;
            }
        }
    }

    /// <summary>Forms the ligatures of <paramref name="glyphs"/> in place; returns how many glyphs are left.</summary>
    public int Ligate(Span<int> glyphs)
    {
        if (_ligatures.Count == 0)
        {
            return glyphs.Length;
        }

        var count = glyphs.Length;
        for (var i = 0; i < count; i++)
        {
            if (!_ligatures.TryGetValue(glyphs[i], out var candidates))
            {
                continue;
            }

            foreach (var (following, ligature) in candidates)
            {
                if (i + following.Length >= count || !glyphs.Slice(i + 1, following.Length).SequenceEqual(following))
                {
                    continue;
                }

                glyphs[i] = ligature;
                glyphs[(i + 1 + following.Length)..count].CopyTo(glyphs[(i + 1)..]);
                count -= following.Length;
                break;
            }
        }

        return count;
    }

    /// <summary>Sets on each glyph the kerning between it and the next, in font units.</summary>
    public void Kern(List<ShapedGlyph> glyphs)
    {
        for (var i = 0; i + 1 < glyphs.Count; i++)
        {
            var units = Kerning(glyphs[i].Glyph, glyphs[i + 1].Glyph);
            if (units != 0)
            {
                glyphs[i] = glyphs[i] with { Kern = units };
            }
        }
    }

    /// <summary>The kerning between two glyphs, in font units.</summary>
    public int Kerning(int left, int right)
    {
        if (_pairs.Count == 0)
        {
            return _legacyKerning.TryGetValue((left << 16) | right, out var legacy) ? legacy : 0;
        }

        var units = 0;
        var key = (left << 16) | right;
        foreach (var (pairs, classes) in _pairs)
        {
            if (pairs.TryGetValue(key, out var single))
            {
                units += single;
                continue;
            }

            foreach (var subtable in classes)
            {
                if (subtable.Advance(left, right, out var found))
                {
                    units += found;
                    break;
                }
            }
        }

        return units;
    }

    /// <summary>
    /// The lookup indexes of the features tagged <paramref name="tag"/> in the default language system of the Latin
    /// script, else of the default script, else of every script; in lookup order, each once.
    /// </summary>
    // shortcut: one script's lookups, Latin first: fonts repeat their kerning for each script, and scanning them all
    // for every pair made measuring text three times slower. Greek or Cyrillic kerned only in other scripts' lookups is not kerned.
    private static List<int> Lookups(ReadOnlySpan<byte> table, ReadOnlySpan<byte> tag)
    {
        if (table.Length < 10)
        {
            return [];
        }

        var features = U16(table, 6);
        var count = U16(table, features);
        var chosen = FeaturesOf(table, "latn"u8) ?? FeaturesOf(table, "DFLT"u8);
        var lookups = new SortedSet<int>();
        for (var f = 0; f < count; f++)
        {
            var record = features + 2 + (6 * f);
            if (!table.Slice(record, 4).SequenceEqual(tag) || (chosen is not null && !chosen.Contains(f)))
            {
                continue;
            }

            var feature = features + U16(table, record + 4);
            var indexes = U16(table, feature + 2);
            for (var k = 0; k < indexes; k++)
            {
                lookups.Add(U16(table, feature + 4 + (2 * k)));
            }
        }

        return [.. lookups];
    }

    /// <summary>The feature indexes of the default language system of script <paramref name="script"/>; null when the font has none.</summary>
    private static HashSet<int>? FeaturesOf(ReadOnlySpan<byte> table, ReadOnlySpan<byte> script)
    {
        var scripts = U16(table, 4);
        for (var s = 0; s < U16(table, scripts); s++)
        {
            var record = scripts + 2 + (6 * s);
            if (!table.Slice(record, 4).SequenceEqual(script))
            {
                continue;
            }

            var at = scripts + U16(table, record + 4);
            var language = U16(table, at);
            if (language == 0)
            {
                return null;
            }

            var system = at + language;
            var indexes = new HashSet<int>();
            if (U16(table, system + 2) is var required && required != 0xFFFF)
            {
                indexes.Add(required);
            }

            for (var k = 0; k < U16(table, system + 4); k++)
            {
                indexes.Add(U16(table, system + 6 + (2 * k)));
            }

            return indexes;
        }

        return null;
    }

    /// <summary>The subtables of lookup <paramref name="index"/>, each with its type, extension lookups unwrapped.</summary>
    private static List<(int Type, int Offset)> Subtables(ReadOnlySpan<byte> table, int index, int extensionType)
    {
        var list = U16(table, 8);
        if (index >= U16(table, list))
        {
            return [];
        }

        var lookup = list + U16(table, list + 2 + (2 * index));
        var type = U16(table, lookup);
        var count = U16(table, lookup + 4);
        var subtables = new List<(int, int)>();
        for (var s = 0; s < count; s++)
        {
            var subtable = lookup + U16(table, lookup + 6 + (2 * s));
            if (type == extensionType)
            {
                subtables.Add((U16(table, subtable + 2), subtable + (int)Math.Min(U32(table, subtable + 4), table.Length)));
            }
            else
            {
                subtables.Add((type, subtable));
            }
        }

        return subtables;
    }

    private void ReadLigatures(ReadOnlySpan<byte> gsub, int subtable)
    {
        if (U16(gsub, subtable) != 1)
        {
            return;
        }

        var coverage = Coverage(gsub, subtable + U16(gsub, subtable + 2));
        var sets = U16(gsub, subtable + 4);
        for (var s = 0; s < Math.Min(sets, coverage.Count); s++)
        {
            var set = subtable + U16(gsub, subtable + 6 + (2 * s));
            var ligatures = U16(gsub, set);
            for (var l = 0; l < ligatures; l++)
            {
                var ligature = set + U16(gsub, set + 2 + (2 * l));
                var components = U16(gsub, ligature + 2);
                if (components is < 2 or > MaxLigatureLength)
                {
                    continue;
                }

                var rest = new int[components - 1];
                for (var c = 0; c < rest.Length; c++)
                {
                    rest[c] = U16(gsub, ligature + 4 + (2 * c));
                }

                if (!_ligatures.TryGetValue(coverage[s], out var list))
                {
                    _ligatures[coverage[s]] = list = [];
                }

                list.Add((rest, U16(gsub, ligature)));
            }
        }
    }

    private void ReadLegacyKerning(ReadOnlySpan<byte> kern)
    {
        if (kern.Length < 4 || U16(kern, 0) != 0)
        {
            return; // Apple's version 1 tables are not read.
        }

        var at = 4;
        for (var t = 0; t < U16(kern, 2) && at + 14 <= kern.Length; t++)
        {
            var (length, coverage) = (U16(kern, at + 2), U16(kern, at + 4));
            // Format 0, horizontal, kerning values (not minimums), not across the stream.
            if ((coverage >> 8) == 0 && (coverage & 0x7) == 1)
            {
                var pairs = U16(kern, at + 6);
                for (var p = 0; p < pairs && at + 14 + (6 * p) + 6 <= kern.Length; p++)
                {
                    var pair = at + 14 + (6 * p);
                    _legacyKerning.TryAdd((U16(kern, pair) << 16) | U16(kern, pair + 2), (short)U16(kern, pair + 4));
                }
            }

            at += Math.Max(length, 6);
        }
    }

    /// <summary>The glyphs a coverage table lists, in coverage index order.</summary>
    internal static List<int> Coverage(ReadOnlySpan<byte> table, int at)
    {
        var glyphs = new List<int>();
        var count = U16(table, at + 2);
        if (U16(table, at) == 1)
        {
            for (var i = 0; i < count; i++)
            {
                glyphs.Add(U16(table, at + 4 + (2 * i)));
            }
        }
        else
        {
            for (var r = 0; r < count; r++)
            {
                var range = at + 4 + (6 * r);
                for (var glyph = U16(table, range); glyph <= U16(table, range + 2) && glyphs.Count < 65536; glyph++)
                {
                    glyphs.Add(glyph);
                }
            }
        }

        return glyphs;
    }

    /// <summary>A pair adjustment subtable (GPOS lookup type 2): the first glyph's x advance for a pair, when it holds the pair.</summary>
    private sealed class PairSubtable
    {
        // Glyph ids index these arrays: a lookup per pair is an array read, as kerning runs for each pair measured.
        private bool[] _covered = [];
        private int[]? _firstClasses;
        private int[]? _secondClasses;
        private int[] _byClass = [];
        private int _secondCount;

        /// <summary>
        /// Reads a pair subtable: its single pairs (format 1) go into <paramref name="pairs"/>, those already there kept;
        /// a class subtable (format 2) is returned.
        /// </summary>
        public static PairSubtable? Read(ReadOnlySpan<byte> gpos, int at, Dictionary<int, int> pairs)
        {
            var format = U16(gpos, at);
            var (first, second) = (U16(gpos, at + 4), U16(gpos, at + 6));
            if ((first & 0x4) == 0 || format is not (1 or 2))
            {
                return null; // No x advance on the first glyph: nothing read here to apply.
            }

            var advance = 2 * System.Numerics.BitOperations.PopCount((uint)(first & 0x3));
            var (size1, size2) = (2 * System.Numerics.BitOperations.PopCount((uint)first), 2 * System.Numerics.BitOperations.PopCount((uint)second));
            var subtable = new PairSubtable();
            var coverage = Coverage(gpos, at + U16(gpos, at + 2));
            subtable._covered = new bool[coverage.Count == 0 ? 0 : coverage.Max() + 1];
            foreach (var glyph in coverage)
            {
                subtable._covered[glyph] = true;
            }

            if (format == 1)
            {
                var sets = U16(gpos, at + 8);
                for (var s = 0; s < Math.Min(sets, coverage.Count); s++)
                {
                    var set = at + U16(gpos, at + 10 + (2 * s));
                    var count = U16(gpos, set);
                    for (var p = 0; p < count; p++)
                    {
                        var record = set + 2 + (p * (2 + size1 + size2));
                        pairs.TryAdd((coverage[s] << 16) | U16(gpos, record), (short)U16(gpos, record + 2 + advance));
                    }
                }

                return null;
            }
            else
            {
                var (count1, count2) = (U16(gpos, at + 12), U16(gpos, at + 14));
                if ((long)count1 * count2 > 1 << 20)
                {
                    return null; // More classes than a real font has: read as no kerning, not a huge matrix.
                }

                subtable._firstClasses = Classes(gpos, at + U16(gpos, at + 8));
                subtable._secondClasses = Classes(gpos, at + U16(gpos, at + 10));
                subtable._byClass = new int[count1 * count2];
                subtable._secondCount = count2;
                for (var c = 0; c < subtable._byClass.Length; c++)
                {
                    subtable._byClass[c] = (short)U16(gpos, at + 16 + (c * (size1 + size2)) + advance);
                }
            }

            return subtable;
        }

        /// <summary>The first glyph's x advance for the pair, when the subtable covers the first glyph; else false.</summary>
        public bool Advance(int left, int right, out int units)
        {
            units = 0;
            if ((uint)left >= (uint)_covered.Length || !_covered[left])
            {
                return false;
            }

            var c1 = (uint)left < (uint)_firstClasses!.Length ? _firstClasses[left] : 0;
            var c2 = (uint)right < (uint)_secondClasses!.Length ? _secondClasses[right] : 0;
            var at = (c1 * _secondCount) + c2;
            if (c2 >= _secondCount || (uint)at >= (uint)_byClass.Length)
            {
                return false;
            }

            units = _byClass[at];
            return true;
        }

        /// <summary>The class of each glyph a class definition table gives one; 0, the default class, for the others.</summary>
        private static int[] Classes(ReadOnlySpan<byte> table, int at)
        {
            var entries = new List<(int Glyph, int Class)>();
            if (U16(table, at) == 1)
            {
                var (start, count) = (U16(table, at + 2), U16(table, at + 4));
                for (var i = 0; i < count; i++)
                {
                    entries.Add((start + i, U16(table, at + 6 + (2 * i))));
                }
            }
            else
            {
                var ranges = U16(table, at + 2);
                for (var r = 0; r < ranges; r++)
                {
                    var range = at + 4 + (6 * r);
                    for (var glyph = U16(table, range); glyph <= U16(table, range + 2) && entries.Count < 65536; glyph++)
                    {
                        entries.Add((glyph, U16(table, range + 4)));
                    }
                }
            }

            var classes = new int[entries.Count == 0 ? 0 : entries.Max(entry => entry.Glyph) + 1];
            foreach (var (glyph, value) in entries)
            {
                classes[glyph] = value;
            }

            return classes;
        }
    }
}

/// <summary>A glyph drawn for the characters of a text from <paramref name="Start"/>, and the kerning after it, in font units.</summary>
internal readonly record struct ShapedGlyph(int Glyph, int Start, int Length, int Kern);
