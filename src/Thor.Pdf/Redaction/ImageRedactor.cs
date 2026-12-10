// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Thor.Pdf.Document;
using Thor.Pdf.Geometry;
using Thor.Pdf.Model;

namespace Thor.Pdf.Redaction;

/// <summary>What redacting an image gave.</summary>
internal enum ImageRedaction
{
    /// <summary>No pixel lies under an area: the image stays.</summary>
    Unchanged,

    /// <summary>A copy without the pixels under the areas replaces it.</summary>
    Replaced,

    /// <summary>The image cannot be decoded: it goes whole.</summary>
    Dropped,
}

/// <summary>
/// Clears the samples of an image XObject (ISO 32000-1, 8.9.5) whose pixel lies under an area, in a copy stored with
/// Flate. Its soft mask and stencil mask are cleared the same way. Baseline JPEG is decoded and stored again with Flate,
/// cut. Images that cannot be decoded here (progressive JPEG, JPEG 2000, JBIG2, CCITT, or broken data) are not cut:
/// they go whole.
/// </summary>
internal static class ImageRedactor
{
    /// <summary>
    /// Redacts <paramref name="image"/>, drawn through <paramref name="ctm"/> onto its unit square, its colour space
    /// named in <paramref name="resources"/> if it is not given. <paramref name="isMask"/> is true for a soft or
    /// stencil mask, whose own masks are ignored (11.6.5.2): that also stops a mask that refers to itself.
    /// </summary>
    public static (ImageRedaction Result, PdfReference? Replacement) Redact(RedactionContext context, PdfStream image, Matrix ctm, PdfDictionary resources, bool isMask = false)
    {
        var document = context.Document;
        var dictionary = image.Dictionary;
        var stencil = document.Resolve(dictionary["ImageMask"]) is PdfBoolean { Value: true };
        var width = Integer(document, dictionary["Width"]);
        var height = Integer(document, dictionary["Height"]);
        var bits = stencil ? 1 : Integer(document, dictionary["BitsPerComponent"]);
        var components = stencil ? 1 : Components(document, dictionary["ColorSpace"], resources, 0);
        if (width is <= 0 or > 1 << 20 || height is <= 0 or > 1 << 20 || bits is not (1 or 2 or 4 or 8 or 16) || components is <= 0 or > 32
            || RedactionContext.Invert(ctm) is not { } inverse)
        {
            return (ImageRedaction.Dropped, null);
        }

        // Decoding stops at an image codec and gives its data still encoded: those images cannot be cut here.
        var filters = document.Resolve(dictionary["Filter"]) switch
        {
            PdfName single => [single],
            PdfArray array => array.Select(document.Resolve).ToArray(),
            _ => [],
        };
        var jpeg = filters.Length > 0 && filters[^1] is PdfName { Value: "DCTDecode" or "DCT" };
        if (filters.Take(filters.Length - (jpeg ? 1 : 0)).Any(filter => filter is not PdfName { Value: "FlateDecode" or "Fl" or "LZWDecode" or "LZW" or "ASCIIHexDecode" or "AHx" or "ASCII85Decode" or "A85" or "RunLengthDecode" or "RL" }))
        {
            return (ImageRedaction.Dropped, null);
        }

        byte[] data;
        try
        {
            data = image.GetData();
        }
        catch (PdfException ex) when (ex is not PdfLimitExceededException)
        {
            return (ImageRedaction.Dropped, null);
        }


        if (jpeg)
        {
            // Decoding stops at DCTDecode: the bytes are the JPEG, decoded here when it is baseline.
            var parameters = document.Resolve(dictionary["DecodeParms"]) switch
            {
                PdfDictionary one => one,
                PdfArray { Count: > 0 } list => document.Resolve(list[^1]) as PdfDictionary,
                _ => null,
            };
            int? transform = document.Resolve(parameters?["ColorTransform"]) is PdfNumber t ? (int)t.Value : null;
            if (stencil || bits != 8 || Filters.JpegDecoder.Decode(data, transform, 1L << 31) is not { } decoded
                || decoded.Width != width || decoded.Height != height || decoded.Components != components)
            {
                return (ImageRedaction.Dropped, null);
            }

            data = decoded.Samples;

        }

        var stride = (((long)width * components * bits) + 7) / 8;
        if (data.LongLength < stride * height)
        {
            return (ImageRedaction.Dropped, null);
        }

        var cleared = Clear(context, data, width, height, components * bits, (int)stride, ctm, inverse);
        var copy = new PdfStream();
        foreach (var (key, value) in dictionary)
        {
            // Alternate versions and OPI proxies would show the image as it was.
            if (key is not ("Length" or "Filter" or "DecodeParms" or "DL" or "SMask" or "Mask" or "Alternates" or "OPI"))
            {
                copy.Dictionary[key] = value;
            }
        }

        var masksChanged = false;
        foreach (var key in isMask ? [] : (ReadOnlySpan<string>)["SMask", "Mask"])
        {
            var entry = dictionary[key];
            if (document.Resolve(entry) is PdfStream mask)
            {
                // A mask may show the shape of what the image shows: it is cut the same way, or goes.
                var (result, replacement) = Redact(context, mask, ctm, resources, isMask: true);
                masksChanged |= result != ImageRedaction.Unchanged;
                if (result != ImageRedaction.Dropped)
                {
                    copy.Dictionary[key] = replacement ?? entry!;
                }
            }
            else if (entry is not null)
            {
                copy.Dictionary[key] = entry; // A colour key mask: ranges of colours, no pixels.
            }
        }

        if (!cleared && !masksChanged)
        {
            return (ImageRedaction.Unchanged, null);
        }

        copy.SetData(data, document.CompressionLevel);
        return (ImageRedaction.Replaced, document.AddObject(copy));
    }

