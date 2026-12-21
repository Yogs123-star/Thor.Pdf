// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Buffers.Binary;
using System.IO.Compression;

namespace Thor.Pdf.Tests.Drawing;

/// <summary>Writes small TIFF, BMP and GIF files for the decoders' tests, so that no image file is kept in the repository.</summary>
internal static class RasterFiles
{
    /// <summary>The test samples: every value of a byte comes up across a few pixels.</summary>
    internal static byte Sample(int x, int y, int c) => (byte)((x * 37) + (y * 11) + (c * 71));

    /// <summary>Rows of <paramref name="components"/> samples of <see cref="Sample"/>, 8 bits each.</summary>
    internal static byte[] Samples(int width, int height, int components)
    {
        var data = new byte[width * height * components];
        for (var i = 0; i < data.Length; i++)
        {
            data[i] = Sample(i / components % width, i / components / width, i % components);
        }

        return data;
    }

    /// <summary>
    /// A TIFF of one image: the given tags, then the strip or tile offsets and byte counts of <paramref name="chunks"/>
    /// (tiled when tag 322 is among the tags). Each tag is (tag, type, values): type 3 SHORT, 4 LONG or 7 UNDEFINED.
    /// </summary>
    internal static byte[] Tiff(bool little, (int Tag, int Type, long[] Values)[] tags, params byte[][] chunks)
    {
        var tiled = tags.Any(tag => tag.Tag == 322);
        var file = new List<byte>(little ? "II*\0"u8.ToArray() : "MM\0*"u8.ToArray());
        file.AddRange(new byte[4]);
        var offsets = new long[chunks.Length];
        for (var i = 0; i < chunks.Length; i++)
        {
            offsets[i] = file.Count;
            file.AddRange(chunks[i]);
        }

        var all = tags.Append((tiled ? 324 : 273, 4, offsets)).Append((tiled ? 325 : 279, 4, chunks.Select(chunk => (long)chunk.Length).ToArray()))
            .OrderBy(tag => tag.Item1).ToArray();
        var directory = file.Count;
        Put(file, 4, (uint)directory, 4, little);
        var extra = directory + 2 + (all.Length * 12) + 4;
        var tail = new List<byte>();
        file.AddRange(Bytes(all.Length, 2, little));
        foreach (var (tag, type, values) in all)
        {
            var size = type == 3 ? 2 : type == 4 ? 4 : 1;
            var data = values.SelectMany(value => Bytes(value, size, little)).ToArray();
            file.AddRange(Bytes(tag, 2, little));
            file.AddRange(Bytes(type, 2, little));
            file.AddRange(Bytes(values.Length, 4, little));
            if (data.Length <= 4)
            {
                file.AddRange([.. data, .. new byte[4 - data.Length]]);
            }
            else
            {
                file.AddRange(Bytes(extra + tail.Count, 4, little));
                tail.AddRange(data);
            }
        }

        file.AddRange(new byte[4]);
        file.AddRange(tail);
        return [.. file];
    }

    private static byte[] Bytes(long value, int size, bool little)
    {
        var bytes = new byte[size];
        for (var i = 0; i < size; i++)
        {
            bytes[little ? i : size - 1 - i] = (byte)(value >> (8 * i));
        }

        return bytes;
    }

    private static void Put(List<byte> file, int at, uint value, int size, bool little)
    {
        var bytes = Bytes(value, size, little);
        for (var i = 0; i < size; i++)
        {
            file[at + i] = bytes[i];
        }
    }

