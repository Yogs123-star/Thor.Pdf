// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Buffers.Binary;
using Thor.Pdf.Geometry;
using Thor.Pdf.Objects;
using Thor.Pdf.Parsing;

namespace Thor.Pdf.Document;

/// <summary>
/// An image a page draws (an image XObject, ISO 32000-1, 8.9.5), listed by <see cref="PdfPage.GetImages"/>: its
/// properties, where it lands on the page, and its content as an image file.
/// </summary>
public sealed class PdfPageImage
{
    private readonly PdfFileReader _reader;
    private readonly PdfStream _stream;

    internal PdfPageImage(PdfFileReader reader, PdfStream stream, string name, int objectNumber, PdfQuad placement)
    {
        _reader = reader;
        _stream = stream;
        Name = name;
        ObjectNumber = objectNumber;
        Placement = placement;
        Bounds = PdfRectangle.FromPoints([placement.BottomLeft, placement.BottomRight, placement.TopRight, placement.TopLeft]);
        var dictionary = stream.Dictionary;
        Width = dictionary.GetInt("Width", reader, 0);
        Height = dictionary.GetInt("Height", reader, 0);
        IsMask = reader.Resolve(dictionary.Get("ImageMask")) is PdfBoolean { Value: true };
        BitsPerComponent = IsMask ? 1 : dictionary.GetInt("BitsPerComponent", reader, 8);
        ColorSpace = reader.Resolve(dictionary.Get("ColorSpace")) switch
        {
            PdfName space => space.Value,
            PdfArray { Count: > 0 } array when reader.Resolve(array[0]) is PdfName family => family.Value,
            _ => null,
        };
        Filter = reader.Resolve(dictionary.Get("Filter")) switch
        {
            PdfName filter => filter.Value,
            PdfArray { Count: > 0 } filters when reader.Resolve(filters[^1]) is PdfName last => last.Value,
            _ => null,
        };
    }

    /// <summary>Its name in the page's resources.</summary>
    public string Name { get; }

    /// <summary>The number of its object, the same for every page that draws it; -1 when the stream is direct.</summary>
    public int ObjectNumber { get; }

    /// <summary>Its width in pixels.</summary>
    public int Width { get; }

    /// <summary>Its height in pixels.</summary>
    public int Height { get; }

    /// <summary>Bits per colour component: 1, 2, 4, 8 or 16.</summary>
    public int BitsPerComponent { get; }

    /// <summary>The colour space's name or family (<c>DeviceRGB</c>, <c>ICCBased</c>, <c>Indexed</c>…); null for a stencil mask or a JPEG 2000 image without one.</summary>
    public string? ColorSpace { get; }

    /// <summary>The last filter, which gives the image format: <c>DCTDecode</c> for JPEG, <c>JPXDecode</c> for JPEG 2000, <c>FlateDecode</c>…; null when none.</summary>
    public string? Filter { get; }

    /// <summary>Whether it is a stencil mask (<c>/ImageMask</c>), painted in the fill colour.</summary>
    public bool IsMask { get; }

    /// <summary>The four corners of the image on the page, in user space: its unit square under the drawing matrix.</summary>
    public PdfQuad Placement { get; }

    /// <summary>The rectangle that encloses <see cref="Placement"/>.</summary>
    public PdfRectangle Bounds { get; }

    /// <summary>
    /// The extension of the file <see cref="ToFile"/> writes: <c>jpg</c> for JPEG, <c>jp2</c> for JPEG 2000, <c>png</c>
    /// for gray, RGB or indexed images of 1 to 16 bits; null for the others (CMYK, Lab, CCITT, JBIG2), whose
    /// <see cref="GetSamples"/> stay available.
    /// </summary>
    public string? FileExtension => Filter switch
    {
        "DCTDecode" or "DCT" => "jpg",
        "JPXDecode" => "jp2",
        "CCITTFaxDecode" or "CCF" or "JBIG2Decode" => null,
        _ => PngLayout() is not null ? "png" : null,
    };

    /// <summary>
    /// The image as a file of <see cref="FileExtension"/>: the JPEG or JPEG 2000 data as stored, or a PNG made from the
    /// samples. A soft mask or a <c>/Decode</c> array is not applied.
    /// </summary>
    /// <returns>The file's bytes.</returns>
    /// <exception cref="NotSupportedException"><see cref="FileExtension"/> is null.</exception>
    /// <exception cref="PdfException">The image data cannot be decoded.</exception>
    public byte[] ToFile()
    {
        switch (FileExtension)
        {
            case "jpg" or "jp2":
                return _reader.DecodeStream(_stream);
            case "png":
                var (colorType, channels, palette) = PngLayout()!.Value;
                return Png.Encode(Width, Height, BitsPerComponent, colorType, channels, palette, GetSamples());
            default:
                throw new NotSupportedException($"An image of colour space {ColorSpace ?? "none"} with filter {Filter ?? "none"} is not written as a file here: read its samples.");
        }
    }

    /// <summary>
    /// The samples, decoded but for image codecs: rows of <see cref="Width"/> pixels, each row padded to a whole byte.
    /// For JPEG, JPEG 2000, CCITT and JBIG2 data, the encoded bytes.
    /// </summary>
    /// <returns>The bytes.</returns>
    /// <exception cref="PdfException">The data cannot be decoded.</exception>
    public byte[] GetSamples() => _reader.DecodeStream(_stream);

