// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using Thor.Pdf.Objects;

namespace Thor.Pdf.Filters;

/// <summary>Applies the filters of a stream in order (ISO 32000-1, 7.4).</summary>
internal static class StreamDecoder
{
    private static readonly HashSet<string> ImageOnlyFilters = new(StringComparer.Ordinal)
    {
        "DCTDecode", "DCT", "JPXDecode", "CCITTFaxDecode", "CCF", "JBIG2Decode",
    };

    /// <summary>
    /// Decodes <paramref name="stream"/>. A last Flate filter without parameters may stop once
    /// <paramref name="prefixLength"/> bytes are out; every other filter decodes in full.
    /// </summary>
    public static byte[] Decode(PdfStream stream, IPdfObjectResolver resolver, long maxDecodedBytes, long prefixLength = long.MaxValue)
    {
        var filters = ReadFilters(stream.Dictionary, resolver);
        var parameters = ReadParameters(stream.Dictionary, resolver, filters.Count);

        // The raw data is copied only for a filter that needs an array of its own: Flate reads it in place (OPT-25).
        ReadOnlyMemory<byte> data = stream.RawData;
        byte[]? decoded = null;
        for (var i = 0; i < filters.Count; i++)
        {
            var name = filters[i];
            if (ImageOnlyFilters.Contains(name))
            {
                // Image codecs are not needed for text; leave the data encoded.
                return decoded ?? data.ToArray();
            }

            var prefix = i == filters.Count - 1 && parameters[i] is null ? prefixLength : long.MaxValue;
            decoded = name is "FlateDecode" or "Fl"
                ? PredictorDecoder.Apply(FlateDecoder.Decode(data, maxDecodedBytes, prefix), parameters[i], resolver)
                : Apply(name, decoded ?? data.ToArray(), parameters[i], resolver, maxDecodedBytes);
            data = decoded;
        }

        return decoded ?? data.ToArray();
    }

    private static byte[] Apply(string name, byte[] data, PdfDictionary? parameters, IPdfObjectResolver resolver, long maxDecodedBytes)
    {
        switch (name)
        {
            case "LZWDecode" or "LZW":
                var earlyChange = parameters?.GetInt("EarlyChange", resolver, 1) ?? 1;
                return PredictorDecoder.Apply(LzwDecoder.Decode(data, earlyChange != 0, maxDecodedBytes), parameters, resolver);
            case "ASCIIHexDecode" or "AHx":
                return AsciiHexDecoder.Decode(data);
            case "ASCII85Decode" or "A85":
                return Ascii85Decoder.Decode(data);
            case "RunLengthDecode" or "RL":
                return RunLengthDecoder.Decode(data, maxDecodedBytes);
            case "Crypt":
                return data;
            default:
                throw new PdfUnsupportedFeatureException(string.Create(CultureInfo.InvariantCulture, $"The stream filter '{name}' is not supported."));
        }
    }

    private static List<string> ReadFilters(PdfDictionary dictionary, IPdfObjectResolver resolver)
    {
        var filter = resolver.Resolve(dictionary.Get("Filter") ?? dictionary.Get("F"));
        var names = new List<string>();
        switch (filter)
        {
            case PdfName name:
                names.Add(name.Value);
                break;
            case PdfArray array:
                foreach (var item in array)
                {
                    if (resolver.Resolve(item) is PdfName itemName)
                    {
                        names.Add(itemName.Value);
                    }
                }

                break;
        }

        return names;
    }

    private static PdfDictionary?[] ReadParameters(PdfDictionary dictionary, IPdfObjectResolver resolver, int count)
    {
        var result = new PdfDictionary?[count];
        var parameters = resolver.Resolve(dictionary.Get("DecodeParms") ?? dictionary.Get("DP"));
        if (parameters is PdfDictionary single && count > 0)
        {
            result[0] = single;
        }
        else if (parameters is PdfArray array)
        {
            for (var i = 0; i < count && i < array.Count; i++)
            {
                result[i] = resolver.Resolve(array[i]) as PdfDictionary;
            }
        }

        return result;
    }

    internal static void EnsureWithinLimit(long length, long maxDecodedBytes)
    {
        if (length > maxDecodedBytes)
        {
            throw new PdfLimitExceededException(string.Create(CultureInfo.InvariantCulture, $"A stream decodes to more than {maxDecodedBytes} bytes."));
        }
    }
}
