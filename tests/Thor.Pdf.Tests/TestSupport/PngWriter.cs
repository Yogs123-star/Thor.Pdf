// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Buffers.Binary;
using System.IO.Compression;

namespace Thor.Pdf.Tests.TestSupport;

/// <summary>
/// Writes PNG files for tests, with every colour type, bit depth and Adam7 interlacing, each row under the next of the
/// five filters in turn, so that a decoder meets them all. Samples come from a function of column, row and channel.
/// Its output was checked once against Pillow's decoder.
/// </summary>
internal static class PngWriter
{
    private static readonly (int X, int Y, int DX, int DY)[] Passes =
        [(0, 0, 8, 8), (4, 0, 8, 8), (0, 4, 4, 8), (2, 0, 4, 4), (0, 2, 2, 4), (1, 0, 2, 2), (0, 1, 1, 2)];

    private static readonly uint[] CrcTable = [.. Enumerable.Range(0, 256).Select(n =>
    {
        var c = (uint)n;
        for (var k = 0; k < 8; k++)
        {
            c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
        }

        return c;
    })];

    public static int Channels(int colorType) => colorType switch { 2 => 3, 4 => 2, 6 => 4, _ => 1 };

    /// <summary>The image's rows, unfiltered and packed: the PDF sample layout for the channels taken.</summary>
    public static byte[] Pack(int width, int height, int depth, int[] channels, Func<int, int, int, int> sample)
    {
        var stride = ((width * channels.Length * depth) + 7) / 8;
        var bytes = new byte[stride * height];
        for (var y = 0; y < height; y++)
        {
            PackRow(bytes.AsSpan(y * stride, stride), Enumerable.Range(0, width).ToArray(), y, depth, channels, sample);
        }

        return bytes;
    }

    public static byte[] Write(
        int width, int height, int colorType, int depth, Func<int, int, int, int> sample,
        bool interlaced = false, byte[]? palette = null, byte[]? transparency = null, int idatChunks = 2)
    {
        var channels = Enumerable.Range(0, Channels(colorType)).ToArray();
        var bitsPerPixel = channels.Length * depth;
        var step = Math.Max(1, bitsPerPixel / 8);
        using var raw = new MemoryStream();
        foreach (var (x0, y0, dx, dy) in interlaced ? Passes : [(0, 0, 1, 1)])
        {
            var columns = Enumerable.Range(0, width).Where(x => x >= x0 && (x - x0) % dx == 0).ToArray();
            var rows = Enumerable.Range(0, height).Where(y => y >= y0 && (y - y0) % dy == 0).ToArray();
            if (columns.Length == 0)
            {
                continue;
            }

            var rowBytes = ((columns.Length * bitsPerPixel) + 7) / 8;
            var prior = new byte[rowBytes];
            for (var r = 0; r < rows.Length; r++)
            {
                var line = new byte[rowBytes];
                PackRow(line, columns, rows[r], depth, channels, sample);
                var filter = (byte)(r % 5);
                raw.WriteByte(filter);
                for (var i = 0; i < rowBytes; i++)
                {
                    int left = i >= step ? line[i - step] : 0, up = r > 0 ? prior[i] : 0, upLeft = i >= step && r > 0 ? prior[i - step] : 0;
                    var predicted = filter switch
                    {
                        1 => left,
                        2 => up,
                        3 => (left + up) / 2,
                        4 => Paeth(left, up, upLeft),
                        _ => 0,
                    };
                    raw.WriteByte((byte)(line[i] - predicted));
                }

                prior = line;
            }
        }

        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
        {
            raw.WriteTo(zlib);
        }

        using var file = new MemoryStream();
        file.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]);
        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = (byte)depth;
        header[9] = (byte)colorType;
        header[12] = interlaced ? (byte)1 : (byte)0;
        Chunk(file, "IHDR", header);
        Chunk(file, "tEXt", "Comment\0ancillary chunks are skipped"u8.ToArray());
        if (palette is not null)
        {
            Chunk(file, "PLTE", palette);
        }

        if (transparency is not null)
        {
            Chunk(file, "tRNS", transparency);
        }

        var data = compressed.ToArray();
        var part = (data.Length + idatChunks - 1) / idatChunks;
        for (var offset = 0; offset < data.Length; offset += part)
        {
            Chunk(file, "IDAT", data[offset..Math.Min(data.Length, offset + part)]);
        }

        Chunk(file, "IEND", []);
        return file.ToArray();
    }

    public static void Chunk(Stream file, string type, byte[] data)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
        file.Write(number);
        byte[] typed = [.. System.Text.Encoding.ASCII.GetBytes(type), .. data];
        file.Write(typed);
        var crc = 0xFFFFFFFFu;
        foreach (var b in typed)
        {
            crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        }

        BinaryPrimitives.WriteUInt32BigEndian(number, crc ^ 0xFFFFFFFFu);
        file.Write(number);
    }

    private static void PackRow(Span<byte> line, int[] columns, int y, int depth, int[] channels, Func<int, int, int, int> sample)
    {
        var bit = 0;
        foreach (var x in columns)
        {
            foreach (var c in channels)
            {
                var value = sample(x, y, c);
                if (depth == 16)
                {
                    BinaryPrimitives.WriteUInt16BigEndian(line[(bit / 8)..], (ushort)value);
                }
                else
                {
                    line[bit / 8] |= (byte)(value << (8 - depth - (bit % 8)));
                }

                bit += depth;
            }
        }
    }

    private static int Paeth(int left, int up, int upLeft)
    {
        var p = left + up - upLeft;
        int pa = Math.Abs(p - left), pb = Math.Abs(p - up), pc = Math.Abs(p - upLeft);
        return pa <= pb && pa <= pc ? left : pb <= pc ? up : upLeft;
    }
}
