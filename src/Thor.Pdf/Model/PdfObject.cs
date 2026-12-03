// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using System.Text;

namespace Thor.Pdf.Model;

/// <summary>
/// An object of a PDF file (ISO 32000-1, 7.3) that can be edited and saved. Get the objects of a document with
/// <see cref="Document.PdfDocument.GetObject"/>; arrays, dictionaries and streams are edited in place, the other objects
/// are immutable values. Objects are not thread-safe.
/// </summary>
public abstract class PdfObject
{
    private protected PdfObject()
    {
    }
}

/// <summary>The PDF null object. A dictionary entry whose value is null is the same as no entry.</summary>
public sealed class PdfNull : PdfObject
{
    /// <summary>The only instance.</summary>
    public static readonly PdfNull Instance = new();

    private PdfNull()
    {
    }

    /// <inheritdoc/>
    public override string ToString() => "null";
}

/// <summary>A PDF boolean.</summary>
public sealed class PdfBoolean : PdfObject
{
    /// <summary>The value true.</summary>
    public static readonly PdfBoolean True = new(true);

    /// <summary>The value false.</summary>
    public static readonly PdfBoolean False = new(false);

    private PdfBoolean(bool value) => Value = value;

    /// <summary>The value.</summary>
    public bool Value { get; }

    /// <summary>Returns <see cref="True"/> or <see cref="False"/>.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The boolean object.</returns>
    public static PdfBoolean From(bool value) => value ? True : False;

    /// <inheritdoc/>
    public override string ToString() => Value ? "true" : "false";
}

/// <summary>A PDF integer or real number. Numbers compare by value and kind.</summary>
public sealed class PdfNumber : PdfObject, IEquatable<PdfNumber>
{
    /// <summary>Creates an integer. It is held as a double: past 2^53 (far past what PDF readers handle), it is rounded.</summary>
    /// <param name="value">The value.</param>
    public PdfNumber(long value)
    {
        Value = value;
        IsInteger = true;
    }

    /// <summary>Creates a real number.</summary>
    /// <param name="value">The value, which must be finite.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is NaN or infinite.</exception>
    public PdfNumber(double value)
    {
        if (!double.IsFinite(value))
        {
            throw new ArgumentOutOfRangeException(nameof(value), value, "A PDF number must be finite.");
        }

        Value = value;
    }

    internal PdfNumber(double value, bool isInteger)
    {
        Value = value;
        IsInteger = isInteger;
    }

    /// <summary>The value.</summary>
    public double Value { get; }

    /// <summary>True for an integer, false for a real number.</summary>
    public bool IsInteger { get; }

    /// <inheritdoc/>
    public bool Equals(PdfNumber? other) => other is not null && other.IsInteger == IsInteger && other.Value.Equals(Value);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is PdfNumber other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(Value, IsInteger);

    /// <inheritdoc/>
    public override string ToString() => Value.ToString(CultureInfo.InvariantCulture);
}

/// <summary>A PDF name such as <c>/Type</c>, without its slash. Names compare by value, case-sensitively.</summary>
public sealed class PdfName : PdfObject, IEquatable<PdfName>
{
    /// <summary>Creates a name.</summary>
    /// <param name="value">The name without its slash. Each character stands for one byte, so none may be above U+00FF.</param>
    /// <exception cref="ArgumentException"><paramref name="value"/> has a character above U+00FF.</exception>
    public PdfName(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        ThrowIfNotLatin1(value, nameof(value));
        Value = value;
    }

    /// <summary>The name without its slash.</summary>
    public string Value { get; }

    /// <inheritdoc/>
    public bool Equals(PdfName? other) => other is not null && string.Equals(other.Value, Value, StringComparison.Ordinal);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is PdfName other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Value);

    /// <inheritdoc/>
    public override string ToString() => "/" + Value;

    internal static void ThrowIfNotLatin1(string value, string parameter)
    {
        if (value.AsSpan().ContainsAnyExceptInRange('\0', 'ÿ'))
        {
            throw new ArgumentException("A PDF name is made of bytes: no character may be above U+00FF.", parameter);
        }
    }
}

/// <summary>A PDF string: bytes, written literally or in hexadecimal. Strings are immutable.</summary>
public sealed class PdfString : PdfObject
{
    private readonly byte[] _bytes;

    /// <summary>
    /// Creates a text string (ISO 32000-1, 7.9.2.2): plain bytes when the text is printable ASCII, tabs and line ends,
    /// otherwise UTF-16BE with its byte order mark.
    /// </summary>
    /// <param name="text">The text.</param>
    public PdfString(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        _bytes = IsPlainAscii(text)
            ? Encoding.ASCII.GetBytes(text)
            : [0xFE, 0xFF, .. Encoding.BigEndianUnicode.GetBytes(text)];
    }

    /// <summary>Creates a string from its bytes, which are copied.</summary>
    /// <param name="bytes">The bytes.</param>
    /// <param name="isHex">True to write the string in hexadecimal.</param>
    public PdfString(ReadOnlySpan<byte> bytes, bool isHex = false)
    {
        _bytes = bytes.ToArray();
        IsHex = isHex;
    }

    /// <summary>The bytes of the string.</summary>
    public ReadOnlySpan<byte> Bytes => _bytes;

    /// <summary>True when the string is written in hexadecimal.</summary>
    public bool IsHex { get; }

    /// <summary>The bytes read as a PDF text string: UTF-16BE or UTF-8 with a byte order mark, else PDFDocEncoding.</summary>
    public string Text => Objects.TextStrings.Decode(_bytes);

    /// <inheritdoc/>
    public override string ToString() => Text;

    internal byte[] RawBytes => _bytes;

    private static bool IsPlainAscii(string text)
    {
        foreach (var c in text)
        {
            if (c is not ((>= ' ' and <= '~') or '\t' or '\n' or '\r'))
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>A reference to an indirect object, such as <c>12 0 R</c>. References compare by number and generation.</summary>
public sealed class PdfReference : PdfObject, IEquatable<PdfReference>
{
    /// <summary>Creates a reference.</summary>
    /// <param name="number">The object number, from 1.</param>
    /// <param name="generation">The generation number, from 0 to 65535.</param>
    /// <exception cref="ArgumentOutOfRangeException">A number is out of range.</exception>
    public PdfReference(int number, int generation)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(number);
        ArgumentOutOfRangeException.ThrowIfNegative(generation);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(generation, 65535);
        Number = number;
        Generation = generation;
    }

    /// <summary>The object number.</summary>
    public int Number { get; }

    /// <summary>The generation number.</summary>
    public int Generation { get; }

    /// <inheritdoc/>
    public bool Equals(PdfReference? other) => other is not null && other.Number == Number && other.Generation == Generation;

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is PdfReference other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(Number, Generation);

    /// <inheritdoc/>
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Number} {Generation} R");
}
