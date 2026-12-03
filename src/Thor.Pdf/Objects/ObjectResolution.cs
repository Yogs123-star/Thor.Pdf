// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

namespace Thor.Pdf.Objects;

/// <summary>Turns indirect references into the objects they point to.</summary>
internal interface IPdfObjectResolver
{
    /// <summary>Returns the direct object, following references. Missing objects resolve to <see cref="PdfNull"/>.</summary>
    PdfObject Resolve(PdfObject? value);
}

/// <summary>A resolver for objects that contain no indirect references, such as content stream operands.</summary>
internal sealed class DirectObjectResolver : IPdfObjectResolver
{
    public static readonly DirectObjectResolver Instance = new();

    private DirectObjectResolver()
    {
    }

    public PdfObject Resolve(PdfObject? value) => value is null or PdfReference ? PdfNull.Instance : value;
}

/// <summary>Typed accessors that resolve references on the way.</summary>
internal static class PdfObjectAccess
{
    public static PdfDictionary? GetDictionary(this PdfDictionary dictionary, string key, IPdfObjectResolver resolver) =>
        resolver.Resolve(dictionary.Get(key)) switch
        {
            PdfDictionary d => d,
            PdfStream s => s.Dictionary,
            _ => null,
        };

    public static PdfArray? GetArray(this PdfDictionary dictionary, string key, IPdfObjectResolver resolver) =>
        resolver.Resolve(dictionary.Get(key)) as PdfArray;

    public static PdfStream? GetStream(this PdfDictionary dictionary, string key, IPdfObjectResolver resolver) =>
        resolver.Resolve(dictionary.Get(key)) as PdfStream;

    public static string? GetName(this PdfDictionary dictionary, string key, IPdfObjectResolver resolver) =>
        (resolver.Resolve(dictionary.Get(key)) as PdfName)?.Value;

    public static double? GetNumber(this PdfDictionary dictionary, string key, IPdfObjectResolver resolver) =>
        (resolver.Resolve(dictionary.Get(key)) as PdfNumber)?.Value;

    public static double GetNumber(this PdfDictionary dictionary, string key, IPdfObjectResolver resolver, double fallback) =>
        dictionary.GetNumber(key, resolver) ?? fallback;

    public static int GetInt(this PdfDictionary dictionary, string key, IPdfObjectResolver resolver, int fallback) =>
        resolver.Resolve(dictionary.Get(key)) is PdfNumber number ? number.IntValue : fallback;

    public static double[]? ToNumbers(this PdfArray? array, IPdfObjectResolver resolver)
    {
        if (array is null)
        {
            return null;
        }

        var values = new double[array.Count];
        for (var i = 0; i < array.Count; i++)
        {
            if (resolver.Resolve(array[i]) is not PdfNumber number)
            {
                return null;
            }

            values[i] = number.Value;
        }

        return values;
    }

    /// <summary>Returns the dictionary of a dictionary or a stream.</summary>
    public static PdfDictionary? AsDictionary(this PdfObject value) => value switch
    {
        PdfDictionary d => d,
        PdfStream s => s.Dictionary,
        _ => null,
    };
}
