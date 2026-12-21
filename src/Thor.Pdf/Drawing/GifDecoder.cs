// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Buffers.Binary;

namespace Thor.Pdf.Drawing;

/// <summary>
/// The first frame of a GIF (87a or 89a), interlaced or not, on its logical screen: its transparent colour becomes alpha,
/// and so does the screen around a frame smaller than it.
/// </summary>
internal static class GifDecoder
{
    internal static bool IsGif(ReadOnlySpan<byte> file) => file.Length >= 13 && (file.StartsWith("GIF87a"u8) || file.StartsWith("GIF89a"u8));

    /// <summary>The size of the logical screen, read without decoding; null when the bytes are not a GIF.</summary>
    internal static (long Width, long Height)? Size(ReadOnlySpan<byte> file) => IsGif(file) ? (U16(file, 6), U16(file, 8)) : null;

    internal static DecodedImage Decode(ReadOnlySpan<byte> file)
    {
        var (width, height) = (U16(file, 6), U16(file, 8));
        if (width == 0 || height == 0)
        {
            throw new InvalidDataException("The GIF image has no size.");
        }

        var at = 13;
        var global = Table(file, ref at, file[10]);
        var transparent = -1;
        while (at < file.Length)
        {
            switch (file[at++])
            {
                case 0x21 when at < file.Length:
                    var label = file[at++];
                    if (label == 0xF9 && at + 5 < file.Length && file[at] >= 4)
                    {
                        transparent = (file[at + 1] & 1) != 0 ? file[at + 4] : -1;
                    }

                    SubBlocks(file, ref at, null);
                    break;
                case 0x2C:
                    return Frame(file, at, width, height, global, transparent);
                case 0x3B:
                    at = file.Length;
                    break;
                default:
                    throw new InvalidDataException("The GIF file is damaged.");
            }
        }

        throw new InvalidDataException("The GIF file has no image.");
    }

    private static DecodedImage Frame(ReadOnlySpan<byte> file, int at, int width, int height, byte[] global, int transparent)
    {
        if (at + 9 > file.Length)
        {
            throw new InvalidDataException("The GIF file is damaged.");
        }

        var (left, top, frameWidth, frameHeight, flags) = (U16(file, at), U16(file, at + 2), U16(file, at + 4), U16(file, at + 6), file[at + 8]);
        at += 9;
        var local = Table(file, ref at, flags);
        var palette = (flags & 0x80) != 0 ? local : global;
        if (at >= file.Length)
        {
            throw new InvalidDataException("The GIF file is damaged.");
        }

        var minimum = file[at++];
        var compressed = new List<byte>();
        SubBlocks(file, ref at, compressed);
        var indices = Lzw(compressed, minimum, frameWidth * frameHeight);
        var rgb = DecodedImage.Allocate((long)width * height * 3, "GIF image");
        var alpha = new byte[(long)width * height];
        var anyTransparent = left > 0 || top > 0 || left + frameWidth < width || top + frameHeight < height;
        var rows = Rows(frameHeight, interlaced: (flags & 0x40) != 0);
        for (var r = 0; r < frameHeight; r++)
        {
            var y = top + rows[r];
            for (var x = 0; x < frameWidth && y < height && left + x < width; x++)
            {
                var index = indices[(r * frameWidth) + x];
                var pixel = ((long)y * width) + left + x;
                if (index == transparent)
                {
                    anyTransparent = true;
                    continue;
                }

                alpha[pixel] = 255;
                if (index * 3 + 2 < palette.Length)
                {
                    palette.AsSpan(index * 3, 3).CopyTo(rgb.AsSpan((int)(pixel * 3)));
                }
            }
        }

        return new DecodedImage(width, height, "DeviceRGB", 8, rgb, anyTransparent ? alpha : null);
    }

    /// <summary>The image row each stored row lands on: in order, or in the four passes of interlacing.</summary>
    private static int[] Rows(int height, bool interlaced)
    {
        var rows = new int[height];
        var r = 0;
        foreach (var (start, step) in interlaced ? [(0, 8), (4, 8), (2, 4), (1, 2)] : new[] { (0, 1) })
        {
            for (var y = start; y < height; y += step)
            {
                rows[r++] = y;
            }
        }

        return rows;
    }

    /// <summary>The colour table that <paramref name="flags"/> announces, read at <paramref name="at"/>; empty when there is none.</summary>
    private static byte[] Table(ReadOnlySpan<byte> file, ref int at, byte flags)
    {
        if ((flags & 0x80) == 0)
        {
            return [];
        }

        var size = 3 << ((flags & 7) + 1);
        var table = file.Slice(at, Math.Min(size, file.Length - at)).ToArray();
        at += size;
        return table;
    }

    /// <summary>Skips data sub-blocks up to their terminator, or gathers them into <paramref name="into"/>.</summary>
    private static void SubBlocks(ReadOnlySpan<byte> file, ref int at, List<byte>? into)
    {
        while (at < file.Length && file[at] != 0)
        {
            var length = Math.Min(file[at], file.Length - at - 1);
            into?.AddRange(file.Slice(at + 1, length));
            at += 1 + file[at];
        }

        at++;
    }

    /// <summary>GIF's variable-length LZW, codes least significant bit first; pixels the data does not reach take index 0.</summary>
    private static byte[] Lzw(List<byte> data, int minimum, int pixels)
    {
        if (minimum is < 2 or > 11)
        {
            throw new InvalidDataException("The GIF image is damaged.");
        }

        var output = new byte[pixels];
        var prefix = new short[4096];
        var suffix = new byte[4096];
        var first = new byte[4096];
        var stack = new byte[4097];
        var clear = 1 << minimum;
        var size = minimum + 1;
        var next = clear + 2;
        var previous = -1;
        var (bits, count, written) = (0, 0, 0);
        for (var c = 0; c < clear; c++)
        {
            (suffix[c], first[c]) = ((byte)c, (byte)c);
        }

        foreach (var b in data)
        {
            bits |= b << count;
            count += 8;
            while (count >= size && written < pixels)
            {
                var code = bits & ((1 << size) - 1);
                bits >>= size;
                count -= size;
                if (code == clear)
                {
                    (size, next, previous) = (minimum + 1, clear + 2, -1);
                    continue;
                }

                if (code == clear + 1)
                {
                    return output;
                }

                if (previous < 0)
                {
                    if (code >= clear)
                    {
                        throw new InvalidDataException("The GIF image is damaged.");
                    }

                    output[written++] = (byte)code;
                    previous = code;
                    continue;
                }

                // A code not yet in the table is the previous string and its own first byte.
                var known = code < next;
                if (!known && code != next)
                {
                    throw new InvalidDataException("The GIF image is damaged.");
                }

                var top = 0;
                var walk = known ? code : previous;
                if (!known)
                {
                    stack[top++] = first[previous];
                }

                while (walk >= clear)
                {
                    stack[top++] = suffix[walk];
                    walk = prefix[walk];
                }

                stack[top++] = (byte)walk;
                if (next < 4096)
                {
                    (prefix[next], suffix[next], first[next]) = ((short)previous, (byte)walk, first[previous]);
                    next++;
                    if (next == 1 << size && size < 12)
                    {
                        size++;
                    }
                }

                while (top > 0 && written < pixels)
                {
                    output[written++] = stack[--top];
                }

                previous = code;
            }
        }

        return output;
    }

    private static int U16(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt16LittleEndian(data[at..]);
}
