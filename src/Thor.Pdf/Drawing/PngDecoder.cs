// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Buffers.Binary;
using System.IO.Compression;
using Thor.Pdf.Model;

namespace Thor.Pdf.Drawing;

/// <summary>
/// Decodes a PNG file (ISO/IEC 15948) into PDF image samples: rows padded to whole bytes, samples big-endian, which is the
/// layout of both formats once the PNG filters and interlacing are undone; alpha goes apart.
/// </summary>
internal static class PngDecoder
{
    internal static ReadOnlySpan<byte> Signature => [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>The Adam7 passes: first column, first row, column step, row step.</summary>
    private static readonly (int X, int Y, int DX, int DY)[] Passes =
        [(0, 0, 8, 8), (4, 0, 8, 8), (0, 4, 4, 8), (2, 0, 4, 4), (0, 2, 2, 4), (1, 0, 2, 2), (0, 1, 1, 2)];

    internal sealed record Result(int Width, int Height, Func<PdfDictionary> Entries, ReadOnlyMemory<byte> Samples, byte[]? Alpha, int AlphaBits)
    {
        /// <summary>The ICC profile of the iCCP chunk, when it fits the colour type; null otherwise.</summary>
        public byte[]? Profile { get; init; }

        /// <summary>The EXIF orientation of the eXIf chunk, 1 when there is none.</summary>
        public int Orientation { get; init; } = 1;
    }

    internal static Result Decode(ReadOnlySpan<byte> file)
    {
        var position = Signature.Length;
        var idat = new MemoryStream();
        ReadOnlySpan<byte> header = default, palette = default, transparency = default, profile = default, gamma = default;
        var srgb = false;
        var orientation = 1;
        while (true)
        {
            if (position + 12 > file.Length)
            {
                throw new InvalidDataException("The PNG ends before its IEND chunk.");
            }

            var length = BinaryPrimitives.ReadUInt32BigEndian(file[position..]);
            var type = file.Slice(position + 4, 4);
            if (length > (long)file.Length - position - 12)
            {
                throw new InvalidDataException("A PNG chunk runs past the end of the file.");
            }

            // shortcut: chunk CRCs are not checked; Inflate and the size checks catch most damage. Check them if damaged files get through.
            var data = file.Slice(position + 8, (int)length);
            position += 12 + (int)length;
            if (header.IsEmpty != type.SequenceEqual("IHDR"u8))
            {
                throw new InvalidDataException("The PNG does not start with one IHDR chunk.");
            }

            if (type.SequenceEqual("IHDR"u8))
            {
                header = data.Length == 13 ? data : throw new InvalidDataException("The PNG IHDR chunk is not 13 bytes long.");
            }
            else if (type.SequenceEqual("PLTE"u8))
            {
                palette = data;
            }
            else if (type.SequenceEqual("tRNS"u8))
            {
                transparency = data;
            }
            else if (type.SequenceEqual("IDAT"u8))
            {
                idat.Write(data);
            }
            else if (type.SequenceEqual("iCCP"u8))
            {
                profile = data;
            }
            else if (type.SequenceEqual("gAMA"u8))
            {
                gamma = data;
            }
            else if (type.SequenceEqual("sRGB"u8))
            {
                srgb = true;
            }
            else if (type.SequenceEqual("eXIf"u8))
            {
                orientation = ImageMetadata.Orientation(data);
            }
            else if (type.SequenceEqual("IEND"u8))
            {
                break;
            }
            else if ((type[0] & 0x20) == 0)
            {
                throw new PdfUnsupportedFeatureException($"The PNG has an unknown critical chunk {System.Text.Encoding.ASCII.GetString(type)}.");
            }
        }

        var width = BinaryPrimitives.ReadInt32BigEndian(header);
        var height = BinaryPrimitives.ReadInt32BigEndian(header[4..]);
        int depth = header[8], colorType = header[9];
        if (width <= 0 || height <= 0)
        {
            throw new InvalidDataException("The PNG has no pixels or a size past 2^31 - 1.");
        }

        var allowed = colorType switch
        {
            0 => depth is 1 or 2 or 4 or 8 or 16,
            3 => depth is 1 or 2 or 4 or 8,
            2 or 4 or 6 => depth is 8 or 16,
            _ => false,
        };
        if (!allowed || header[10] != 0 || header[11] != 0 || header[12] > 1)
        {
            throw new InvalidDataException("The PNG header has an unknown colour type, bit depth, compression, filter or interlace method.");
        }

        var channels = colorType switch { 2 => 3, 4 => 2, 6 => 4, _ => 1 };
        var pixels = Unfilter(Inflate(idat, width, height, channels * depth, header[12] == 1), width, height, channels * depth, header[12] == 1);
        var icc = Profile(profile, colorType is 0 or 4 ? 1 : 3);
        byte[]? paletteCopy = null;
        int[]? keyLevels = null;
        if (icc is null && !srgb && gamma.Length == 4 && Correction(BinaryPrimitives.ReadUInt32BigEndian(gamma) / 100_000.0) is { } exponent)
        {
            // gAMA alone: the samples are brought to the usual display gamma of 2.2, as viewers that honour it show them.
            if (colorType == 3)
            {
                paletteCopy = palette.ToArray();
                Correct(paletteCopy, 8, 1, 1, exponent);
                palette = paletteCopy;
            }
            else if (depth >= 8)
            {
                Correct(pixels.Span, depth, channels, colorType is 4 or 6 ? channels - 1 : channels, exponent);
                if (transparency.Length == 2 * channels && colorType is 0 or 2)
                {
                    keyLevels = new int[channels];
                    for (var i = 0; i < channels; i++)
                    {
                        keyLevels[i] = Corrected(BinaryPrimitives.ReadUInt16BigEndian(transparency[(2 * i)..]), depth, exponent);
                    }
                }
            }

            // shortcut: grayscale below 8 bits keeps its samples; unpack them if such files show up with a gAMA chunk.
        }

        var result = colorType switch
        {
            4 or 6 => SplitAlpha(pixels.Span, width, height, channels, depth),
            3 => Indexed(pixels, width, height, depth, palette, transparency),
            _ => Direct(pixels, width, height, colorType, depth, transparency, keyLevels),
        };
        return result with { Profile = icc, Orientation = orientation };
    }

    /// <summary>The profile of an iCCP chunk (a name, a compression byte, zlib data), when it is one for <paramref name="components"/>.</summary>
    private static byte[]? Profile(ReadOnlySpan<byte> chunk, int components)
    {
        var end = chunk.IndexOf((byte)0);
        if (end < 1 || end + 2 > chunk.Length || chunk[end + 1] != 0)
        {
            return null;
        }

        try
        {
            using var zlib = new ZLibStream(new MemoryStream(chunk[(end + 2)..].ToArray()), CompressionMode.Decompress);
            var buffer = new byte[ImageMetadata.MaxProfileSize + 1];
            var read = 0;
            int count;
            while (read < buffer.Length && (count = zlib.Read(buffer, read, buffer.Length - read)) > 0)
            {
                read += count;
            }

            var profile = buffer.AsSpan(0, read);
            return ImageMetadata.IsProfileFor(profile, components) ? profile.ToArray() : null;
        }
        catch (InvalidDataException)
        {
            return null; // A damaged profile, ancillary: the image keeps device colours.
        }
    }

    /// <summary>The exponent that takes samples of gamma <paramref name="fileGamma"/> to a display gamma of 2.2; null when it changes nothing.</summary>
    private static double? Correction(double fileGamma)
    {
        if (fileGamma is <= 0 or > 10)
        {
            return null;
        }

        var exponent = 1 / (fileGamma * 2.2);
        return Math.Abs(exponent - 1) < 0.01 ? null : exponent;
    }

    private static int Corrected(int value, int depth, double exponent)
    {
        var max = (1 << depth) - 1;
        return (int)Math.Round(Math.Pow(Math.Min(value, max) / (double)max, exponent) * max);
    }

    /// <summary>Raises the first <paramref name="corrected"/> of every <paramref name="channels"/> samples (8 or 16 bits) to <paramref name="exponent"/>.</summary>
    private static void Correct(Span<byte> samples, int depth, int channels, int corrected, double exponent)
    {
        var size = depth / 8;
        var table = new ushort[1 << depth];
        for (var i = 0; i < table.Length; i++)
        {
            table[i] = (ushort)Corrected(i, depth, exponent);
        }

        for (var at = 0; at + (channels * size) <= samples.Length; at += channels * size)
        {
            for (var c = 0; c < corrected; c++)
            {
                var place = at + (c * size);
                if (size == 1)
                {
                    samples[place] = (byte)table[samples[place]];
                }
                else
                {
                    BinaryPrimitives.WriteUInt16BigEndian(samples[place..], table[BinaryPrimitives.ReadUInt16BigEndian(samples[place..])]);
                }
            }
        }
    }

    private static long RowBytes(long width, int bitsPerPixel) => (width * bitsPerPixel + 7) / 8;

    private static IEnumerable<(int X, int Y, int DX, int DY, int Width, int Height)> PassesOf(int width, int height, bool interlaced)
    {
        if (!interlaced)
        {
            yield return (0, 0, 1, 1, width, height);
            yield break;
        }

        foreach (var (x, y, dx, dy) in Passes)
        {
            var passWidth = (int)(((long)width - x + dx - 1) / dx); // In long: a width near 2^31 must not wrap.
            var passHeight = (int)(((long)height - y + dy - 1) / dy);
            if (passWidth > 0 && passHeight > 0)
            {
                yield return (x, y, dx, dy, passWidth, passHeight); // An empty pass has no bytes at all.
            }
        }
    }

    private static byte[] Inflate(MemoryStream idat, int width, int height, int bitsPerPixel, bool interlaced)
    {
        // The whole image first, so that the sum over passes, each no larger, cannot overflow.
        if (height > Array.MaxLength / (1 + RowBytes(width, bitsPerPixel))
            || PassesOf(width, height, interlaced).Sum(pass => pass.Height * (1 + RowBytes(pass.Width, bitsPerPixel))) is var size && size > Array.MaxLength)
        {
            throw new PdfLimitExceededException("The decoded PNG would not fit in one array.");
        }

        // Grown as the data comes, so that a small file declaring a huge image reserves no more than it inflates to; and
        // never read past what the image needs, so that a deflate bomb stops there.
        var filtered = new byte[Math.Min(size, 1 << 20)];
        var read = 0;
        idat.Position = 0;
        try
        {
            using var zlib = new ZLibStream(idat, CompressionMode.Decompress);
            while (read < size)
            {
                if (read == filtered.Length)
                {
                    Array.Resize(ref filtered, (int)Math.Min(size, 2L * filtered.Length));
                }

                var count = zlib.Read(filtered, read, filtered.Length - read);
                read += count > 0 ? count : throw new EndOfStreamException();
            }
        }
        catch (Exception exception) when (exception is EndOfStreamException or InvalidDataException)
        {
            throw new InvalidDataException("The PNG image data is damaged or too short.", exception);
        }

        return filtered;
    }

    /// <summary>Undoes the row filters of each pass and puts its pixels in place in the whole image.</summary>
    private static Memory<byte> Unfilter(byte[] filtered, int width, int height, int bitsPerPixel, bool interlaced)
    {
        var stride = (int)RowBytes(width, bitsPerPixel);
        var image = interlaced ? new byte[(long)stride * height] : filtered;
        var step = Math.Max(1, bitsPerPixel / 8);
        var offset = 0;
        var written = 0;
        foreach (var pass in PassesOf(width, height, interlaced))
        {
            var rowBytes = (int)RowBytes(pass.Width, bitsPerPixel);
            for (var row = 0; row < pass.Height; row++)
            {
                var filter = filtered[offset];
                var line = filtered.AsSpan(offset + 1, rowBytes);
                // The row above, undone: in place when interlaced, else already moved to its place in the squeezed image.
                var prior = row == 0 ? default : interlaced ? filtered.AsSpan(offset - rowBytes, rowBytes) : image.AsSpan(written - rowBytes, rowBytes);
                Reconstruct(filter, line, prior, step);
                if (interlaced)
                {
                    Place(line, image.AsSpan((pass.Y + (row * pass.DY)) * stride, stride), pass.X, pass.DX, pass.Width, bitsPerPixel);
                }
                else
                {
                    line.CopyTo(image.AsSpan(written)); // In place, the filter bytes squeezed out.
                    written += rowBytes;
                }

                offset += 1 + rowBytes;
            }
        }

        return interlaced ? image : image.AsMemory(0, written); // Not copied: compressed soon after.
    }

    /// <summary>Undoes one row's filter (PNG, clause 9); <paramref name="prior"/> is the row above, already undone, or empty.</summary>
    private static void Reconstruct(byte filter, Span<byte> line, ReadOnlySpan<byte> prior, int step)
    {
        for (var i = 0; i < line.Length; i++)
        {
            int left = i >= step ? line[i - step] : 0;
            int up = prior.IsEmpty ? 0 : prior[i];
            int upLeft = i >= step && !prior.IsEmpty ? prior[i - step] : 0;
            line[i] += filter switch
            {
                0 => (byte)0,
                1 => (byte)left,
                2 => (byte)up,
                3 => (byte)((left + up) / 2),
                4 => Paeth(left, up, upLeft),
                _ => throw new InvalidDataException($"The PNG has an unknown row filter {filter}."),
            };
        }
    }

    private static byte Paeth(int left, int up, int upLeft)
    {
        var estimate = left + up - upLeft;
        int toLeft = Math.Abs(estimate - left), toUp = Math.Abs(estimate - up), toUpLeft = Math.Abs(estimate - upLeft);
        return (byte)(toLeft <= toUp && toLeft <= toUpLeft ? left : toUp <= toUpLeft ? up : upLeft);
    }

    /// <summary>Copies the pixels of an interlaced pass's row to their columns in the image row.</summary>
    private static void Place(ReadOnlySpan<byte> line, Span<byte> target, int first, int step, int count, int bitsPerPixel)
    {
        if (bitsPerPixel >= 8)
        {
            var size = bitsPerPixel / 8;
            for (var i = 0; i < count; i++)
            {
                line.Slice(i * size, size).CopyTo(target[((first + (i * step)) * size)..]);
            }

            return;
        }

        var mask = (1 << bitsPerPixel) - 1;
        for (var i = 0; i < count; i++)
        {
            var bit = (long)i * bitsPerPixel;
            var value = (line[(int)(bit / 8)] >> (int)(8 - bitsPerPixel - (bit % 8))) & mask;
            var to = (first + ((long)i * step)) * bitsPerPixel;
            target[(int)(to / 8)] |= (byte)(value << (int)(8 - bitsPerPixel - (to % 8)));
        }
    }

    private static Result SplitAlpha(ReadOnlySpan<byte> pixels, int width, int height, int channels, int depth)
    {
        var sample = depth / 8;
        var colorBytes = (channels - 1) * sample;
        var count = (long)width * height;
        var color = new byte[count * colorBytes];
        var alpha = new byte[count * sample];
        for (long i = 0; i < count; i++)
        {
            pixels.Slice((int)(i * (colorBytes + sample)), colorBytes).CopyTo(color.AsSpan((int)(i * colorBytes)));
            pixels.Slice((int)((i * (colorBytes + sample)) + colorBytes), sample).CopyTo(alpha.AsSpan((int)(i * sample)));
        }

        var space = channels == 2 ? "DeviceGray" : "DeviceRGB";
        return new Result(width, height, () => Entries(new PdfName(space), depth), color, Opaque(alpha) ? null : alpha, depth);
    }

    private static Result Indexed(ReadOnlyMemory<byte> pixels, int width, int height, int depth, ReadOnlySpan<byte> palette, ReadOnlySpan<byte> transparency)
    {
        var colors = palette.Length / 3;
        if (palette.Length % 3 != 0 || colors is 0 || colors > 1 << depth)
        {
            throw new InvalidDataException("The PNG palette is missing or has a wrong size.");
        }

        var table = palette.ToArray();
        byte[]? alpha = null;
        if (transparency.IndexOfAnyExcept((byte)255) >= 0)
        {
            if ((long)width * height > Array.MaxLength)
            {
                throw new PdfLimitExceededException("The soft mask of the PNG, one byte a pixel, would not fit in one array.");
            }

            var levels = transparency.ToArray();
            var indexes = pixels.Span;
            var stride = (int)RowBytes(width, depth);
            alpha = new byte[(long)width * height];
            var mask = (1 << depth) - 1;
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    var bit = (long)x * depth;
                    var index = (indexes[(int)(((long)y * stride) + (bit / 8))] >> (int)(8 - depth - (bit % 8))) & mask;
                    alpha[((long)y * width) + x] = index < levels.Length ? levels[index] : (byte)255;
                }
            }
        }

