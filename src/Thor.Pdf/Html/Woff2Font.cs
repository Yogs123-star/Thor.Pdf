// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Buffers.Binary;
using System.IO.Compression;

namespace Thor.Pdf.Html;

/// <summary>
/// Unpacks WOFF 2.0 files (W3C WOFF File Format 2.0) into the TrueType or OpenType font they wrap: the Brotli stream is
/// decompressed, and the transformed <c>glyf</c>, <c>loca</c> and <c>hmtx</c> tables are rebuilt (5.1 to 5.4).
/// </summary>
// shortcut: a WOFF2 collection (flavor ttcf) is not read; add it if web fonts ship collections, which they do not today.
internal static class Woff2Font
{
    private const int HeaderSize = 48;
    private const int MaxTables = 256;

    // The tags a table directory entry names by number (5.3, Table 1).
    private static readonly string[] KnownTags =
    [
        "cmap", "head", "hhea", "hmtx", "maxp", "name", "OS/2", "post", "cvt ", "fpgm", "glyf", "loca", "prep", "CFF ", "VORG", "EBDT",
        "EBLC", "gasp", "hdmx", "kern", "LTSH", "PCLT", "VDMX", "vhea", "vmtx", "BASE", "GDEF", "GPOS", "GSUB", "EBSC", "JSTF", "MATH",
        "CBDT", "CBLC", "COLR", "CPAL", "SVG ", "sbix", "acnt", "avar", "bdat", "bloc", "bsln", "cvar", "fdsc", "feat", "fmtx", "fvar",
        "gvar", "hsty", "just", "lcar", "mort", "morx", "opbd", "prop", "trak", "Zapf", "Silf", "Glat", "Gloc", "Feat", "Sill",
    ];

    private static readonly uint Glyf = Tag("glyf");
    private static readonly uint Loca = Tag("loca");
    private static readonly uint Hmtx = Tag("hmtx");
    private static readonly uint Head = Tag("head");
    private static readonly uint Hhea = Tag("hhea");

    /// <summary>Whether <paramref name="data"/> starts with the WOFF 2.0 signature.</summary>
    public static bool IsWoff2(ReadOnlySpan<byte> data) => data.StartsWith("wOF2"u8);

