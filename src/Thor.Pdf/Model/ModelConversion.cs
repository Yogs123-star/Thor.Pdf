// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Cos = Thor.Pdf.Objects;

namespace Thor.Pdf.Model;

/// <summary>Copies between the immutable objects the reader shares and the editable public ones.</summary>
internal static class ModelConversion
{
    /// <summary>
    /// An editable copy of <paramref name="value"/>: arrays and dictionaries are copied, stream data is shared (it is
    /// replaced, never changed in place), references stay references.
    /// </summary>
    public static PdfObject ToPublic(Cos.PdfObject value, Cos.IPdfObjectResolver resolver, long maxDecodedBytes) => value switch
    {
        Cos.PdfBoolean boolean => PdfBoolean.From(boolean.Value),
        Cos.PdfNumber number => new PdfNumber(number.Value, number.IsInteger),
        Cos.PdfName name => new PdfName(name.Value),
        Cos.PdfString text => new PdfString(text.Bytes, text.IsHex),
        Cos.PdfArray array => new PdfArray(array.Select(item => ToPublic(item, resolver, maxDecodedBytes))),
        Cos.PdfDictionary dictionary => ToPublicDictionary(dictionary, resolver, maxDecodedBytes),
        Cos.PdfStream stream => new PdfStream(ToPublicDictionary(stream.Dictionary, resolver, maxDecodedBytes), stream.RawData, resolver, maxDecodedBytes),
        Cos.PdfReference reference when reference.Id.Number > 0 && reference.Id.Generation is >= 0 and <= 65535 =>
            new PdfReference(reference.Id.Number, reference.Id.Generation),

        // Null, a bare keyword of a damaged file, or a reference no object can have: all read as null.
        _ => PdfNull.Instance,
    };

    /// <summary>The immutable form of <paramref name="value"/>, for the writer and the decoder.</summary>
    /// <exception cref="InvalidOperationException">
    /// <paramref name="value"/> contains itself or is nested deeper than a reader reads, or holds a stream other than at its top.
    /// </exception>
    public static Cos.PdfObject ToInternal(PdfObject value)
    {
        var budget = MaxObjectsPerConversion;
        return ToInternal(value, depth: 0, ref budget);
    }

    /// <summary>
    /// The most objects one indirect object may expand to. An array holding the same array twice, nested 30 times, is
    /// small in memory but a billion objects once written: each use of a shared object is written in full.
    /// </summary>
    private const int MaxObjectsPerConversion = 4_000_000;

    private static PdfDictionary ToPublicDictionary(Cos.PdfDictionary dictionary, Cos.IPdfObjectResolver resolver, long maxDecodedBytes)
    {
        var copy = new PdfDictionary();
        foreach (var (key, entry) in dictionary.Entries)
        {
            copy[key] = ToPublic(entry, resolver, maxDecodedBytes);
        }

        return copy;
    }

    private static Cos.PdfObject ToInternal(PdfObject value, int depth, ref int budget)
    {
        if (--budget < 0)
        {
            throw new InvalidOperationException(
                $"An object expands to more than {MaxObjectsPerConversion} objects: objects used in several places are written in full each time.");
        }

        if (depth > Parsing.PdfObjectParser.MaxNestingDepth)
        {
            throw new InvalidOperationException(
                $"An object contains itself, or is nested deeper than {Parsing.PdfObjectParser.MaxNestingDepth} levels.");
        }

        switch (value)
        {
            case PdfNull:
                return Cos.PdfNull.Instance;
            case PdfBoolean boolean:
                return Cos.PdfBoolean.From(boolean.Value);
            case PdfNumber number:
                return new Cos.PdfNumber(number.Value, number.IsInteger);
            case PdfName name:
                return new Cos.PdfName(name.Value);
            case PdfString text:
                return new Cos.PdfString(text.RawBytes, text.IsHex);
            case PdfReference reference:
                return new Cos.PdfReference(new Cos.ObjectId(reference.Number, reference.Generation));
            case PdfArray array:
                var items = new Cos.PdfObject[array.Count];
                for (var i = 0; i < items.Length; i++)
                {
                    items[i] = ToInternal(array[i], depth + 1, ref budget);
                }

                return new Cos.PdfArray(items);
            case PdfDictionary dictionary:
                return ToInternalDictionary(dictionary, depth, ref budget);
            case PdfStream stream when depth == 0:
                return new Cos.PdfStream(ToInternalDictionary(stream.Dictionary, depth, ref budget), stream.RawData);
            case PdfStream:
                throw new InvalidOperationException("A stream must be an indirect object: add it with PdfDocument.Add and refer to it.");
            default:
                throw new InvalidOperationException($"Unknown PDF object type {value.GetType().Name}.");
        }
    }

    private static Cos.PdfDictionary ToInternalDictionary(PdfDictionary dictionary, int depth, ref int budget)
    {
        var entries = new Dictionary<string, Cos.PdfObject>(dictionary.Count, StringComparer.Ordinal);
        foreach (var (key, entry) in dictionary)
        {
            entries[key] = ToInternal(entry, depth + 1, ref budget);
        }

        return new Cos.PdfDictionary(entries);
    }
}
