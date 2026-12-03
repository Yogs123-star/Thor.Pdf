// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Diagnostics.CodeAnalysis;
using System.IO.Compression;

namespace Thor.Pdf.Model;

/// <summary>
/// A PDF stream: a dictionary and encoded bytes. Its /Length is written from the bytes when the document is saved.
/// </summary>
[SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix", Justification = "A PDF stream (ISO 32000-1, 7.3) is named so by the standard.")]
public sealed class PdfStream : PdfObject
{
    /// <summary>Creates an empty stream.</summary>
    public PdfStream()
        : this(new PdfDictionary(), ReadOnlyMemory<byte>.Empty, null, PdfOpenOptions.Default.MaxDecodedStreamBytes)
    {
    }

    internal PdfStream(PdfDictionary dictionary, ReadOnlyMemory<byte> rawData, Objects.IPdfObjectResolver? resolver, long maxDecodedBytes)
    {
        Dictionary = dictionary;
        RawData = rawData;
        Resolver = resolver;
        MaxDecodedBytes = maxDecodedBytes;
    }

    /// <summary>The stream dictionary: /Filter, /DecodeParms and the entries of the stream's own type.</summary>
    public PdfDictionary Dictionary { get; }

    /// <summary>The bytes as stored, before any filter is applied.</summary>
    public ReadOnlyMemory<byte> RawData { get; private set; }

    /// <summary>Resolves the references of the dictionary for decoding: the document's reader, or null for a new stream.</summary>
    internal Objects.IPdfObjectResolver? Resolver { get; }

    internal long MaxDecodedBytes { get; }

    /// <summary>Decodes the bytes through the filters of <see cref="Dictionary"/>.</summary>
    /// <returns>The decoded bytes.</returns>
    /// <exception cref="PdfException">The data cannot be decoded, or decodes past the document's size limit.</exception>
    public byte[] GetData()
    {
        var resolver = Resolver ?? Objects.DirectObjectResolver.Instance;
        var stream = (Objects.PdfStream)ModelConversion.ToInternal(this);
        return Filters.StreamDecoder.Decode(stream, resolver, MaxDecodedBytes);
    }

    /// <summary>
    /// Replaces the data. Compressed, it is stored with /Filter /FlateDecode; otherwise as given, without filter.
    /// Any earlier /Filter, /DecodeParms and /DL go.
    /// </summary>
    /// <param name="data">The decoded data.</param>
    /// <param name="compress">True to compress the data with Flate.</param>
    public void SetData(ReadOnlySpan<byte> data, bool compress = true)
    {
        if (compress)
        {
            SetData(data, CompressionLevel.Optimal);
            return;
        }

        Dictionary.Remove("Filter");
        Dictionary.Remove("DecodeParms");
        Dictionary.Remove("DL");
        SetRawData(data);
    }

    /// <summary>Replaces the data, compressed with Flate at <paramref name="level"/>, as <see cref="SetData(ReadOnlySpan{byte}, bool)"/> does.</summary>
    internal void SetData(ReadOnlySpan<byte> data, CompressionLevel level)
    {
        Dictionary.Remove("Filter");
        Dictionary.Remove("DecodeParms");
        Dictionary.Remove("DL");
        RawData = Writing.DocumentWriter.Deflate(data, level);
        Dictionary["Filter"] = new PdfName("FlateDecode");
    }

    /// <summary>Replaces the stored bytes, which must already be encoded as /Filter says. They are copied.</summary>
    /// <param name="rawData">The encoded bytes.</param>
    public void SetRawData(ReadOnlySpan<byte> rawData) => RawData = rawData.ToArray();
}
