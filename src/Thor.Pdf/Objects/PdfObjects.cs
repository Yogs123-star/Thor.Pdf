// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;

namespace Thor.Pdf.Objects;

/// <summary>Base of the immutable PDF object model (ISO 32000-1, 7.3).</summary>
internal abstract class PdfObject
{
    private protected PdfObject()
    {
    }
}

/// <summary>The PDF null object.</summary>
internal sealed class PdfNull : PdfObject
{
    public static readonly PdfNull Instance = new();

    private PdfNull()
    {
    }

    public override string ToString() => "null";
}

/// <summary>A PDF boolean.</summary>
internal sealed class PdfBoolean : PdfObject
{
    public static readonly PdfBoolean True = new(true);
    public static readonly PdfBoolean False = new(false);

    private PdfBoolean(bool value) => Value = value;

    public bool Value { get; }

    public static PdfBoolean From(bool value) => value ? True : False;

    public override string ToString() => Value ? "true" : "false";
}

/// <summary>A PDF integer or real number.</summary>
internal sealed class PdfNumber : PdfObject
{
    private const int SmallestShared = -1024;
    private const int LargestShared = 1023;

    /// <summary>Shared instances of the small integers, created on first use.</summary>
    private static readonly PdfNumber?[] SharedIntegers = new PdfNumber?[LargestShared - SmallestShared + 1];

    public PdfNumber(double value, bool isInteger)
    {
        Value = value;
        IsInteger = isInteger;
    }

    /// <summary>
    /// An integer. Small ones, such as the kerning in <c>TJ</c> arrays and the widths of fonts, are shared instances:
    /// numbers are immutable and compared by value. -0 is not shared, so that its sign survives.
    /// </summary>
    public static PdfNumber Integer(double value)
    {
        if (value is < SmallestShared or > LargestShared || value != Math.Floor(value) || (value == 0 && double.IsNegative(value)))
        {
            return new PdfNumber(value, true);
        }

        ref var slot = ref SharedIntegers[(int)value - SmallestShared];
        if (Volatile.Read(ref slot) is { } shared)
        {
            return shared;
        }

        var created = new PdfNumber(value, true);
        return Interlocked.CompareExchange(ref slot, created, null) ?? created;
    }

    public double Value { get; }

    public bool IsInteger { get; }

    public int IntValue => Value switch
    {
        >= int.MaxValue => int.MaxValue,
        <= int.MinValue => int.MinValue,
        double.NaN => 0,
        _ => (int)Value,
    };

    public long LongValue => Value switch
    {
        >= long.MaxValue => long.MaxValue,
        <= long.MinValue => long.MinValue,
        double.NaN => 0,
        _ => (long)Value,
    };

    public override string ToString() => Value.ToString(CultureInfo.InvariantCulture);
}

/// <summary>A PDF name such as <c>/Type</c>. The value excludes the leading slash.</summary>
internal sealed class PdfName : PdfObject, IEquatable<PdfName>
{
    public PdfName(string value) => Value = value;

    public string Value { get; }

    public bool Equals(PdfName? other) => other is not null && string.Equals(Value, other.Value, StringComparison.Ordinal);

    public override bool Equals(object? obj) => obj is PdfName other && Equals(other);

    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Value);

    public override string ToString() => "/" + Value;
}

/// <summary>A PDF string: raw bytes, written either literally or in hexadecimal.</summary>
internal sealed class PdfString : PdfObject
{
    public PdfString(byte[] bytes, bool isHex)
    {
        Bytes = bytes;
        IsHex = isHex;
    }

    public byte[] Bytes { get; }

    public bool IsHex { get; }

    /// <summary>Decodes the string as a PDF text string (7.9.2.2): UTF-16BE or UTF-8 with a BOM, else PDFDocEncoding.</summary>
    public string ToTextString() => TextStrings.Decode(Bytes);

    public override string ToString() => ToTextString();
}

/// <summary>A PDF array.</summary>
internal sealed class PdfArray : PdfObject, IReadOnlyList<PdfObject>
{
    private readonly PdfObject[] _items;

    public PdfArray(PdfObject[] items) => _items = items;

    public int Count => _items.Length;

    public PdfObject this[int index] => _items[index];

    public IEnumerator<PdfObject> GetEnumerator() => ((IEnumerable<PdfObject>)_items).GetEnumerator();

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => _items.GetEnumerator();
}

/// <summary>A PDF dictionary. Keys are names without the leading slash.</summary>
internal sealed class PdfDictionary : PdfObject
{
    public static readonly PdfDictionary Empty = new(new Dictionary<string, PdfObject>(StringComparer.Ordinal));

    private readonly Dictionary<string, PdfObject> _entries;

    public PdfDictionary(Dictionary<string, PdfObject> entries) => _entries = entries;

    public IReadOnlyDictionary<string, PdfObject> Entries => _entries;

    public int Count => _entries.Count;

    public bool ContainsKey(string key) => _entries.ContainsKey(key);

    public PdfObject? Get(string key) => _entries.TryGetValue(key, out var value) ? value : null;
}

/// <summary>A PDF stream: a dictionary followed by encoded bytes.</summary>
internal sealed class PdfStream : PdfObject
{
    public PdfStream(PdfDictionary dictionary, ReadOnlyMemory<byte> rawData)
    {
        Dictionary = dictionary;
        RawData = rawData;
    }

    public PdfDictionary Dictionary { get; }

    /// <summary>The bytes between <c>stream</c> and <c>endstream</c>, before any filter is applied.</summary>
    public ReadOnlyMemory<byte> RawData { get; }
}

/// <summary>Identifies an indirect object by number and generation.</summary>
internal readonly record struct ObjectId(int Number, int Generation)
{
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Number} {Generation} R");
}

/// <summary>An indirect reference such as <c>12 0 R</c>.</summary>
internal sealed class PdfReference : PdfObject
{
    public PdfReference(ObjectId id) => Id = id;

    public ObjectId Id { get; }

    public override string ToString() => Id.ToString();
}

/// <summary>A bare keyword met where an object was expected; content streams use it for operators.</summary>
internal sealed class PdfKeyword : PdfObject
{
    public PdfKeyword(string value) => Value = value;

    public string Value { get; }

    public override string ToString() => Value;
}
