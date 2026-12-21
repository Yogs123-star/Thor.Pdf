// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Buffers.Binary;
using Thor.Pdf.Filters;

namespace Thor.Pdf.Drawing;

/// <summary>
/// The first image of a TIFF file (TIFF 6.0), in strips or tiles, chunky: bilevel, grey, palette, RGB or CMYK, 1 to 16
/// bits a sample, uncompressed or compressed with PackBits, LZW, Deflate or CCITT (modified Huffman, Group 3, Group 4),
/// with or without the horizontal predictor; an alpha extra sample, the ICC profile and the orientation are kept.
/// </summary>
internal static class TiffDecoder
{
    internal static bool IsTiff(ReadOnlySpan<byte> file) =>
        file.Length >= 8 && (file.StartsWith("II*\0"u8) || file.StartsWith("MM\0*"u8));

    /// <summary>The size of the first image, read without decoding it; null when the bytes are not a TIFF.</summary>
    internal static (long Width, long Height)? Size(ReadOnlySpan<byte> file)
    {
        if (!IsTiff(file))
        {
            return null;
        }

        var tags = new Tags(file);
        return (tags.Long(256, 0), tags.Long(257, 0));
    }

    internal static DecodedImage Decode(ReadOnlySpan<byte> file)
    {
        var tags = new Tags(file);
        var width = tags.Int(256, -1);
        var height = tags.Int(257, -1);
        var bits = tags.Int(258, 1);
        var compression = tags.Int(259, 1);
        var samples = tags.Int(277, 1);
        if (width <= 0 || height <= 0 || samples <= 0)
        {
            throw new InvalidDataException("The TIFF image has no size.");
        }

        var photometric = tags.Int(262, compression is 2 or 3 or 4 ? 0 : 1);
        var colors = photometric switch
        {
            0 or 1 or 3 => 1,
            2 => 3,
            5 when tags.Int(332, 1) == 1 => 4,
            _ => throw new PdfUnsupportedFeatureException($"The TIFF image is in a colour model not read here (photometric interpretation {photometric})."),
        };
        if (samples < colors || bits is not (1 or 2 or 4 or 8 or 16) || (photometric == 3 && bits > 8) || (colors > 1 && bits < 8)
            || tags.Values(258).Any(value => value != bits) || tags.Int(339, 1) != 1)
        {
            throw new PdfUnsupportedFeatureException($"The TIFF image has samples not read here ({samples} of {bits} bits).");
        }

        if (tags.Int(284, 1) != 1 && samples > 1)
        {
            throw new PdfUnsupportedFeatureException("The TIFF image stores each colour component apart (planar configuration 2), which is not read here.");
        }

        var packed = Raster(file, tags, width, height, samples, bits, compression);
        var alphaKind = samples > colors ? (int)tags.Values(338).FirstOrDefault() : 0; // 1 premultiplied, 2 straight, 0 not alpha.
        var profile = tags.Bytes(34675) is { Length: > 0 and <= ImageMetadata.MaxProfileSize } icc && ImageMetadata.IsProfileFor(icc, photometric == 3 ? 3 : colors)
            ? icc.ToArray()
            : null;
        var orientation = Math.Clamp(tags.Int(274, 1), 1, 8);
        if (bits == 1 && samples == 1 && photometric != 3)
        {
            if (photometric == 0)
            {
                InvertInPlace(packed); // White is zero in the file; one is white in DeviceGray.
            }

            return new DecodedImage(width, height, "DeviceGray", 1, packed, Profile: profile, Orientation: orientation);
        }

        var little = file[0] == (byte)'I';
        var (output, alpha) = photometric == 3
            ? Palette(packed, tags, width, height, samples, bits)
            : Expand(packed, width, height, samples, bits, colors, little, alphaKind, invert: photometric == 0);
        return new DecodedImage(width, height, colors switch { 1 when photometric != 3 => "DeviceGray", 4 => "DeviceCMYK", _ => "DeviceRGB" },
            8, output, alpha, profile, orientation);
    }