    /// <summary>The PNG colour type, channels and palette for this image; null when PNG cannot hold it as stored.</summary>
    private (byte ColorType, int Channels, byte[]? Palette)? PngLayout()
    {
        if (Width <= 0 || Height <= 0 || BitsPerComponent is not (1 or 2 or 4 or 8 or 16))
        {
            return null;
        }

        if (IsMask)
        {
            return (0, 1, null);
        }

        var space = _reader.Resolve(_stream.Dictionary.Get("ColorSpace"));
        var channels = Channels(space);
        if (channels is 1 or 3)
        {
            return channels == 1 || BitsPerComponent >= 8 ? ((byte)(channels == 1 ? 0 : 2), channels, null) : null;
        }

        // Indexed with a gray or RGB base: a palette, for 1 to 8 bits.
        if (space is PdfArray { Count: 4 } indexed && _reader.Resolve(indexed[0]) is PdfName { Value: "Indexed" or "I" } && BitsPerComponent <= 8
            && Channels(_reader.Resolve(indexed[1])) is var baseChannels && baseChannels is 1 or 3)
        {
            var lookup = _reader.Resolve(indexed[3]) switch
            {
                PdfString text => text.Bytes.ToArray(),
                PdfStream stream => _reader.DecodeStream(stream),
                _ => null,
            };
            var count = Math.Min(_reader.Resolve(indexed[2]) is PdfNumber high ? (int)high.Value + 1 : 0, 1 << BitsPerComponent);
            if (lookup is null || count <= 0 || lookup.Length < count * baseChannels)
            {
                return null;
            }

            var palette = new byte[count * 3];
            for (var i = 0; i < count; i++)
            {
                for (var c = 0; c < 3; c++)
                {
                    palette[(i * 3) + c] = lookup[(i * baseChannels) + (baseChannels == 1 ? 0 : c)];
                }
            }

            return (3, 1, palette);
        }

        return null;
    }

    /// <summary>1 for gray, 3 for RGB (device, calibrated or ICC with that many components); 0 otherwise.</summary>
    private int Channels(PdfObject space) => space switch
    {
        PdfName { Value: "DeviceGray" or "G" or "CalGray" } => 1,
        PdfName { Value: "DeviceRGB" or "RGB" } => 3,
        PdfArray { Count: > 0 } array when _reader.Resolve(array[0]) is PdfName family => family.Value switch
        {
            "CalGray" => 1,
            "CalRGB" => 3,
            "ICCBased" when array.Count > 1 && _reader.Resolve(array[1]) is PdfStream profile && profile.Dictionary.GetInt("N", _reader, 0) is 1 or 3 => profile.Dictionary.GetInt("N", _reader, 0),
            _ => 0,
        },
        _ => 0,
    };

    /// <summary>A PNG writer for samples stored as PDF stores them: rows of whole bytes, big-endian 16-bit samples.</summary>
    private static class Png
    {
        private static readonly uint[] CrcTable = MakeCrcTable();

        public static byte[] Encode(int width, int height, int bits, byte colorType, int channels, byte[]? palette, byte[] samples)
        {
            var rowBytes = ((width * channels * bits) + 7) / 8;
            var raw = new byte[(rowBytes + 1) * height];
            for (var y = 0; y < height; y++)
            {
                // Filter type 0 (None) before each row; a short image is padded with zeros.
                var from = y * rowBytes;
                if (from < samples.Length)
                {
                    samples.AsSpan(from, Math.Min(rowBytes, samples.Length - from)).CopyTo(raw.AsSpan((y * (rowBytes + 1)) + 1));
                }
            }

            using var output = new MemoryStream();
            output.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]);
            var header = new byte[13];
            BinaryPrimitives.WriteInt32BigEndian(header, width);
            BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
            header[8] = (byte)bits;
            header[9] = colorType;
            Chunk(output, "IHDR"u8, header);
            if (palette is not null)
            {
                Chunk(output, "PLTE"u8, palette);
            }

            Chunk(output, "IDAT"u8, Writing.DocumentWriter.Deflate(raw));
            Chunk(output, "IEND"u8, []);
            return output.ToArray();
        }

        private static void Chunk(Stream output, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
        {
            Span<byte> number = stackalloc byte[4];
            BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
            output.Write(number);
            output.Write(type);
            output.Write(data);
            var crc = Crc(0xFFFFFFFF, type);
            crc = Crc(crc, data) ^ 0xFFFFFFFF;
            BinaryPrimitives.WriteUInt32BigEndian(number, crc);
            output.Write(number);
        }

        private static uint Crc(uint crc, ReadOnlySpan<byte> data)
        {
            foreach (var b in data)
            {
                crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
            }

            return crc;
        }

        private static uint[] MakeCrcTable()
        {
            var table = new uint[256];
            for (uint n = 0; n < 256; n++)
            {
                var c = n;
                for (var k = 0; k < 8; k++)
                {
                    c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
                }

                table[n] = c;
            }

            return table;
        }
    }
}
