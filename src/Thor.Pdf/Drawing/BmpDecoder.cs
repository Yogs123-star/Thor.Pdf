// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Buffers.Binary;
using System.Numerics;

namespace Thor.Pdf.Drawing;

/// <summary>
/// A Windows or OS/2 bitmap: 1, 4 or 8 bits of palette index (uncompressed, RLE8 or RLE4), 16, 24 or 32 bits of colour
/// (with bit field masks, an alpha mask included), bottom-up or top-down. Pixels an RLE bitmap skips take the first colour.
/// </summary>
internal static class BmpDecoder
{
    internal static bool IsBmp(ReadOnlySpan<byte> file) => file.Length >= 26 && file.StartsWith("BM"u8);

    /// <summary>The size of the bitmap, read without decoding it; null when the bytes are not a BMP.</summary>
    internal static (long Width, long Height)? Size(ReadOnlySpan<byte> file) => !IsBmp(file) ? null
        : U32(file, 14) == 12 ? (U16(file, 18), U16(file, 20))
        : (Math.Abs(U32(file, 18)), Math.Abs(U32(file, 22)));

    internal static DecodedImage Decode(ReadOnlySpan<byte> file)
    {
        var header = (int)U32(file, 14);
        if (header < 12 || 14 + header > file.Length)
        {
            throw new InvalidDataException("The BMP file is damaged.");
        }

        var core = header == 12;
        var width = core ? U16(file, 18) : (int)U32(file, 18);
        var rawHeight = core ? U16(file, 20) : (int)U32(file, 22); // Negative for a top-down bitmap.
        var bits = U16(file, core ? 24 : 28);
        var compression = core ? 0 : (int)U32(file, 30);
        var topDown = rawHeight < 0;
        var height = Math.Abs(rawHeight);
        if (width <= 0 || height <= 0 || rawHeight == int.MinValue)
        {
            throw new InvalidDataException("The BMP image has no size.");
        }

        var masks = Masks(file, header, bits, compression);
        var paletteStart = 14 + header + (header == 40 && compression is 3 or 6 ? (compression == 6 ? 16 : 12) : 0);
        var palette = bits <= 8 ? Palette(file, paletteStart, core ? 3 : 4, core ? 0 : (int)U32(file, 46), bits) : [];
        var data = file[(int)Math.Clamp(U32(file, 10), 0, file.Length)..];
        var indices = compression switch
        {
            0 or 3 or 6 when bits is 1 or 4 or 8 or 16 or 24 or 32 => null,
            1 when bits == 8 => Rle(data, width, height, 8),
            2 when bits == 4 => Rle(data, width, height, 4),
            _ => throw new PdfUnsupportedFeatureException($"The BMP image is of a kind not read here ({bits} bits, compression {compression})."),
        };
        var rgb = DecodedImage.Allocate((long)width * height * 3, "BMP image");
        var alpha = masks.A != 0 ? new byte[(long)width * height] : null;
        var stride = (int)((((long)width * bits) + 31) / 32 * 4);
        for (var y = 0; y < height; y++)
        {
            var fileRow = topDown ? y : height - 1 - y;
            var row = indices is null ? Row(data, fileRow, stride) : indices.AsSpan(fileRow * width, width);
            for (var x = 0; x < width; x++)
            {
                var pixel = ((long)y * width) + x;
                if (bits <= 8)
                {
                    var index = indices is not null ? row[x] : (row[x * bits / 8] >> (8 - bits - (x * bits % 8))) & ((1 << bits) - 1);
                    var color = index < palette.Length / 3 ? index * 3 : 0;
                    palette.AsSpan(color, 3).CopyTo(rgb.AsSpan((int)(pixel * 3)));
                    continue;
                }

                var value = bits switch
                {
                    16 => U16(row, x * 2),
                    24 => row[x * 3] | (row[(x * 3) + 1] << 8) | (row[(x * 3) + 2] << 16),
                    _ => U32(row, x * 4),
                };
                rgb[pixel * 3] = Channel(value, masks.R);
                rgb[(pixel * 3) + 1] = Channel(value, masks.G);
                rgb[(pixel * 3) + 2] = Channel(value, masks.B);
                if (alpha is not null)
                {
                    alpha[pixel] = Channel(value, masks.A);
                }
            }
        }

        // Writers that leave the fourth byte at zero under an alpha mask mean no alpha, not an invisible image.
        return new DecodedImage(width, height, "DeviceRGB", 8, rgb, alpha is not null && alpha.AsSpan().ContainsAnyExcept((byte)0) ? alpha : null);
    }