        PdfObject Space() => new PdfArray([new PdfName("Indexed"), new PdfName("DeviceRGB"), new PdfNumber(colors - 1), new PdfString(table, isHex: true)]);
        return new Result(width, height, () => Entries(Space(), depth), pixels, alpha, 8);
    }

    private static Result Direct(ReadOnlyMemory<byte> pixels, int width, int height, int colorType, int depth, ReadOnlySpan<byte> transparency, int[]? correctedKey)
    {
        var channels = colorType == 2 ? 3 : 1;
        int[]? key = null;
        if (transparency.Length == 2 * channels) // Another length is a damaged chunk: ignored, as ancillary.
        {
            // One colour fully transparent: a colour key mask, a range of one value per component (ISO 32000-1, 8.9.6.4).
            key = new int[channels];
            for (var i = 0; i < channels; i++)
            {
                key[i] = correctedKey?[i] ?? BinaryPrimitives.ReadUInt16BigEndian(transparency[(2 * i)..]) & ((1 << depth) - 1);
            }
        }

        var space = new PdfName(channels == 3 ? "DeviceRGB" : "DeviceGray");
        PdfDictionary WithKey()
        {
            var entries = Entries(space, depth);
            if (key is not null)
            {
                entries["Mask"] = new PdfArray([.. key.SelectMany(value => new PdfObject[] { new PdfNumber(value), new PdfNumber(value) })]);
            }

            return entries;
        }

        return new Result(width, height, WithKey, pixels, null, 8);
    }

    internal static PdfDictionary Entries(PdfObject colorSpace, int depth) =>
        new() { ["ColorSpace"] = colorSpace, ["BitsPerComponent"] = new PdfNumber(depth) };

    internal static bool Opaque(byte[] alpha) => alpha.AsSpan().IndexOfAnyExcept((byte)255) < 0;
}
