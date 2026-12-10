// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Buffers.Binary;
using Thor.Pdf.Document;
using Thor.Pdf.Model;

namespace Thor.Pdf.Drawing;

/// <summary>
/// A JPEG or PNG image to draw with <see cref="PdfCanvas.DrawImage"/>, read once and added to each document that draws it
/// as one image XObject (ISO 32000-1, 8.9), however many times and pages it is drawn on.
/// <para>
/// A JPEG is copied as it is, under /DCTDecode: baseline or progressive Huffman coding, 8 bits per sample, in grey, RGB or
/// CMYK (a CMYK JPEG with an Adobe marker is taken as inverted, as Photoshop writes it); extended sequential 8-bit
/// frames are taken too. An EXIF orientation is not applied: the image is drawn as its pixels are stored. A PNG is decoded, every colour
/// type, bit depth and Adam7 interlacing, and its samples are written again with Flate; its alpha channel, or the alpha
/// of its palette, becomes a soft mask (/SMask, PDF 1.4) and a single transparent colour a colour key mask (/Mask). The
/// gamma, colour profile and other ancillary chunks of a PNG are ignored: its samples are taken as device colours.
/// The version in the file header is not raised: a soft mask needs PDF 1.4 and 16-bit samples PDF 1.5. A PNG is held
/// compressed once read; decoding it takes about twice and a half its decoded size in memory at most, and an image whose
/// decoded samples, filter bytes or one-byte-a-pixel mask exceed the largest .NET array is refused.
/// </para>
/// </summary>
public sealed class PdfImage
{
    private readonly Func<PdfDictionary> _entries;
    private readonly byte[] _data;
    private readonly bool _isJpeg;
    private readonly byte[]? _alpha;
    private readonly int _alphaBits;

    private PdfImage(int width, int height, Func<PdfDictionary> entries, byte[] data, bool isJpeg, byte[]? alpha = null, int alphaBits = 8)
    {
        Width = width;
        Height = height;
        _entries = entries;
        _data = data;
        _isJpeg = isJpeg;
        _alpha = alpha;
        _alphaBits = alphaBits;
    }

    /// <summary>The width in pixels.</summary>
    public int Width { get; }

    /// <summary>The height in pixels.</summary>
    public int Height { get; }

    /// <summary>Whether the image is in DeviceCMYK, which PDF/A under an sRGB output intent refuses.</summary>
    internal bool IsCmyk => _entries()["ColorSpace"] is PdfName { Value: "DeviceCMYK" };

    /// <summary>The device colour space of the samples, which a PDF/A output intent of another kind refuses.</summary>
    internal PdfColorSpace? Space => _entries()["ColorSpace"] switch
    {
        PdfName { Value: "DeviceCMYK" } => PdfColorSpace.Cmyk,
        PdfName { Value: "DeviceRGB" } => PdfColorSpace.Rgb,
        PdfName { Value: "DeviceGray" } => PdfColorSpace.Gray,
        _ => null,
    };

    /// <summary>Reads a JPEG or PNG image from a file; the format is told by its first bytes.</summary>
    /// <param name="path">The file.</param>
    /// <returns>The image.</returns>
    /// <exception cref="InvalidDataException">The file is a damaged JPEG or PNG.</exception>
    /// <exception cref="PdfUnsupportedFeatureException">The file is neither JPEG nor PNG, or a kind of JPEG that PDF does not take.</exception>
    /// <exception cref="PdfLimitExceededException">The decoded PNG would not fit in memory as one array.</exception>
    /// <exception cref="IOException">The file cannot be read.</exception>
    public static PdfImage FromFile(string path) => FromBytes(File.ReadAllBytes(path));

