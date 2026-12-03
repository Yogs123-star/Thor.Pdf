// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Buffers.Binary;

namespace Thor.Pdf.Html;

/// <summary>Reads TrueType and OpenType collections (<c>.ttc</c>, OpenType 1.9, "Font Collections").</summary>
internal static class FontCollection
{
    /// <summary>Most fonts read from one collection; Windows ships none with more than a handful.</summary>
    public const int MaxFonts = 64;

    private const int MaxTables = 256;

    /// <summary>Whether <paramref name="data"/> starts with the collection signature.</summary>
    public static bool IsCollection(ReadOnlySpan<byte> data) => data.StartsWith("ttcf"u8);

    /// <summary>The offsets of the table directories of a collection's fonts, at most <see cref="MaxFonts"/>; empty when the header is cut.</summary>
    public static uint[] Offsets(ReadOnlySpan<byte> header)
    {
        if (header.Length < 12 || !IsCollection(header))
        {
            return [];
        }

        var count = (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(header[8..]), MaxFonts);
        count = Math.Min(count, (header.Length - 12) / 4);
        var offsets = new uint[count];
        for (var i = 0; i < count; i++)
        {
            offsets[i] = BinaryPrimitives.ReadUInt32BigEndian(header[(12 + (4 * i))..]);
        }

        return offsets;
    }

    /// <summary>
    /// The font <paramref name="index"/> of a collection as a font file of its own: its table directory followed by its
    /// tables, each on four bytes; null when the collection is cut or has no such font.
    /// </summary>
    public static byte[]? Extract(ReadOnlySpan<byte> collection, int index)
    {
        var offsets = Offsets(collection);
        if (index < 0 || index >= offsets.Length || offsets[index] > collection.Length - 12L)
        {
            return null;
        }

        var font = collection[(int)offsets[index]..];
        var count = BinaryPrimitives.ReadUInt16BigEndian(font[4..]);
        var directory = 12 + (16 * count);
        if (count is 0 or > MaxTables || font.Length < directory)
        {
            return null;
        }

        var size = (long)directory;
        for (var i = 0; i < count; i++)
        {
            var entry = font.Slice(12 + (16 * i), 16);
            var (offset, length) = (BinaryPrimitives.ReadUInt32BigEndian(entry[8..]), BinaryPrimitives.ReadUInt32BigEndian(entry[12..]));
            if (offset + (long)length > collection.Length)
            {
                return null; // Table offsets count from the start of the collection.
            }

            size += (length + 3L) & ~3L;
        }

        if (size > collection.Length + directory + (3L * count))
        {
            return null; // The tables of one font fit in the collection, padding aside: more means they are listed twice over.
        }

        var sfnt = new byte[size];
        font[..directory].CopyTo(sfnt);
        var next = directory;
        for (var i = 0; i < count; i++)
        {
            var entry = sfnt.AsSpan(12 + (16 * i), 16);
            var (offset, length) = ((int)BinaryPrimitives.ReadUInt32BigEndian(entry[8..]), (int)BinaryPrimitives.ReadUInt32BigEndian(entry[12..]));
            collection.Slice(offset, length).CopyTo(sfnt.AsSpan(next));
            BinaryPrimitives.WriteUInt32BigEndian(entry[8..], (uint)next);
            next += (length + 3) & ~3;
        }

        return sfnt;
    }
}