    /// <summary>The samples of the whole image, packed as the file has them, rows padded to a byte.</summary>
    private static byte[] Raster(ReadOnlySpan<byte> file, Tags tags, int width, int height, int samples, int bits, int compression)
    {
        var tiled = tags.Has(322);
        var chunkWidth = tiled ? tags.Int(322, -1) : width;
        var chunkHeight = tiled ? tags.Int(323, -1) : (int)Math.Min(tags.Long(278, height), height);
        var offsets = tags.Values(tiled ? 324 : 273);
        var counts = tags.Values(tiled ? 325 : 279);
        if (chunkWidth <= 0 || chunkHeight <= 0)
        {
            throw new InvalidDataException("The TIFF image has strips or tiles of no size.");
        }

        var across = (width + chunkWidth - 1) / chunkWidth;
        var down = (height + chunkHeight - 1) / chunkHeight;
        if (offsets.Length < (long)across * down)
        {
            throw new InvalidDataException("The TIFF image has fewer strips or tiles than its size needs.");
        }

        var stride = (int)(((long)width * samples * bits + 7) / 8);
        var chunkStride = (int)(((long)chunkWidth * samples * bits + 7) / 8);
        var output = DecodedImage.Allocate((long)stride * height, "TIFF image");
        var predictor = tags.Int(317, 1);
        var twoDimensional = (tags.Int(292, 0) & 1) != 0;
        var reversed = tags.Int(266, 1) == 2;
        for (var k = 0; k < across * down; k++)
        {
            var (x0, y0) = (k % across * chunkWidth, k / across * chunkHeight);
            var rows = tiled ? chunkHeight : Math.Min(chunkHeight, height - y0);
            var raw = Slice(file, offsets[k], k < counts.Length ? counts[k] : file.Length - offsets[k]);
            if (reversed)
            {
                for (var i = 0; i < raw.Length; i++)
                {
                    raw[i] = (byte)((raw[i] * 0x0202020202UL & 0x010884422010UL) % 1023); // The bits of each byte reversed.
                }
            }

            var expected = (long)chunkStride * rows;
            var most = (long)chunkStride * chunkHeight; // Some writers fill the last strip whole.
            var chunk = compression switch
            {
                1 => raw,
                2 or 3 or 4 when bits == 1 && samples == 1 => CcittDecoder.Decode(raw, chunkWidth, rows, compression, twoDimensional),
                5 => LzwDecoder.Decode(raw, earlyChange: true, most),
                8 or 32946 => FlateDecoder.Decode(raw, most),
                32773 => RunLengthDecoder.Decode(raw, most), // shortcut: PackBits' no-op byte (128) ends the data as in PDF; no encoder writes it.
                _ => throw new PdfUnsupportedFeatureException($"The TIFF image is compressed in a way not read here (compression {compression})."),
            };
            if (chunk.Length < expected)
            {
                Array.Resize(ref chunk, (int)expected); // A short strip: the rows it misses stay black or white.
            }

            if (predictor == 2)
            {
                UndoPredictor(chunk, chunkStride, rows, chunkWidth, samples, bits, file[0] == (byte)'I');
            }
            else if (predictor != 1)
            {
                throw new PdfUnsupportedFeatureException($"The TIFF image uses a predictor not read here ({predictor}).");
            }

            var start = (int)((long)x0 * samples * bits / 8); // Tiles are 16 pixels wide or more: they start on a byte.
            var length = Math.Min(chunkStride, stride - start);
            for (var row = 0; row < rows && y0 + row < height; row++)
            {
                chunk.AsSpan(row * chunkStride, length).CopyTo(output.AsSpan(((y0 + row) * stride) + start));
            }
        }

        return output;
    }

    private static byte[] Slice(ReadOnlySpan<byte> file, long offset, long count)
    {
        if (offset < 0 || offset > file.Length || count < 0)
        {
            throw new InvalidDataException("A strip or tile of the TIFF image lies outside the file.");
        }

        return file.Slice((int)offset, (int)Math.Min(count, file.Length - offset)).ToArray();
    }