    internal static byte[] Deflate(byte[] data)
    {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.Optimal))
        {
            zlib.Write(data);
        }

        return output.ToArray();
    }

    /// <summary>PackBits: a repeat run for three equal bytes or more, literal runs between.</summary>
    internal static byte[] PackBits(byte[] data)
    {
        var output = new List<byte>();
        var i = 0;
        while (i < data.Length)
        {
            var run = 1;
            while (i + run < data.Length && run < 128 && data[i + run] == data[i])
            {
                run++;
            }

            if (run >= 3)
            {
                output.Add((byte)(257 - run));
                output.Add(data[i]);
                i += run;
                continue;
            }

            var length = Math.Min(128, data.Length - i);
            for (var k = 1; k < length; k++)
            {
                if (i + k + 2 < data.Length && data[i + k] == data[i + k + 1] && data[i + k] == data[i + k + 2])
                {
                    length = k;
                }
            }

            output.Add((byte)(length - 1));
            output.AddRange(data.AsSpan(i, length));
            i += length;
        }

        return [.. output];
    }

    /// <summary>
    /// LZW that codes every byte alone, nine bits a code, clearing the table before it would need ten: valid for TIFF
    /// (most significant bit first) and GIF (least significant first, minimum code size 8).
    /// </summary>
    internal static byte[] Lzw(byte[] data, bool gif)
    {
        var codes = new List<int> { 256 };
        for (var i = 0; i < data.Length; i++)
        {
            if (i > 0 && i % 250 == 0)
            {
                codes.Add(256);
            }

            codes.Add(data[i]);
        }

        codes.Add(257);
        var output = new List<byte>();
        var (bits, count) = (0L, 0);
        foreach (var code in codes)
        {
            bits = gif ? bits | ((long)code << count) : (bits << 9) | (uint)code;
            count += 9;
            while (count >= 8)
            {
                output.Add(gif ? (byte)bits : (byte)(bits >> (count - 8)));
                bits = gif ? bits >> 8 : bits & ((1L << (count - 8)) - 1);
                count -= 8;
            }
        }

        if (count > 0)
        {
            output.Add(gif ? (byte)bits : (byte)(bits << (8 - count)));
        }

        return [.. output];
    }

    /// <summary>A BMP with a 40-byte header (or <paramref name="header"/> bytes, fields past 40 zero but the masks).</summary>
    internal static byte[] Bmp(int width, int height, int bits, int compression, byte[] palette, byte[] pixels, int header = 40, uint[]? masks = null)
    {
        var afterMasks = 14 + header + (header == 40 ? (masks?.Length ?? 0) * 4 : 0); // Version 1 headers have their masks after them.
        var start = afterMasks + palette.Length;
        var file = new byte[start + pixels.Length];
        "BM"u8.CopyTo(file);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(2), file.Length);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(10), start);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(14), header);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(18), width);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(22), height);
        BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(26), 1);
        BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(28), (short)bits);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(30), compression);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(46), palette.Length / 4);
        for (var i = 0; i < (masks?.Length ?? 0); i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(54 + (i * 4)), masks![i]);
        }

        palette.CopyTo(file, afterMasks);
        pixels.CopyTo(file, start);
        return file;
    }

    /// <summary>
    /// A GIF of <paramref name="width"/> by <paramref name="height"/> whose frames are (left, top, width, height,
    /// indices, interlaced, transparent index or -1), all under one global palette of 256 colours.
    /// </summary>
    internal static byte[] Gif(int width, int height, byte[] palette, params (int Left, int Top, int Width, int Height, byte[] Indices, bool Interlaced, int Transparent)[] frames)
    {
        var file = new List<byte>("GIF89a"u8.ToArray());
        file.AddRange([(byte)width, (byte)(width >> 8), (byte)height, (byte)(height >> 8), 0xF7, 0, 0]);
        file.AddRange(palette);
        file.AddRange(new byte[(256 * 3) - palette.Length]);
        foreach (var frame in frames)
        {
            if (frame.Transparent >= 0)
            {
                file.AddRange([0x21, 0xF9, 4, 1, 0, 0, (byte)frame.Transparent, 0]);
            }

            file.Add(0x2C);
            foreach (var value in new[] { frame.Left, frame.Top, frame.Width, frame.Height })
            {
                file.AddRange([(byte)value, (byte)(value >> 8)]);
            }

            file.AddRange([(byte)(frame.Interlaced ? 0x40 : 0), 8]);
            var data = Lzw(frame.Indices, gif: true);
            for (var i = 0; i < data.Length; i += 255)
            {
                var length = Math.Min(255, data.Length - i);
                file.Add((byte)length);
                file.AddRange(data.AsSpan(i, length));
            }

            file.Add(0);
        }

        file.Add(0x3B);
        return [.. file];
    }
}
