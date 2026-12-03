// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Buffers.Text;
using System.IO.Compression;
using System.Text;

namespace Thor.Pdf.Fonts;

/// <summary>
/// The predefined CMaps of ISO 32000-1, 9.7.5.2, from Adobe's cmap-resources (BSD-3-Clause, see THIRD_PARTY_NOTICES.md),
/// each parsed on first use and kept for the process; and, for the four Adobe orderings, the character of each CID.
/// </summary>
internal static class PredefinedCMaps
{
    /// <summary>The orderings of the data, those of ISO 32000-1, 9.7.5.2, in ordinal order.</summary>
    private static readonly string[] Orderings = ["CNS1", "GB1", "Japan1", "Korea1"];

    // Indexed by the data, never by names a file gives: a file naming millions of CMaps cannot grow them.
    private static readonly CMap?[] Loaded = new CMap?[PredefinedCMapData.Count];
    private static readonly string?[]?[] CidCharacters = new string?[]?[Orderings.Length];

    /// <summary>
    /// The CMap of that name, parsed on first use; null for names outside the data, Identity-H and Identity-V
    /// among them, whose codes are their CIDs.
    /// </summary>
    public static CMap? Get(string name)
    {
        var index = CompiledNameTable.IndexOf(PredefinedCMapData.Names, PredefinedCMapData.NameOffsets, name);
        return index < 0 ? null : At(index);
    }

    /// <summary>When threads race, every one returns the CMap stored first.</summary>
    private static CMap At(int index) =>
        Volatile.Read(ref Loaded[index]) ?? Interlocked.CompareExchange(ref Loaded[index], Load(index), null) ?? Loaded[index]!;

    /// <summary>
    /// The character of each CID of an Adobe ordering (Japan1, GB1, CNS1, Korea1), drawn from all its CMaps:
    /// half-width, vertical and supplementary CIDs each appear in only some of them. Null for other orderings.
    /// </summary>
    public static string?[]? CidToUnicode(string ordering)
    {
        var index = Array.BinarySearch(Orderings, ordering, StringComparer.Ordinal);
        return index < 0 ? null : Volatile.Read(ref CidCharacters[index]) ?? Interlocked.CompareExchange(ref CidCharacters[index], BuildCidCharacters(ordering), null) ?? CidCharacters[index];
    }

    private static CMap Load(int index)
    {
        var encoded = PredefinedCMapData.Data[PredefinedCMapData.DataOffsets[index]..PredefinedCMapData.DataOffsets[index + 1]];
        var compressed = new byte[Base64.GetMaxDecodedFromUtf8Length(encoded.Length)];
        Base64.DecodeFromUtf8(encoded, compressed, out _, out var length);
        using var inflater = new DeflateStream(new MemoryStream(compressed, 0, length), CompressionMode.Decompress);
        using var text = new MemoryStream();
        inflater.CopyTo(text);
        return CMapParser.Parse(text.ToArray(), Get);
    }

    /// <summary>
    /// From the Unicode CMaps of the ordering first; then, for CIDs none of them reaches (half-width Latin copies of
    /// ASCII), from the one-byte codes 0x20 to 0x7E of its other CMaps, which are ASCII.
    /// </summary>
    private static string?[] BuildCidCharacters(string ordering)
    {
        var best = new Dictionary<int, int>();
        var ascii = new Dictionary<int, int>();
        for (var i = 0; i < PredefinedCMapData.Count; i++)
        {
            if (Text(PredefinedCMapData.Orderings, PredefinedCMapData.OrderingOffsets, i) != ordering)
            {
                continue;
            }

            // Own mappings only: the base of a CMap with usecmap is one of the CMaps visited anyway.
            var cmap = At(i);
            var unicode = Text(PredefinedCMapData.Names, PredefinedCMapData.NameOffsets, i).StartsWith("Uni", StringComparison.Ordinal);
            foreach (var (code, cid) in cmap.CidChars)
            {
                Map(unicode, best, ascii, cid, code);
            }

            foreach (var range in cmap.CidRanges)
            {
                for (var offset = 0; offset <= range.High - range.Low; offset++)
                {
                    Map(unicode, best, ascii, range.FirstCid + offset, range.Low + offset);
                }
            }
        }

        foreach (var (cid, code) in ascii)
        {
            best.TryAdd(cid, code);
        }

        var characters = new string?[best.Count == 0 ? 0 : best.Keys.Max() + 1];
        foreach (var (cid, codePoint) in best)
        {
            characters[cid] = char.ConvertFromUtf32(codePoint);
        }

        return characters;
    }

    private static void Map(bool unicode, Dictionary<int, int> best, Dictionary<int, int> ascii, int cid, int code)
    {
        if (unicode)
        {
            Consider(best, cid, code);
        }
        else if (code is >= 0x20 and <= 0x7E)
        {
            ascii.TryAdd(cid, code);
        }
    }

    private static string Text(ReadOnlySpan<byte> names, ReadOnlySpan<ushort> offsets, int index) =>
        Encoding.ASCII.GetString(names[offsets[index]..offsets[index + 1]]);

    /// <summary>
    /// Keeps, for a CID, the code point that best names it, given a UTF-16 code of a Unicode CMap: one unit, or a
    /// surrogate pair in four bytes. The data has no other code, which the tests check by building every table.
    /// </summary>
    private static void Consider(Dictionary<int, int> best, int cid, int code)
    {
        var high = (uint)code >> 16;
        var codePoint = high == 0 ? code : char.ConvertToUtf32((char)high, (char)(code & 0xFFFF));
        if (!best.TryGetValue(cid, out var current) || (Rank(codePoint), codePoint).CompareTo((Rank(current), current)) < 0)
        {
            best[cid] = codePoint;
        }
    }

    /// <summary>
    /// 2 for private use, which means nothing outside the font; 1 for code points that stand in for another: radicals,
    /// compatibility ideographs, vertical and compatibility forms; 0 otherwise. Among equals, the smallest code point wins.
    /// </summary>
    // shortcut: a few CIDs still get a secondary character (Japan1 CID 98 gets U+02BB, not U+2018); use Adobe's own CID-to-Unicode files if one matters.
    private static int Rank(int codePoint) => codePoint switch
    {
        >= 0xE000 and <= 0xF8FF or >= 0xF0000 => 2,
        >= 0x2E80 and <= 0x2FDF => 1,
        >= 0xF900 and <= 0xFAFF or >= 0x2F800 and <= 0x2FA1F => 1,
        >= 0xFE10 and <= 0xFE1F or >= 0xFE30 and <= 0xFE4F => 1,
        _ => 0,
    };
}