    /// <summary>Undoes horizontal differencing (TIFF 6.0, section 14) on 8- or 16-bit samples.</summary>
    private static void UndoPredictor(byte[] chunk, int stride, int rows, int width, int samples, int bits, bool little)
    {
        if (bits is not (8 or 16))
        {
            throw new PdfUnsupportedFeatureException("The TIFF image uses the horizontal predictor on samples of fewer than 8 bits.");
        }

        for (var row = 0; row < rows; row++)
        {
            var line = chunk.AsSpan(row * stride, stride);
            for (var i = samples; i < width * samples; i++)
            {
                if (bits == 8)
                {
                    line[i] += line[i - samples];
                }
                else
                {
                    var sum = (ushort)(Read16(line, i, little) + Read16(line, i - samples, little));
                    if (little)
                    {
                        BinaryPrimitives.WriteUInt16LittleEndian(line[(i * 2)..], sum);
                    }
                    else
                    {
                        BinaryPrimitives.WriteUInt16BigEndian(line[(i * 2)..], sum);
                    }
                }
            }
        }
    }

    private static int Read16(ReadOnlySpan<byte> line, int index, bool little) =>
        little ? BinaryPrimitives.ReadUInt16LittleEndian(line[(index * 2)..]) : BinaryPrimitives.ReadUInt16BigEndian(line[(index * 2)..]);

    /// <summary>A sample scaled to 8 bits.</summary>
    private static int Sample(ReadOnlySpan<byte> line, int index, int bits, bool little) => bits switch
    {
        8 => line[index],
        16 => Read16(line, index, little) >> 8,
        _ => ((line[index * bits / 8] >> (8 - bits - (index * bits % 8))) & ((1 << bits) - 1)) * 255 / ((1 << bits) - 1),
    };

    /// <summary>Grey, RGB or CMYK samples at 8 bits, and the alpha of an extra sample when it is one.</summary>
    private static (byte[] Samples, byte[]? Alpha) Expand(byte[] packed, int width, int height, int samples, int bits, int colors, bool little, int alphaKind, bool invert)
    {
        if (bits == 8 && samples == colors && !invert)
        {
            return (packed, null);
        }

        var stride = (int)(((long)width * samples * bits + 7) / 8);
        var output = DecodedImage.Allocate((long)width * height * colors, "TIFF image");
        var alpha = alphaKind is 1 or 2 ? new byte[(long)width * height] : null;
        for (var y = 0; y < height; y++)
        {
            var line = packed.AsSpan(y * stride, stride);
            for (var x = 0; x < width; x++)
            {
                var pixel = ((long)y * width) + x;
                var a = alpha is null ? 255 : Sample(line, (x * samples) + colors, bits, little);
                if (alpha is not null)
                {
                    alpha[pixel] = (byte)a;
                }

                for (var c = 0; c < colors; c++)
                {
                    var value = Sample(line, (x * samples) + c, bits, little);
                    value = alphaKind == 1 && a is > 0 and < 255 ? Math.Min(255, value * 255 / a) : value;
                    output[(pixel * colors) + c] = (byte)(invert ? 255 - value : value);
                }
            }
        }

        return (output, alpha);
    }

    /// <summary>Palette indices turned into RGB through the colour map, whose 16-bit components are taken at 8.</summary>
    private static (byte[] Samples, byte[]? Alpha) Palette(byte[] packed, Tags tags, int width, int height, int samples, int bits)
    {
        var map = tags.Values(320);
        var entries = 1 << bits;
        if (map.Length < 3 * entries)
        {
            throw new InvalidDataException("The palette TIFF image has no colour map, or a short one.");
        }

        var stride = (int)(((long)width * samples * bits + 7) / 8);
        var output = DecodedImage.Allocate((long)width * height * 3, "TIFF image");
        for (var y = 0; y < height; y++)
        {
            var line = packed.AsSpan(y * stride, stride);
            for (var x = 0; x < width; x++)
            {
                var index = bits == 8 ? line[x * samples] : (line[x * samples * bits / 8] >> (8 - bits - (x * samples * bits % 8))) & (entries - 1);
                var pixel = (((long)y * width) + x) * 3;
                for (var c = 0; c < 3; c++)
                {
                    output[pixel + c] = (byte)(map[(c * entries) + index] >> 8);
                }
            }
        }

        return (output, null);
    }

