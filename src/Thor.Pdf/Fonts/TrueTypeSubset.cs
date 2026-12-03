// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Buffers.Binary;
using static Thor.Pdf.Fonts.TrueTypeCmap;

namespace Thor.Pdf.Fonts;

/// <summary>
/// Writes a subset of a TrueType font for embedding as <c>FontFile2</c> (ISO 32000-1, 9.9; OpenType specification,
/// 'glyf', 'loca', 'hmtx' and font file layout). The glyphs kept are numbered again in their order, so that 'loca' and
/// 'hmtx' only hold them; the PDF maps its CIDs, the original glyph ids, to the new ones with a <c>CIDToGIDMap</c>.
/// Only the tables a PDF reader needs are kept (head, hhea, maxp, hmtx, loca, glyf, cvt, fpgm, prep). Out-of-range
/// offsets of a lying font give empty glyphs, never an exception.
/// </summary>
internal static class TrueTypeSubset
{
    private static readonly string[] Kept = ["cvt ", "fpgm", "glyf", "head", "hhea", "hmtx", "loca", "maxp", "prep"];

    /// <summary>
    /// Whether 'loca' has an offset for every glyph and one more, never decreasing and within 'glyf': glyphs then never
    /// overlap, so a subset is never larger than the font (a lying 'loca' could make every glyph the whole 'glyf').
    /// </summary>
    public static bool HasOrderedGlyphs(ReadOnlySpan<byte> font)
    {
        var loca = Loca(font);
        if (loca.Length != U16(FindTable(font, "maxp"u8), 4) + 1)
        {
            return false;
        }

        for (var i = 1; i < loca.Length; i++)
        {
            if (loca[i] < loca[i - 1])
            {
                return false;
            }
        }

        return loca[^1] <= FindTable(font, "glyf"u8).Length;
    }

    /// <summary>The glyphs of <paramref name="glyphs"/>, glyph 0, and every glyph their composite glyphs use.</summary>
    public static SortedSet<int> Closure(ReadOnlySpan<byte> font, IEnumerable<int> glyphs)
    {
        var glyf = FindTable(font, "glyf"u8);
        var loca = Loca(font);
        var kept = new SortedSet<int>();
        var pending = new Stack<int>(glyphs.Append(0));
        while (pending.TryPop(out var glyph))
        {
            if (glyph < loca.Length - 1 && kept.Add(glyph))
            {
                var data = Glyph(glyf, loca, glyph);
                foreach (var at in Components(data))
                {
                    pending.Push(U16(data, at));
                }
            }
        }

        return kept;
    }

    /// <summary>A font file holding the glyphs of <paramref name="kept"/>, numbered from 0 in their order.</summary>
    public static byte[] Write(ReadOnlySpan<byte> font, SortedSet<int> kept)
    {
        var glyf = FindTable(font, "glyf"u8);
        var loca = Loca(font);
        var newIds = kept.Select((glyph, index) => (glyph, index)).ToDictionary(pair => pair.glyph, pair => pair.index);
        var newGlyf = new MemoryStream();
        var offsets = new long[kept.Count + 1];
        var index = 0;
        foreach (var glyph in kept)
        {
            offsets[index++] = newGlyf.Length;
            var data = Glyph(glyf, loca, glyph).ToArray();
            foreach (var at in Components(data))
            {
                BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(at), (ushort)newIds.GetValueOrDefault(U16(data, at)));
            }

            newGlyf.Write(data);
            newGlyf.Write(new byte[(int)(-newGlyf.Length & 3)]);
        }

        offsets[^1] = newGlyf.Length;
        var shortLoca = newGlyf.Length / 2 <= ushort.MaxValue;
        var newLoca = new byte[offsets.Length * (shortLoca ? 2 : 4)];
        for (var i = 0; i < offsets.Length; i++)
        {
            if (shortLoca)
            {
                BinaryPrimitives.WriteUInt16BigEndian(newLoca.AsSpan(2 * i), (ushort)(offsets[i] / 2));
            }
            else
            {
                BinaryPrimitives.WriteUInt32BigEndian(newLoca.AsSpan(4 * i), (uint)offsets[i]);
            }
        }

        var head = FindTable(font, "head"u8).ToArray();
        BinaryPrimitives.WriteUInt32BigEndian(head.AsSpan(8), 0);
        BinaryPrimitives.WriteInt16BigEndian(head.AsSpan(50), (short)(shortLoca ? 0 : 1));
        var maxp = FindTable(font, "maxp"u8).ToArray();
        BinaryPrimitives.WriteUInt16BigEndian(maxp.AsSpan(4), (ushort)kept.Count);
        var hhea = FindTable(font, "hhea"u8).ToArray();
        BinaryPrimitives.WriteUInt16BigEndian(hhea.AsSpan(34), (ushort)kept.Count);
        var tables = new List<(string Tag, byte[] Data)>();
        foreach (var tag in Kept)
        {
            var data = tag switch
            {
                "glyf" => newGlyf.ToArray(),
                "loca" => newLoca,
                "head" => head,
                "maxp" => maxp,
                "hhea" => hhea,
                "hmtx" => Metrics(font, kept),
                _ => FindTable(font, System.Text.Encoding.ASCII.GetBytes(tag)).ToArray(),
            };
            if (data.Length > 0)
            {
                tables.Add((tag, data));
            }
        }