    /// <summary>
    /// The font a WOFF2 file wraps, at most <paramref name="maxSize"/> bytes; null when the file is cut or wrong, or is a
    /// collection. Its size is that of its tables, not what its header claims.
    /// </summary>
    public static byte[]? Unpack(ReadOnlySpan<byte> woff2, int maxSize)
    {
        try
        {
            return UnpackOrThrow(woff2, maxSize);
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    private static byte[] UnpackOrThrow(ReadOnlySpan<byte> woff2, int maxSize)
    {
        var header = new Reader(woff2);
        if (!IsWoff2(header.Bytes(HeaderSize)))
        {
            throw new InvalidDataException();
        }

        var flavor = BinaryPrimitives.ReadUInt32BigEndian(woff2[4..]);
        var count = BinaryPrimitives.ReadUInt16BigEndian(woff2[12..]);
        var compressedSize = BinaryPrimitives.ReadUInt32BigEndian(woff2[20..]);
        if (flavor == Tag("ttcf") || count is 0 or > MaxTables)
        {
            throw new InvalidDataException();
        }

        var entries = new (uint Tag, bool Transformed, int Length)[count];
        var total = 0L;
        for (var i = 0; i < count; i++)
        {
            var flags = header.Byte();
            var tag = (flags & 63) == 63 ? header.UInt32() : Tag(KnownTags[flags & 63]);
            var version = flags >> 6;
            var length = header.Base128();
            var transformed = tag == Glyf || tag == Loca ? version == 0 : version != 0;
            if (transformed)
            {
                length = header.Base128();
                if (tag != Glyf && tag != Loca && tag != Hmtx)
                {
                    throw new InvalidDataException(); // A transform this version of the format does not define.
                }
            }

            entries[i] = (tag, transformed, length);
            total += length;
        }

        if (total > maxSize || compressedSize > woff2.Length - header.Position)
        {
            throw new InvalidDataException();
        }

        var data = new byte[total];
        if (!BrotliDecoder.TryDecompress(woff2.Slice(header.Position, (int)compressedSize), data, out var written) || written != total)
        {
            throw new InvalidDataException();
        }

        return Assemble(flavor, entries, data, maxSize);
    }

    private static byte[] Assemble(uint flavor, (uint Tag, bool Transformed, int Length)[] entries, byte[] data, int maxSize)
    {
        var tables = new SortedDictionary<uint, byte[]>();
        var seen = new HashSet<uint>();
        var (offset, transformedHmtx) = (0, (byte[]?)null);
        short[]? xMins = null;
        foreach (var (tag, transformed, length) in entries)
        {
            var table = data.AsSpan(offset, length);
            offset += length;
            if (!seen.Add(tag))
            {
                throw new InvalidDataException(); // A table listed twice.
            }

            if (tag == Glyf && transformed)
            {
                (tables[Glyf], tables[Loca], xMins) = RebuildGlyf(table, maxSize);
            }
            else if (tag == Hmtx && transformed)
            {
                transformedHmtx = table.ToArray();
            }
            else if (tag != Loca || !transformed)
            {
                tables[tag] = table.ToArray();
            }
        }

        if (entries.Any(entry => entry.Tag == Loca && entry.Transformed) != (xMins is not null))
        {
            throw new InvalidDataException(); // glyf and loca are transformed together.
        }

        if (xMins is not null)
        {
            if (!tables.TryGetValue(Head, out var head) || head.Length < 54
                || !tables.TryGetValue(Tag("maxp"), out var maxp) || maxp.Length < 6 || BinaryPrimitives.ReadUInt16BigEndian(maxp.AsSpan(4)) != xMins.Length)
            {
                throw new InvalidDataException();
            }

            BinaryPrimitives.WriteInt16BigEndian(head.AsSpan(50), 1); // The rebuilt loca has long offsets.
        }

        if (transformedHmtx is not null)
        {
            tables[Hmtx] = RebuildHmtx(transformedHmtx, xMins, tables.GetValueOrDefault(Hhea));
        }

        return Sfnt(flavor, tables, maxSize);
    }

    /// <summary>The font file of <paramref name="tables"/>, sorted by tag, each on four bytes.</summary>
    private static byte[] Sfnt(uint flavor, SortedDictionary<uint, byte[]> tables, int maxSize)
    {
        var directory = 12 + (16 * tables.Count);
        var size = directory + tables.Values.Sum(table => (table.Length + 3L) & ~3L);
        if (size > maxSize)
        {
            throw new InvalidDataException();
        }

        var sfnt = new byte[size];
        var selector = (int)Math.Log2(tables.Count);
        BinaryPrimitives.WriteUInt32BigEndian(sfnt, flavor);
        BinaryPrimitives.WriteUInt16BigEndian(sfnt.AsSpan(4), (ushort)tables.Count);
        BinaryPrimitives.WriteUInt16BigEndian(sfnt.AsSpan(6), (ushort)((1 << selector) * 16));
        BinaryPrimitives.WriteUInt16BigEndian(sfnt.AsSpan(8), (ushort)selector);
        BinaryPrimitives.WriteUInt16BigEndian(sfnt.AsSpan(10), (ushort)((tables.Count * 16) - ((1 << selector) * 16)));
        var (entry, next) = (12, directory);
        foreach (var (tag, table) in tables)
        {
            table.CopyTo(sfnt, next);
            var checksum = 0u;
            for (var i = 0; i < table.Length; i += 4)
            {
                checksum += BinaryPrimitives.ReadUInt32BigEndian(sfnt.AsSpan(next + i)); // The padding is zero.
            }

            BinaryPrimitives.WriteUInt32BigEndian(sfnt.AsSpan(entry), tag);
            BinaryPrimitives.WriteUInt32BigEndian(sfnt.AsSpan(entry + 4), checksum);
            BinaryPrimitives.WriteInt32BigEndian(sfnt.AsSpan(entry + 8), next);
            BinaryPrimitives.WriteInt32BigEndian(sfnt.AsSpan(entry + 12), table.Length);
            (entry, next) = (entry + 16, next + ((table.Length + 3) & ~3));
        }

        return sfnt;
    }

    /// <summary>The glyf and loca tables (long offsets) of a transformed glyf table, and each glyph's left edge (5.1, 5.2).</summary>
    private static (byte[] Glyf, byte[] Loca, short[] XMins) RebuildGlyf(ReadOnlySpan<byte> table, int maxSize)
    {
        var header = new Reader(table);
        header.UInt16();
        var options = header.UInt16();
        var glyphs = header.UInt16();
        header.UInt16();
        Span<int> sizes = stackalloc int[7];
        for (var i = 0; i < sizes.Length; i++)
        {
            sizes[i] = (int)Math.Min(header.UInt32(), int.MaxValue);
        }

        var contours = new Reader(header.Bytes(sizes[0]));
        var points = new Reader(header.Bytes(sizes[1]));
        var flags = new Reader(header.Bytes(sizes[2]));
        var coordinates = new Reader(header.Bytes(sizes[3]));
        var composites = new Reader(header.Bytes(sizes[4]));
        var boxes = new Reader(header.Bytes(sizes[5]));
        var instructions = new Reader(header.Bytes(sizes[6]));
        var overlaps = (options & 1) != 0 ? header.Bytes((glyphs + 7) / 8) : [];
        var hasBox = boxes.Bytes(((glyphs + 31) / 32) * 4);

        var glyf = new MemoryStream();
        var loca = new byte[4 * (glyphs + 1)];
        var xMins = new short[glyphs];
        for (var g = 0; g < glyphs; g++)
        {
            BinaryPrimitives.WriteInt32BigEndian(loca.AsSpan(4 * g), (int)glyf.Length);
            var count = contours.Int16();
            var boxed = (hasBox[g >> 3] & (0x80 >> (g & 7))) != 0;
            if (count == 0)
            {
                if (boxed)
                {
                    throw new InvalidDataException();
                }

                continue;
            }

            if (count == -1)
            {
                xMins[g] = Composite(glyf, boxed ? boxes.Bytes(8) : throw new InvalidDataException(), ref composites, ref coordinates, ref instructions);
            }
            else if (count > 0)
            {
                var overlap = overlaps.Length > 0 && (overlaps[g >> 3] & (0x80 >> (g & 7))) != 0;
                xMins[g] = Simple(glyf, count, boxed ? boxes.Bytes(8) : [], overlap, ref points, ref flags, ref coordinates, ref instructions);
            }
            else
            {
                throw new InvalidDataException();
            }

            glyf.Write(new byte[(4 - (glyf.Length % 4)) % 4]);
            if (glyf.Length > maxSize)
            {
                throw new InvalidDataException();
            }
        }

        BinaryPrimitives.WriteInt32BigEndian(loca.AsSpan(4 * glyphs), (int)glyf.Length);
        return (glyf.ToArray(), loca, xMins);
    }

    /// <summary>Writes a simple glyph: its points decoded from the flag and coordinate streams, its box given or computed.</summary>
    private static short Simple(MemoryStream glyf, int count, ReadOnlySpan<byte> box, bool overlap, ref Reader points, ref Reader flags,
        ref Reader coordinates, ref Reader instructions)
    {
        var ends = new int[count];
        var total = 0;
        for (var c = 0; c < count; c++)
        {
            total += points.Read255();
            ends[c] = total - 1;
        }

        if (total > ushort.MaxValue)
        {
            throw new InvalidDataException();
        }

        var (onCurve, xs, ys) = (new bool[total], new int[total], new int[total]);
        var (x, y) = (0, 0);
        for (var i = 0; i < total; i++)
        {
            var flag = flags.Byte();
            onCurve[i] = flag >> 7 == 0;
            var (dx, dy) = Triplet(flag & 0x7F, ref coordinates);
            (x, y) = (x + dx, y + dy);
            (xs[i], ys[i]) = (x, y);
        }

        var program = instructions.Bytes(coordinates.Read255());
        var output = new Writer(glyf);
        output.Int16(count);
        if (box.Length > 0)
        {
            output.Bytes(box);
        }
        else
        {
            output.Int16(total > 0 ? xs.Min() : 0).Int16(total > 0 ? ys.Min() : 0).Int16(total > 0 ? xs.Max() : 0).Int16(total > 0 ? ys.Max() : 0);
        }

        foreach (var end in ends)
        {
            output.UInt16(end);
        }

        output.UInt16(program.Length).Bytes(program);
        for (var i = 0; i < total; i++)
        {
            glyf.WriteByte((byte)((onCurve[i] ? 1 : 0) | (overlap && i == 0 ? 0x40 : 0))); // Coordinates follow as two-byte deltas.
        }

        for (var i = 0; i < total; i++)
        {
            output.Int16(xs[i] - (i > 0 ? xs[i - 1] : 0));
        }

        for (var i = 0; i < total; i++)
        {
            output.Int16(ys[i] - (i > 0 ? ys[i - 1] : 0));
        }

        return box.Length > 0 ? BinaryPrimitives.ReadInt16BigEndian(box) : (short)(total > 0 ? xs.Min() : 0);
    }

    /// <summary>Writes a composite glyph: its components as they are in the composite stream, then its instructions if any.</summary>
    private static short Composite(MemoryStream glyf, ReadOnlySpan<byte> box, ref Reader composites, ref Reader coordinates, ref Reader instructions)
    {
        var start = composites.Position;
        var (more, program) = (true, false);
        while (more)
        {
            var flags = composites.UInt16();
            composites.Bytes(2 + ((flags & 1) != 0 ? 4 : 2) + ((flags & 8) != 0 ? 2 : (flags & 0x40) != 0 ? 4 : (flags & 0x80) != 0 ? 8 : 0));
            (more, program) = ((flags & 0x20) != 0, program || (flags & 0x100) != 0);
        }

        var components = composites.Slice(start, composites.Position - start);
        var output = new Writer(glyf);
        output.Int16(-1).Bytes(box).Bytes(components);
        if (program)
        {
            var bytes = instructions.Bytes(coordinates.Read255());
            output.UInt16(bytes.Length).Bytes(bytes);
        }

        return BinaryPrimitives.ReadInt16BigEndian(box);
    }

    /// <summary>The move to a point, from its flag and the bytes it takes from the coordinate stream (5.2).</summary>
    private static (int Dx, int Dy) Triplet(int flag, ref Reader coordinates)
    {
        static int Sign(int flag, int value) => (flag & 1) != 0 ? value : -value;

        if (flag < 10)
        {
            return (0, Sign(flag, ((flag & 14) << 7) + coordinates.Byte()));
        }

        if (flag < 20)
        {
            return (Sign(flag, (((flag - 10) & 14) << 7) + coordinates.Byte()), 0);
        }

        if (flag < 84)
        {
            var (b0, b1) = (flag - 20, coordinates.Byte());
            return (Sign(flag, 1 + (b0 & 0x30) + (b1 >> 4)), Sign(flag >> 1, 1 + ((b0 & 0x0C) << 2) + (b1 & 0x0F)));
        }

        if (flag < 120)
        {
            var b0 = flag - 84;
            var bytes = coordinates.Bytes(2);
            return (Sign(flag, 1 + ((b0 / 12) << 8) + bytes[0]), Sign(flag >> 1, 1 + (((b0 % 12) >> 2) << 8) + bytes[1]));
        }

        if (flag < 124)
        {
            var bytes = coordinates.Bytes(3);
            return (Sign(flag, (bytes[0] << 4) + (bytes[1] >> 4)), Sign(flag >> 1, ((bytes[1] & 0x0F) << 8) + bytes[2]));
        }

        var four = coordinates.Bytes(4);
        return (Sign(flag, (four[0] << 8) + four[1]), Sign(flag >> 1, (four[2] << 8) + four[3]));
    }

    /// <summary>The hmtx table of a transformed one: left side bearings left out are the glyphs' left edges (5.4).</summary>
    private static byte[] RebuildHmtx(byte[] table, short[]? xMins, byte[]? hhea)
    {
        if (xMins is null || hhea is null || hhea.Length < 36)
        {
            throw new InvalidDataException();
        }

        var metrics = BinaryPrimitives.ReadUInt16BigEndian(hhea.AsSpan(34));
        if (metrics is 0 || metrics > xMins.Length)
        {
            throw new InvalidDataException();
        }

        var input = new Reader(table);
        var flags = input.Byte();
        var advances = input.Bytes(2 * metrics);
        var hmtx = new byte[(2 * metrics) + (2 * xMins.Length)];
        for (var i = 0; i < metrics; i++)
        {
            advances.Slice(2 * i, 2).CopyTo(hmtx.AsSpan(4 * i));
            BinaryPrimitives.WriteInt16BigEndian(hmtx.AsSpan((4 * i) + 2), (flags & 1) != 0 ? xMins[i] : input.Int16());
        }

        for (var i = metrics; i < xMins.Length; i++)
        {
            BinaryPrimitives.WriteInt16BigEndian(hmtx.AsSpan((2 * metrics) + (2 * i)), (flags & 2) != 0 ? xMins[i] : input.Int16());
        }

        return hmtx;
    }

    private static uint Tag(string tag) => BinaryPrimitives.ReadUInt32BigEndian(System.Text.Encoding.ASCII.GetBytes(tag));

    /// <summary>Reads big-endian values; running past the end is <see cref="InvalidDataException"/>.</summary>
    private ref struct Reader(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> _data = data;

        public int Position { get; private set; }

        public ReadOnlySpan<byte> Bytes(int count)
        {
            if (count < 0 || count > _data.Length - Position)
            {
                throw new InvalidDataException();
            }

            Position += count;
            return _data.Slice(Position - count, count);
        }

        public readonly ReadOnlySpan<byte> Slice(int start, int length) => _data.Slice(start, length);

        public byte Byte() => Bytes(1)[0];

        public ushort UInt16() => BinaryPrimitives.ReadUInt16BigEndian(Bytes(2));

        public short Int16() => BinaryPrimitives.ReadInt16BigEndian(Bytes(2));

        public uint UInt32() => BinaryPrimitives.ReadUInt32BigEndian(Bytes(4));

        // 255UInt16 (6.1.1).
        public int Read255() => Byte() switch
        {
            253 => UInt16(),
            254 => Byte() + 506,
            255 => Byte() + 253,
            var code => code,
        };

        // UIntBase128 (6.1.1), at most five bytes, no leading zero, below 2^31.
        public int Base128()
        {
            var value = 0u;
            for (var i = 0; i < 5; i++)
            {
                var b = Byte();
                if ((i == 0 && b == 0x80) || (value & 0xFE000000) != 0)
                {
                    throw new InvalidDataException();
                }

                value = (value << 7) | (uint)(b & 0x7F);
                if ((b & 0x80) == 0)
                {
                    return value <= int.MaxValue ? (int)value : throw new InvalidDataException();
                }
            }

            throw new InvalidDataException();
        }
    }

    /// <summary>Writes big-endian values; a signed value that does not fit two bytes is <see cref="InvalidDataException"/>.</summary>
    private readonly ref struct Writer(MemoryStream output)
    {
        private readonly MemoryStream _output = output;

        public Writer Int16(int value)
        {
            if (value is < short.MinValue or > short.MaxValue)
            {
                throw new InvalidDataException();
            }

            Span<byte> bytes = stackalloc byte[2];
            BinaryPrimitives.WriteUInt16BigEndian(bytes, (ushort)value);
            _output.Write(bytes);
            return this;
        }

        public Writer UInt16(int value)
        {
            Span<byte> bytes = stackalloc byte[2];
            BinaryPrimitives.WriteUInt16BigEndian(bytes, (ushort)value); // Counts below 65536, as read.
            _output.Write(bytes);
            return this;
        }

        public Writer Bytes(ReadOnlySpan<byte> bytes)
        {
            _output.Write(bytes);
            return this;
        }
    }
}