    /// <summary>Reads a JPEG or PNG image from its bytes, which are copied; the format is told by its first bytes.</summary>
    /// <param name="data">The bytes of the image file.</param>
    /// <returns>The image.</returns>
    /// <exception cref="InvalidDataException">The bytes are a damaged JPEG or PNG.</exception>
    /// <exception cref="PdfUnsupportedFeatureException">The bytes are neither JPEG nor PNG, or a kind of JPEG that PDF does not take.</exception>
    /// <exception cref="PdfLimitExceededException">The decoded PNG would not fit in memory as one array.</exception>
    public static PdfImage FromBytes(ReadOnlySpan<byte> data)
    {
        if (data.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8]))
        {
            return FromJpeg(data);
        }

        if (data.StartsWith(PngDecoder.Signature))
        {
            var png = PngDecoder.Decode(data);
            // Compressed here, once for every document, rather than under a document's edit lock.
            var alpha = png.Alpha is null ? null : Deflate(png.Alpha);
            return new PdfImage(png.Width, png.Height, png.Entries, Deflate(png.Samples.Span), isJpeg: false, alpha, png.AlphaBits);
        }

        if (data.Length >= 12 && data.StartsWith("RIFF"u8) && data[8..12].SequenceEqual("WEBP"u8))
        {
            var webp = WebpDecoder.Decode(data) ?? throw new InvalidDataException("The WebP image is damaged, or of a kind not read here.");
            var alpha = webp.Alpha is { } mask && !PngDecoder.Opaque(mask) ? Deflate(mask) : null;
            return new PdfImage(webp.Width, webp.Height, () => PngDecoder.Entries(new PdfName("DeviceRGB"), 8), Deflate(webp.Rgb), isJpeg: false, alpha, 8);
        }

        throw new PdfUnsupportedFeatureException("The image is neither a JPEG, a PNG nor a WebP file.");
    }

    /// <summary>Adds the image, and its soft mask if it has one, to <paramref name="document"/>; returns the image's reference.</summary>
    internal PdfReference AddTo(PdfDocument document)
    {
        var image = new PdfStream();
        foreach (var (key, value) in Image(_entries()))
        {
            image.Dictionary[key] = value;
        }

        image.SetRawData(_data);
        image.Dictionary["Filter"] = new PdfName(_isJpeg ? "DCTDecode" : "FlateDecode");

        if (_alpha is not null)
        {
            var mask = new PdfStream();
            var entries = new PdfDictionary
            {
                ["ColorSpace"] = new PdfName("DeviceGray"),
                ["BitsPerComponent"] = new PdfNumber(_alphaBits),
            };
            foreach (var (key, value) in Image(entries))
            {
                mask.Dictionary[key] = value;
            }

            mask.SetRawData(_alpha);
            mask.Dictionary["Filter"] = new PdfName("FlateDecode");
            image.Dictionary["SMask"] = document.AddObject(mask);
        }

        return document.AddObject(image);
    }

    private static byte[] Deflate(ReadOnlySpan<byte> data)
    {
        var stream = new PdfStream();
        stream.SetData(data);
        return stream.RawData.ToArray();
    }

    private PdfDictionary Image(PdfDictionary entries)
    {
        entries["Type"] = new PdfName("XObject");
        entries["Subtype"] = new PdfName("Image");
        entries["Width"] = new PdfNumber(Width);
        entries["Height"] = new PdfNumber(Height);
        return entries;
    }

    /// <summary>Reads the frame header of a JPEG (ITU-T T.81, B.2); the bytes themselves go in the file unchanged.</summary>
    private static PdfImage FromJpeg(ReadOnlySpan<byte> data)
    {
        var position = 2;
        var adobe = false;
        (int Width, int Height, int Components)? frame = null;
        while (true)
        {
            if (position >= data.Length || data[position] != 0xFF)
            {
                throw new InvalidDataException("The JPEG has no marker where one is expected.");
            }

            while (position < data.Length && data[position] == 0xFF)
            {
                position++; // Fill bytes.
            }

            if (position >= data.Length)
            {
                throw new InvalidDataException("The JPEG ends inside a marker.");
            }

            var marker = data[position++];
            if (marker is 0x01 or (>= 0xD0 and <= 0xD7))
            {
                continue; // Markers without a segment.
            }

            if (marker is 0xDA or 0xD9)
            {
                break; // Start of scan or end of image: the headers are over.
            }

            if (position + 2 > data.Length)
            {
                throw new InvalidDataException("The JPEG ends inside a marker segment.");
            }

            var length = BinaryPrimitives.ReadUInt16BigEndian(data[position..]);
            if (length < 2 || position + length > data.Length)
            {
                throw new InvalidDataException("A JPEG marker segment has a wrong length.");
            }

            var segment = data.Slice(position + 2, length - 2);
            if (marker == 0xEE && segment.StartsWith("Adobe"u8))
            {
                adobe = true;
            }
            else if (marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC) && frame is null)
            {
                frame = Frame(marker, segment);
            }

            position += length;
        }

        if (frame is not { } found)
        {
            throw new InvalidDataException("The JPEG has no frame header.");
        }

        var components = found.Components;
        PdfDictionary Entries()
        {
            var entries = new PdfDictionary
            {
                ["ColorSpace"] = new PdfName(components switch { 1 => "DeviceGray", 3 => "DeviceRGB", _ => "DeviceCMYK" }),
                ["BitsPerComponent"] = new PdfNumber(8),
            };
            if (components == 4 && adobe)
            {
                entries["Decode"] = new PdfArray([.. Enumerable.Range(0, 8).Select(i => new PdfNumber(1 - (i % 2)))]);
            }

            return entries;
        }

        // The DCT filter reads an Adobe marker's colour transform itself (ISO 32000-1, table 13): no /DecodeParms needed.
        return new PdfImage(found.Width, found.Height, Entries, data.ToArray(), isJpeg: true);
    }

    private static (int Width, int Height, int Components) Frame(byte marker, ReadOnlySpan<byte> segment)
    {
        if (marker is not (0xC0 or 0xC1 or 0xC2))
        {
            throw new PdfUnsupportedFeatureException("Only Huffman-coded JPEG images (baseline, extended or progressive) can go in a PDF.");
        }

        if (segment.Length < 6)
        {
            throw new InvalidDataException("The JPEG frame header is too short.");
        }

        if (segment[0] != 8)
        {
            throw new PdfUnsupportedFeatureException($"The JPEG has {segment[0]} bits per sample; only 8 are supported.");
        }

        int height = BinaryPrimitives.ReadUInt16BigEndian(segment[1..]);
        int width = BinaryPrimitives.ReadUInt16BigEndian(segment[3..]);
        int components = segment[5];
        if (height == 0)
        {
            throw new PdfUnsupportedFeatureException("The JPEG gives its height after the first scan (DNL marker).");
        }

        if (width == 0)
        {
            throw new InvalidDataException("The JPEG is 0 pixels wide.");
        }

        return components is 1 or 3 or 4
            ? (width, height, components)
            : throw new PdfUnsupportedFeatureException($"The JPEG has {components} components; only 1, 3 and 4 are supported.");
    }
}
