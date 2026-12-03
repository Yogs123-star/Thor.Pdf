// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Buffers.Binary;
using System.IO.Compression;

namespace Thor.Pdf.Html;

/// <summary>Unpacks WOFF 1.0 files (W3C WOFF File Format 1.0) into the TrueType or OpenType font they wrap.</summary>
// shortcut: WOFF2 (Brotli and transformed glyf and loca tables) is not read; add it if web fonts that ship only WOFF2 matter.
internal static class WoffFont
{
    private const int HeaderSize = 44;
    private const int EntrySize = 20;
    private const int MaxTables = 256;

    /// <summary>Whether <paramref name="data"/> starts with the WOFF 1.0 signature.</summary>
    public static bool IsWoff(ReadOnlySpan<byte> data) => data.StartsWith("wOFF"u8);

    /// <summary>
    /// The font a WOFF file wraps, at most <paramref name="maxSize"/> bytes; null when the file is cut or wrong. Its size
    /// is that of its tables, not what its header claims: a small file cannot ask for a large buffer.
    /// </summary>
    public static byte[]? Unpack(ReadOnlySpan<byte> woff, int maxSize)
    {
        if (woff.Length < HeaderSize || !IsWoff(woff))
        {
            return null;
        }

        var count = BinaryPrimitives.ReadUInt16BigEndian(woff[12..]);
        var directory = 12 + (16 * count);
        var tables = HeaderSize + (EntrySize * count);
        if (count is 0 or > MaxTables || woff.Length < tables)
        {
            return null;
        }

        var size = (long)directory;
        for (var i = 0; i < count; i++)
        {
            var entry = woff.Slice(HeaderSize + (EntrySize * i), EntrySize);
            var (offset, compressed, length) = (BinaryPrimitives.ReadUInt32BigEndian(entry[4..]), BinaryPrimitives.ReadUInt32BigEndian(entry[8..]),
                BinaryPrimitives.ReadUInt32BigEndian(entry[12..]));
            if (offset < tables || offset + (long)compressed > woff.Length || compressed > length)
            {
                return null;
            }

            size += (length + 3L) & ~3L;
        }

        if (size > maxSize)
        {
            return null;
        }

        var sfnt = new byte[size];
        woff.Slice(4, 4).CopyTo(sfnt); // The flavor is the sfnt version.
        BinaryPrimitives.WriteUInt16BigEndian(sfnt.AsSpan(4), count);
        var power = (int)Math.Pow(2, Math.Floor(Math.Log2(count)));
        BinaryPrimitives.WriteUInt16BigEndian(sfnt.AsSpan(6), (ushort)(power * 16));
        BinaryPrimitives.WriteUInt16BigEndian(sfnt.AsSpan(8), (ushort)Math.Log2(power));
        BinaryPrimitives.WriteUInt16BigEndian(sfnt.AsSpan(10), (ushort)((count - power) * 16));
        var at = (long)directory;
        for (var i = 0; i < count; i++)
        {
            var entry = woff.Slice(HeaderSize + (EntrySize * i), EntrySize);
            var (offset, compressed, length) = (BinaryPrimitives.ReadUInt32BigEndian(entry[4..]), BinaryPrimitives.ReadUInt32BigEndian(entry[8..]),
                BinaryPrimitives.ReadUInt32BigEndian(entry[12..]));
            var target = sfnt.AsSpan((int)at, (int)length);
            if (compressed == length)
            {
                woff.Slice((int)offset, (int)length).CopyTo(target);
            }
            else if (!Inflate(woff.Slice((int)offset, (int)compressed), target))
            {
                return null;
            }

            var record = sfnt.AsSpan(12 + (16 * i), 16);
            entry[..4].CopyTo(record); // Tag.
            entry.Slice(16, 4).CopyTo(record[4..]); // Checksum.
            BinaryPrimitives.WriteUInt32BigEndian(record[8..], (uint)at);
            BinaryPrimitives.WriteUInt32BigEndian(record[12..], length);
            at = (at + length + 3) & ~3L;
        }

        return sfnt;
    }

    /// <summary>Inflates zlib data into exactly <paramref name="target"/>; false when it is wrong or of another length.</summary>
    private static bool Inflate(ReadOnlySpan<byte> data, Span<byte> target)
    {
        try
        {
            using var zlib = new ZLibStream(new MemoryStream(data.ToArray()), CompressionMode.Decompress);
            zlib.ReadExactly(target);
            return zlib.ReadByte() < 0;
        }
        catch (Exception e) when (e is InvalidDataException or EndOfStreamException)
        {
            return false;
        }
    }
}