    /// <summary>Clears every pixel whose cell overlaps an area; true when one was.</summary>
    private static bool Clear(RedactionContext context, byte[] data, int width, int height, int bitsPerPixel, int stride, Matrix ctm, Matrix inverse)
    {
        var cleared = false;
        foreach (var area in context.Areas)
        {
            // The area in the unit square, then in pixels: row 0 is the top of the image (8.9.5.1).
            var unit = RedactionContext.Bounds(inverse, area.Left, area.Bottom, area.Right, area.Top);
            var firstColumn = (int)Math.Clamp(Math.Floor(unit.Left * width), 0, width);
            var lastColumn = (int)Math.Clamp(Math.Ceiling(unit.Right * width), 0, width);
            var firstRow = (int)Math.Clamp(Math.Floor((1 - unit.Top) * height), 0, height);
            var lastRow = (int)Math.Clamp(Math.Ceiling((1 - unit.Bottom) * height), 0, height);
            for (var row = firstRow; row < lastRow; row++)
            {
                for (var column = firstColumn; column < lastColumn; column++)
                {
                    var cell = RedactionContext.Bounds(ctm, (double)column / width, 1 - ((double)(row + 1) / height), (double)(column + 1) / width, 1 - ((double)row / height));
                    if (context.Hits(cell))
                    {
                        ClearPixel(data, ((long)row * stride * 8) + ((long)column * bitsPerPixel), bitsPerPixel);
                        cleared = true;
                    }
                }
            }
        }

        return cleared;
    }

    private static void ClearPixel(byte[] data, long bit, int bits)
    {
        if (bit % 8 == 0 && bits % 8 == 0)
        {
            Array.Clear(data, (int)(bit / 8), bits / 8);
            return;
        }

        for (var i = bit; i < bit + bits; i++)
        {
            data[i / 8] &= (byte)~(0x80 >> (int)(i % 8));
        }
    }

    /// <summary>The number of colour components of a colour space (8.6); 0 when it is not known.</summary>
    private static int Components(PdfDocument document, PdfObject? value, PdfDictionary resources, int depth)
    {
        if (depth > 4)
        {
            return 0;
        }

        switch (document.Resolve(value))
        {
            case PdfName { Value: "DeviceGray" or "G" or "CalGray" }:
                return 1;
            case PdfName { Value: "DeviceRGB" or "RGB" or "CalRGB" or "Lab" }:
                return 3;
            case PdfName { Value: "DeviceCMYK" or "CMYK" }:
                return 4;
            case PdfName name:
                var spaces = document.Resolve(resources["ColorSpace"]) as PdfDictionary;
                return Components(document, spaces?[name.Value], resources, depth + 1);
            case PdfArray { Count: > 0 } array:
                return (document.Resolve(array[0]) as PdfName)?.Value switch
                {
                    "Indexed" or "I" or "Separation" => 1,
                    "CalGray" => 1,
                    "CalRGB" or "Lab" => 3,
                    "ICCBased" when array.Count > 1 && document.Resolve(array[1]) is PdfStream profile => Integer(document, profile.Dictionary["N"]),
                    "DeviceN" when array.Count > 1 && document.Resolve(array[1]) is PdfArray names => names.Count,
                    _ => 0,
                };
            default:
                return 0;
        }
    }

    private static int Integer(PdfDocument document, PdfObject? value) =>
        document.Resolve(value) is PdfNumber { Value: >= int.MinValue and <= int.MaxValue } number ? (int)number.Value : 0;
}