    private static void InvertInPlace(byte[] data)
    {
        for (var i = 0; i < data.Length; i++)
        {
            data[i] = (byte)~data[i];
        }
    }

    /// <summary>The entries of the first image file directory.</summary>
    private readonly ref struct Tags
    {
        private readonly Dictionary<int, (int Type, long Count, int Offset)> _entries = [];
        private readonly ReadOnlySpan<byte> _file;
        private readonly bool _little;

        internal Tags(ReadOnlySpan<byte> file)
        {
            if (!IsTiff(file))
            {
                throw new PdfUnsupportedFeatureException("The file is a BigTIFF, which is not read here.");
            }

            _file = file;
            _little = file[0] == (byte)'I';
            var directory = U32(4);
            var count = directory <= _file.Length - 2 ? U16((int)directory) : throw new InvalidDataException("The TIFF file is damaged.");
            for (var i = 0; i < count; i++)
            {
                var at = (int)directory + 2 + (i * 12);
                if (at + 12 > _file.Length)
                {
                    throw new InvalidDataException("The TIFF file is damaged.");
                }

                var type = U16(at + 2);
                var values = U32(at + 4);
                var size = type switch { 1 or 2 or 6 or 7 => 1, 3 or 8 => 2, 4 or 9 or 11 => 4, 5 or 10 or 12 => 8, _ => 0 };
                var length = values * size;
                var offset = length <= 4 ? at + 8 : U32(at + 8);
                if (size == 0 || offset + length > _file.Length)
                {
                    continue; // A type not known, or values outside the file: the tag is left out.
                }

                _entries[U16(at)] = (type, values, (int)offset);
            }
        }

        internal bool Has(int tag) => _entries.ContainsKey(tag);

        /// <summary>The integer values of a tag, empty when it is absent or not of an integer type.</summary>
        internal long[] Values(int tag)
        {
            if (!_entries.TryGetValue(tag, out var entry) || entry.Type is not (1 or 3 or 4 or 6 or 8 or 9))
            {
                return [];
            }

            var values = new long[entry.Count];
            for (var i = 0; i < values.Length; i++)
            {
                values[i] = entry.Type switch
                {
                    1 => _file[entry.Offset + i],
                    6 => (sbyte)_file[entry.Offset + i],
                    3 => U16(entry.Offset + (i * 2)),
                    8 => (short)U16(entry.Offset + (i * 2)),
                    4 => U32(entry.Offset + (i * 4)),
                    _ => (int)U32(entry.Offset + (i * 4)),
                };
            }

            return values;
        }

        internal long Long(int tag, long absent) => Values(tag) is [var first, ..] ? first : absent;

        internal int Int(int tag, int absent) => (int)Math.Clamp(Long(tag, absent), int.MinValue, int.MaxValue);

        internal ReadOnlySpan<byte> Bytes(int tag) =>
            _entries.TryGetValue(tag, out var entry) && entry.Type is 1 or 7 ? _file.Slice(entry.Offset, (int)entry.Count) : [];

        private int U16(int at) => _little ? BinaryPrimitives.ReadUInt16LittleEndian(_file[at..]) : BinaryPrimitives.ReadUInt16BigEndian(_file[at..]);

        private long U32(int at) => _little ? BinaryPrimitives.ReadUInt32LittleEndian(_file[at..]) : BinaryPrimitives.ReadUInt32BigEndian(_file[at..]);
    }
}