    /// <summary>A row of the bitmap as stored, zeros past the end of a short file.</summary>
    private static ReadOnlySpan<byte> Row(ReadOnlySpan<byte> data, int row, int stride)
    {
        var start = (long)row * stride;
        if (start + stride <= data.Length)
        {
            return data.Slice((int)start, stride);
        }

        var padded = new byte[stride];
        if (start < data.Length)
        {
            data[(int)start..].CopyTo(padded);
        }

        return padded;
    }

    /// <summary>The red, green, blue and alpha masks of 16- and 32-bit pixels, from the header or the defaults (5-5-5, 8-8-8).</summary>
    private static (uint R, uint G, uint B, uint A) Masks(ReadOnlySpan<byte> file, int header, int bits, int compression)
    {
        if (bits == 24 || (bits == 32 && compression == 0))
        {
            return (0xFF0000, 0xFF00, 0xFF, 0);
        }

        if (bits == 16 && compression == 0)
        {
            return (0x7C00, 0x3E0, 0x1F, 0);
        }

        if (bits < 16)
        {
            return default;
        }

        // The masks follow a 40-byte header, or end it from version 2 on (52 bytes, alpha from version 3, 56).
        var at = 14 + 40;
        var withAlpha = header >= 56 || compression == 6;
        if (at + (withAlpha ? 16 : 12) > file.Length)
        {
            throw new InvalidDataException("The BMP file is damaged.");
        }

        return ((uint)U32(file, at), (uint)U32(file, at + 4), (uint)U32(file, at + 8), withAlpha ? (uint)U32(file, at + 12) : 0);
    }

    private static byte Channel(long value, uint mask)
    {
        if (mask == 0)
        {
            return 0;
        }

        var bits = BitOperations.PopCount(mask);
        var sample = ((uint)value & mask) >> BitOperations.TrailingZeroCount(mask);
        return bits >= 8 ? (byte)(sample >> (bits - 8)) : (byte)(sample * 255 / ((1u << bits) - 1));
    }

    /// <summary>The palette as RGB triplets; every entry the depth allows when the header gives no count.</summary>
    private static byte[] Palette(ReadOnlySpan<byte> file, int start, int entrySize, int used, int bits)
    {
        var count = used is > 0 and <= 256 ? used : 1 << bits;
        count = Math.Min(count, Math.Max(0, (file.Length - start) / entrySize));
        var palette = new byte[Math.Max(count, 1) * 3]; // A missing palette reads as black.
        for (var i = 0; i < count; i++)
        {
            var entry = file.Slice(start + (i * entrySize), 3); // Blue, green, red.
            (palette[i * 3], palette[(i * 3) + 1], palette[(i * 3) + 2]) = (entry[2], entry[1], entry[0]);
        }

        return palette;
    }

    /// <summary>Decodes RLE8 or RLE4 into one palette index a pixel, rows in file order (bottom-up).</summary>
    private static byte[] Rle(ReadOnlySpan<byte> data, int width, int height, int bits)
    {
        var indices = DecodedImage.Allocate((long)width * height, "BMP image");
        var (x, y, i) = (0, 0, 0);
        while (i + 1 < data.Length && y < height)
        {
            var (count, value) = (data[i], data[i + 1]);
            i += 2;
            if (count > 0)
            {
                for (var k = 0; k < count && x < width; k++, x++)
                {
                    indices[(y * width) + x] = bits == 8 ? value : (byte)(k % 2 == 0 ? value >> 4 : value & 15);
                }
            }
            else if (value == 0)
            {
                (x, y) = (0, y + 1);
            }
            else if (value == 1)
            {
                break;
            }
            else if (value == 2)
            {
                if (i + 1 >= data.Length)
                {
                    break;
                }

                (x, y) = (x + data[i], y + data[i + 1]);
                i += 2;
            }
            else
            {
                var bytes = bits == 8 ? value : (value + 1) / 2;
                for (var k = 0; k < value && i + (k * bits / 8) < data.Length; k++)
                {
                    var b = data[i + (k * bits / 8)];
                    if (x < width && y < height)
                    {
                        indices[(y * width) + x] = bits == 8 ? b : (byte)(k % 2 == 0 ? b >> 4 : b & 15);
                    }

                    x++;
                }

                i += bytes + (bytes & 1); // Absolute runs end on a 16-bit boundary.
            }
        }

        return indices;
    }

    private static int U16(ReadOnlySpan<byte> data, int at) => at + 2 <= data.Length ? BinaryPrimitives.ReadUInt16LittleEndian(data[at..]) : 0;

    /// <summary>A signed 32-bit field (a height may be negative); masks and pixels take its low 32 bits.</summary>
    private static long U32(ReadOnlySpan<byte> data, int at) => at + 4 <= data.Length ? BinaryPrimitives.ReadInt32LittleEndian(data[at..]) : 0;
}
