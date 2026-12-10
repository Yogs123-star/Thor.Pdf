// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Buffers.Binary;

namespace Thor.Pdf.Drawing;

/// <summary>
/// Reads a WebP file (the RIFF container of Google's WebP specification): a lossy image (<c>VP8 </c>, see
/// <see cref="Vp8Decoder"/>) or a lossless one (<c>VP8L</c>, see <see cref="Vp8lDecoder"/>), with its alpha
/// (<c>ALPH</c>, raw or lossless, with its prediction filter) in an extended file (<c>VP8X</c>). An animation gives its
/// first frame only.
/// </summary>
internal static class WebpDecoder
{
    /// <summary>The size a WebP file declares, read from its first image chunk without decoding; null when none is found.</summary>
    public static (long Width, long Height)? Size(ReadOnlySpan<byte> file)
    {
        if (file.Length < 30 || !file.StartsWith("RIFF"u8) || !file[8..12].SequenceEqual("WEBP"u8))
        {
            return null;
        }

        var chunk = file.Slice(12, 4);
        var body = file[20..];
        if (chunk.SequenceEqual("VP8X"u8))
        {
            return (1 + (body[4] | (body[5] << 8) | (body[6] << 16)), 1 + (body[7] | (body[8] << 8) | (body[9] << 16)));
        }

        if (chunk.SequenceEqual("VP8 "u8))
        {
            return ((body[6] | (body[7] << 8)) & 0x3FFF, (body[8] | (body[9] << 8)) & 0x3FFF);
        }

        if (chunk.SequenceEqual("VP8L"u8))
        {
            var bits = BinaryPrimitives.ReadUInt32LittleEndian(body[1..]);
            return (1 + (bits & 0x3FFF), 1 + ((bits >> 14) & 0x3FFF));
        }

        return null;
    }

    /// <summary>The image as RGB rows and its alpha (null when opaque); null when the file is damaged or not read here.</summary>
    public static (int Width, int Height, byte[] Rgb, byte[]? Alpha)? Decode(ReadOnlySpan<byte> file)
    {
        ReadOnlySpan<byte> alphaChunk = default;
        var hasAlphaChunk = false;
        var pos = 12;
        while (pos + 8 <= file.Length)
        {
            var fourcc = file.Slice(pos, 4);
            var size = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(file[(pos + 4)..]), int.MaxValue);
            var start = pos + 8;
            if (size > file.Length - start)
            {
                size = file.Length - start; // A cut file: what is there.
            }

            var body = file.Slice(start, size);
            if (fourcc.SequenceEqual("VP8 "u8))
            {
                if (Vp8Decoder.Decode(body) is not { } lossy)
                {
                    return null;
                }

                var alpha = hasAlphaChunk ? Vp8lDecoder.DecodeAlpha(alphaChunk, lossy.Width, lossy.Height) : null;
                return (lossy.Width, lossy.Height, lossy.Rgb, alpha);
            }

            if (fourcc.SequenceEqual("VP8L"u8))
            {
                if (Vp8lDecoder.Decode(body) is not { } argb)
                {
                    return null;
                }

                return (argb.Width, argb.Height, argb.Rgb, argb.Alpha);
            }

            if (fourcc.SequenceEqual("ALPH"u8))
            {
                alphaChunk = body;
                hasAlphaChunk = true;
            }
            else if (fourcc.SequenceEqual("ANMF"u8) && body.Length > 16)
            {
                // An animation frame: its own chunks follow a 16-byte header; the first frame is the image.
                return Decode([.. "RIFF\0\0\0\0WEBP"u8, .. body[16..]]);
            }

            pos = start + size + (size & 1);
        }

        return null;
    }
}
