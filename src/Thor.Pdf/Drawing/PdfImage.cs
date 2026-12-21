// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Buffers.Binary;
using Thor.Pdf.Document;
using Thor.Pdf.Model;

namespace Thor.Pdf.Drawing;

/// <summary>
/// A JPEG, PNG, WebP, TIFF, BMP or GIF image to draw with <see cref="PdfCanvas.DrawImage"/>, read once and added to each document that draws it
/// as one image XObject (ISO 32000-1, 8.9), however many times and pages it is drawn on.
/// <para>
/// A JPEG is copied as it is, under /DCTDecode: baseline or progressive Huffman coding, 8 bits per sample, in grey, RGB or
/// CMYK (a CMYK JPEG with an Adobe marker is taken as inverted, as Photoshop writes it); extended sequential 8-bit
/// frames are taken too. A PNG is decoded, every colour
/// type, bit depth and Adam7 interlacing, and its samples are written again with Flate; its alpha channel, or the alpha
/// of its palette, becomes a soft mask (/SMask, PDF 1.4) and a single transparent colour a colour key mask (/Mask).
/// An ICC profile (JPEG APP2, PNG iCCP, WebP ICCP) of the image's colour kind is embedded, the image drawn under it
/// (/ICCBased); the gamma of a PNG without profile nor sRGB chunk (gAMA) is applied to its samples, for a display
/// gamma of 2.2. An EXIF orientation (JPEG APP1, PNG eXIf, WebP EXIF) is applied when the image is drawn:
/// <see cref="Width"/> and <see cref="Height"/> are those of the image shown upright.
/// A TIFF (its first image), a BMP or a GIF (its first frame) is decoded and written again with Flate, as a PNG is: a
/// TIFF in strips or tiles, bilevel, grey, palette, RGB or CMYK, uncompressed or compressed with PackBits, LZW, Deflate or
/// CCITT Group 3 or 4 (a bilevel scan stays one bit a pixel); a BMP of 1 to 32 bits, RLE included; a GIF interlaced or
/// not. Their alpha, or the transparent colour of a GIF, becomes a soft mask; a TIFF keeps its ICC profile and orientation.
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
    private readonly int _pixelWidth;
    private readonly int _pixelHeight;
    private readonly byte[]? _profile;
    private readonly int _orientation;

    private PdfImage(int width, int height, Func<PdfDictionary> entries, byte[] data, bool isJpeg, byte[]? alpha = null, int alphaBits = 8, byte[]? profile = null, int orientation = 1)
    {
        (_pixelWidth, _pixelHeight) = (width, height);
        (Width, Height) = orientation >= 5 ? (height, width) : (width, height); // Orientations 5 to 8 turn the image a quarter.
        _profile = profile;
        _orientation = orientation;
        _entries = entries;
        _data = data;
        _isJpeg = isJpeg;
        _alpha = alpha;
        _alphaBits = alphaBits;
    }

    /// <summary>The width in pixels, of the image shown upright (its EXIF orientation applied).</summary>
    public int Width { get; }

    /// <summary>The height in pixels, of the image shown upright (its EXIF orientation applied).</summary>
    public int Height { get; }

    /// <summary>Whether the image is in DeviceCMYK, which PDF/A under an sRGB output intent refuses.</summary>
    internal bool IsCmyk => _entries()["ColorSpace"] is PdfName { Value: "DeviceCMYK" };

    /// <summary>
    /// The device colour space of the samples, which a PDF/A output intent of another kind refuses; null when they are
    /// drawn under their own ICC profile.
    /// </summary>
    internal PdfColorSpace? Space => _profile is not null ? null : _entries()["ColorSpace"] switch
    {
        PdfName { Value: "DeviceCMYK" } => PdfColorSpace.Cmyk,
        PdfName { Value: "DeviceRGB" } => PdfColorSpace.Rgb,
        PdfName { Value: "DeviceGray" } => PdfColorSpace.Gray,
        _ => null,
    };

    /// <summary>Reads a JPEG, PNG, WebP, TIFF, BMP or GIF image from a file; the format is told by its first bytes.</summary>
    /// <param name="path">The file.</param>
    /// <returns>The image.</returns>
    /// <exception cref="InvalidDataException">The file is a damaged image.</exception>
    /// <exception cref="PdfUnsupportedFeatureException">The file is of none of these formats, or of a kind of one not read here.</exception>
    /// <exception cref="PdfLimitExceededException">The decoded image would not fit in memory as one array.</exception>
    /// <exception cref="IOException">The file cannot be read.</exception>
    public static PdfImage FromFile(string path) => FromBytes(File.ReadAllBytes(path));

    /// <summary>Reads a JPEG, PNG, WebP, TIFF, BMP or GIF image from its bytes, which are copied; the format is told by its first bytes.</summary>
    /// <param name="data">The bytes of the image file.</param>
    /// <returns>The image.</returns>
    /// <exception cref="InvalidDataException">The bytes are a damaged image.</exception>
    /// <exception cref="PdfUnsupportedFeatureException">The bytes are of none of these formats, or of a kind of one not read here.</exception>
    /// <exception cref="PdfLimitExceededException">The decoded image would not fit in memory as one array.</exception>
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
            return new PdfImage(png.Width, png.Height, png.Entries, Deflate(png.Samples.Span), isJpeg: false, alpha, png.AlphaBits, png.Profile, png.Orientation);
        }

        if (data.Length >= 12 && data.StartsWith("RIFF"u8) && data[8..12].SequenceEqual("WEBP"u8))
        {
            var webp = WebpDecoder.Decode(data) ?? throw new InvalidDataException("The WebP image is damaged, or of a kind not read here.");
            var alpha = webp.Alpha is { } mask && !PngDecoder.Opaque(mask) ? Deflate(mask) : null;
            var (profile, orientation) = ImageMetadata.FromWebp(data);
            return new PdfImage(webp.Width, webp.Height, () => PngDecoder.Entries(new PdfName("DeviceRGB"), 8), Deflate(webp.Rgb), isJpeg: false, alpha, 8,
                profile is not null && ImageMetadata.IsProfileFor(profile, 3) ? profile : null, orientation);
        }

        var decoded = TiffDecoder.IsTiff(data) ? TiffDecoder.Decode(data)
            : BmpDecoder.IsBmp(data) ? BmpDecoder.Decode(data)
            : GifDecoder.IsGif(data) ? GifDecoder.Decode(data)
            : throw new PdfUnsupportedFeatureException("The image is neither a JPEG, a PNG, a WebP, a TIFF, a BMP nor a GIF file.");
        var space = decoded.ColorSpace;
        return new PdfImage(decoded.Width, decoded.Height, () => PngDecoder.Entries(new PdfName(space), decoded.BitsPerComponent), Deflate(decoded.Samples), isJpeg: false,
            decoded.Alpha is { } opacity && !PngDecoder.Opaque(opacity) ? Deflate(opacity) : null, 8, decoded.Profile, decoded.Orientation);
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
        if (_profile is not null)
        {
            image.Dictionary["ColorSpace"] = UnderProfile(document, image.Dictionary["ColorSpace"]!);
        }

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

    /// <summary>
    /// <paramref name="space"/> with its device colour space, or the base of an indexed one, replaced by the image's
    /// ICC profile (ISO 32000-1, 8.6.5.5), the device space its alternate.
    /// </summary>
    private PdfArray UnderProfile(PdfDocument document, PdfObject space)
    {
        if (space is PdfArray { Count: 4 } indexed && indexed[0] is PdfName { Value: "Indexed" })
        {
            return new PdfArray([indexed[0], UnderProfile(document, indexed[1]), indexed[2], indexed[3]]);
        }

        var device = (PdfName)space;
        var profile = new PdfStream();
        profile.Dictionary["N"] = new PdfNumber(device.Value switch { "DeviceGray" => 1, "DeviceCMYK" => 4, _ => 3 });
        profile.Dictionary["Alternate"] = device;
        profile.SetData(_profile, document.CompressionLevel);
        return new PdfArray([new PdfName("ICCBased"), document.AddObject(profile)]);
    }

    /// <summary>
    /// The matrix that draws the image, upright, into the box at (<paramref name="x"/>, <paramref name="y"/>) of
    /// <paramref name="width"/> by <paramref name="height"/>.
    /// </summary>
    internal double[] Placement(double x, double y, double width, double height)
    {
        var (a, b, c, d, e, f) = ImageMetadata.Upright(_orientation);
        return [a * width, b * height, c * width, d * height, (e * width) + x, (f * height) + y];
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
        entries["Width"] = new PdfNumber(_pixelWidth);
        entries["Height"] = new PdfNumber(_pixelHeight);
        return entries;
    }

    /// <summary>Reads the frame header of a JPEG (ITU-T T.81, B.2); the bytes themselves go in the file unchanged.</summary>
    private static PdfImage FromJpeg(ReadOnlySpan<byte> data)
    {
        var position = 2;
        var adobe = false;
        var orientation = 1;
        var profileChunks = new List<(int Number, int Count, byte[] Data)>();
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
            else if (marker == 0xE1 && segment.StartsWith("Exif\0\0"u8))
            {
                orientation = ImageMetadata.Orientation(segment[6..]);
            }
            else if (marker == 0xE2 && segment.Length > 14 && segment.StartsWith("ICC_PROFILE\0"u8))
            {
                profileChunks.Add((segment[12], segment[13], segment[14..].ToArray()));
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
        var profile = ImageMetadata.JoinJpegProfile(profileChunks);
        return new PdfImage(found.Width, found.Height, Entries, data.ToArray(), isJpeg: true,
            profile: profile is not null && ImageMetadata.IsProfileFor(profile, components) ? profile : null, orientation: orientation);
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