        var file = Assemble(tables);
        var headAt = (int)U32(file, 12 + (16 * tables.FindIndex(t => t.Tag == "head")) + 8);
        BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(headAt + 8), unchecked(0xB1B0AFBA - Checksum(file)));
        return file;
    }

    /// <summary>
    /// The <c>CIDToGIDMap</c> stream data (9.7.4.2): for each CID, an original glyph id, the new id of that glyph, two
    /// bytes big-endian, up to the highest glyph kept.
    /// </summary>
    public static byte[] CidToGidMap(SortedSet<int> kept)
    {
        var map = new byte[2 * (kept.Max + 1)];
        var index = 0;
        foreach (var glyph in kept)
        {
            BinaryPrimitives.WriteUInt16BigEndian(map.AsSpan(2 * glyph), (ushort)index++);
        }

        return map;
    }

    /// <summary>
    /// The offsets of the component glyph ids of a composite glyph: each component has flags, its glyph id, then
    /// arguments and a transform whose sizes the flags give. None for a simple glyph.
    /// </summary>
    private static List<int> Components(ReadOnlySpan<byte> data)
    {
        var components = new List<int>();
        if (data.Length < 10 || (short)U16(data, 0) >= 0)
        {
            return components;
        }

        for (var at = 10; at + 4 <= data.Length;)
        {
            var flags = U16(data, at);
            components.Add(at + 2);
            at += 4 + ((flags & 0x1) != 0 ? 4 : 2) + ((flags & 0x8) != 0 ? 2 : (flags & 0x40) != 0 ? 4 : (flags & 0x80) != 0 ? 8 : 0);
            if ((flags & 0x20) == 0)
            {
                break;
            }
        }

        return components;
    }

    /// <summary>'hmtx' with one full metric (advance, left side bearing) per glyph kept.</summary>
    private static byte[] Metrics(ReadOnlySpan<byte> font, SortedSet<int> kept)
    {
        var hmtx = FindTable(font, "hmtx"u8);
        var full = U16(FindTable(font, "hhea"u8), 34);
        var metrics = new byte[4 * kept.Count];
        var index = 0;
        foreach (var glyph in kept)
        {
            // Glyphs past the full metrics take the last advance and have only their bearing listed.
            var advance = U16(hmtx, 4 * Math.Min(glyph, full - 1));
            var bearing = glyph < full ? U16(hmtx, (4 * glyph) + 2) : U16(hmtx, (4 * full) + (2 * (glyph - full)));
            BinaryPrimitives.WriteUInt16BigEndian(metrics.AsSpan(4 * index), (ushort)advance);
            BinaryPrimitives.WriteUInt16BigEndian(metrics.AsSpan((4 * index) + 2), (ushort)bearing);
            index++;
        }

        return metrics;
    }

    /// <summary>The font file of <paramref name="tables"/>, sorted by tag, each table on a 4-byte boundary.</summary>
    private static byte[] Assemble(List<(string Tag, byte[] Data)> tables)
    {
        var count = tables.Count;
        var power = 1;
        var log = 0;
        while (power * 2 <= count)
        {
            power *= 2;
            log++;
        }

        var size = 12 + (16 * count) + tables.Sum(t => (t.Data.Length + 3) & ~3);
        var file = new byte[size];
        BinaryPrimitives.WriteUInt32BigEndian(file, 0x00010000);
        BinaryPrimitives.WriteUInt16BigEndian(file.AsSpan(4), (ushort)count);
        BinaryPrimitives.WriteUInt16BigEndian(file.AsSpan(6), (ushort)(power * 16));
        BinaryPrimitives.WriteUInt16BigEndian(file.AsSpan(8), (ushort)log);
        BinaryPrimitives.WriteUInt16BigEndian(file.AsSpan(10), (ushort)((count * 16) - (power * 16)));
        var at = 12 + (16 * count);
        for (var i = 0; i < count; i++)
        {
            var (tag, data) = tables[i];
            var record = file.AsSpan(12 + (16 * i));
            System.Text.Encoding.ASCII.GetBytes(tag, record);
            BinaryPrimitives.WriteUInt32BigEndian(record[4..], Checksum(data));
            BinaryPrimitives.WriteUInt32BigEndian(record[8..], (uint)at);
            BinaryPrimitives.WriteUInt32BigEndian(record[12..], (uint)data.Length);
            data.CopyTo(file, at);
            at += (data.Length + 3) & ~3;
        }

        return file;
    }

    private static uint Checksum(ReadOnlySpan<byte> data)
    {
        var sum = 0u;
        Span<byte> word = stackalloc byte[4];
        for (var i = 0; i < data.Length; i += 4)
        {
            word.Clear();
            data[i..Math.Min(i + 4, data.Length)].CopyTo(word);
            sum = unchecked(sum + BinaryPrimitives.ReadUInt32BigEndian(word));
        }

        return sum;
    }

    /// <summary>The glyph offsets of 'loca', one more than the glyphs, in the format 'head' gives.</summary>
    private static long[] Loca(ReadOnlySpan<byte> font)
    {
        var loca = FindTable(font, "loca"u8);
        var isLong = (short)U16(FindTable(font, "head"u8), 50) == 1;
        var count = Math.Min(U16(FindTable(font, "maxp"u8), 4) + 1, loca.Length / (isLong ? 4 : 2));
        var offsets = new long[Math.Max(count, 1)];
        for (var i = 0; i < count; i++)
        {
            offsets[i] = isLong ? U32(loca, 4 * i) : 2L * U16(loca, 2 * i);
        }

        return offsets;
    }

    private static ReadOnlySpan<byte> Glyph(ReadOnlySpan<byte> glyf, long[] loca, int glyph)
    {
        var (start, end) = (loca[glyph], loca[glyph + 1]);
        return start < end && end <= glyf.Length ? glyf[(int)start..(int)end] : [];
    }
}
