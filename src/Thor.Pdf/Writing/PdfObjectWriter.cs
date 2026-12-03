// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Buffers;
using System.Globalization;
using System.Text;
using Thor.Pdf.Objects;

namespace Thor.Pdf.Writing;

/// <summary>Writes PDF objects in the syntax of ISO 32000-1, 7.3, so that the reader reads back the same objects.</summary>
internal static class PdfObjectWriter
{
    private static readonly SearchValues<byte> NameDelimiters = SearchValues.Create("#()<>[]{}/%"u8);

    /// <summary>The bytes of <paramref name="value"/>; tests use it. References are kept unless <paramref name="mapReference"/> maps them.</summary>
    public static byte[] ToBytes(PdfObject value, Func<ObjectId, PdfObject>? mapReference = null)
    {
        using var stream = new MemoryStream();
        using var output = new PdfOutput(stream);
        Write(output, value, mapReference ?? (id => new PdfReference(id)));
        output.Flush();
        return stream.ToArray();
    }

    /// <summary>
    /// Writes <paramref name="value"/> to <paramref name="output"/>. <paramref name="mapReference"/> gives what each
    /// reference becomes in the output: a reference, or null for an object left out.
    /// </summary>
    public static void Write(PdfOutput output, PdfObject value, Func<ObjectId, PdfObject> mapReference)
    {
        switch (value)
        {
            case PdfNull:
                output.Write("null");
                break;
            case PdfBoolean boolean:
                output.Write(boolean.Value ? "true" : "false");
                break;
            case PdfNumber number:
                WriteNumber(output, number);
                break;
            case PdfName name:
                WriteName(output, name.Value);
                break;
            case PdfString text:
                WriteString(output, text);
                break;
            case PdfArray array:
                output.Write((byte)'[');
                for (var i = 0; i < array.Count; i++)
                {
                    if (i > 0)
                    {
                        output.Write((byte)' ');
                    }

                    Write(output, array[i], mapReference);
                }

                output.Write((byte)']');
                break;
            case PdfDictionary dictionary:
                WriteDictionary(output, dictionary, mapReference, streamLength: null);
                break;
            case PdfStream stream:
                WriteDictionary(output, stream.Dictionary, mapReference, stream.RawData.Length);
                output.Write("\nstream\n"u8);
                output.Write(stream.RawData.Span);
                output.Write("\nendstream"u8);
                break;
            case PdfReference reference:
                var mapped = mapReference(reference.Id);
                if (mapped is PdfReference { Id: var id })
                {
                    Span<char> text = stackalloc char[32];
                    text.TryWrite(CultureInfo.InvariantCulture, $"{id.Number} {id.Generation} R", out var written);
                    output.WriteAscii(text[..written]);
                }
                else
                {
                    Write(output, mapped, mapReference);
                }

                break;
            case PdfKeyword:
                // Only a damaged file puts a bare keyword (a stray ] or word) where an object belongs: a reader takes it for nothing.
                output.Write("null");
                break;
            default:
                throw new ArgumentException($"Unknown PDF object type {value.GetType().Name}.", nameof(value));
        }
    }

    /// <summary>Writes a dictionary; a stream's one gets its exact /Length, direct, in place of whatever it held.</summary>
    private static void WriteDictionary(PdfOutput output, PdfDictionary dictionary, Func<ObjectId, PdfObject> mapReference, int? streamLength)
    {
        output.Write("<<"u8);
        var first = true;
        var lengthWritten = false;
        foreach (var (key, entry) in dictionary.Entries)
        {
            if (!first)
            {
                output.Write((byte)' ');
            }

            first = false;
            WriteName(output, key);
            output.Write((byte)' ');
            if (streamLength is { } length && key == "Length")
            {
                output.Write(length.ToString(CultureInfo.InvariantCulture));
                lengthWritten = true;
            }
            else
            {
                Write(output, entry, mapReference);
            }
        }

        if (streamLength is { } missing && !lengthWritten)
        {
            output.Write(string.Create(CultureInfo.InvariantCulture, $"{(first ? "" : " ")}/Length {missing}"));
        }

        output.Write(">>"u8);
    }

    private static void WriteNumber(PdfOutput output, PdfNumber number)
    {
        Span<char> text = stackalloc char[ShortNumberLength];
        if (TryFormatNumber(number.Value, number.IsInteger, text, out var written))
        {
            output.WriteAscii(text[..written]);
        }
        else
        {
            output.Write(FormatNumber(number));
        }
    }

    /// <summary>
    /// Appends <paramref name="value"/> to content as the writer writes a whole-or-real number, -0 as 0, rounded first
    /// to <paramref name="decimals"/> when given.
    /// </summary>
    internal static StringBuilder AppendNumber(this StringBuilder builder, double value, int? decimals = null)
    {
        if (decimals is { } kept)
        {
            value = Math.Round(value, kept, MidpointRounding.AwayFromZero);
        }

        value = value == 0 ? 0 : value;
        Span<char> text = stackalloc char[ShortNumberLength];
        return TryFormatNumber(value, isInteger: true, text, out var written)
            ? builder.Append(text[..written])
            : builder.Append(FormatNumber(new PdfNumber(value, isInteger: true)));
    }

    /// <summary>Room for the forms <see cref="TryFormatNumber"/> writes: up to 17 significant digits, a sign, a point and an added ".0".</summary>
    private const int ShortNumberLength = 32;

    /// <summary>
    /// Writes <paramref name="value"/> as <see cref="FormatNumber"/> does, without allocating, for every number but
    /// -0, one that is not finite and one whose shortest form has an exponent: false then, and nothing written.
    /// </summary>
    private static bool TryFormatNumber(double value, bool isInteger, Span<char> destination, out int written)
    {
        written = 0;
        if (!double.IsFinite(value) || (value == 0 && double.IsNegative(value)))
        {
            return false;
        }

        if (isInteger && Math.Abs(value) < 9e15 && value == Math.Floor(value))
        {
            return ((long)value).TryFormat(destination, out written, default, CultureInfo.InvariantCulture);
        }

        if (!value.TryFormat(destination, out written, "R", CultureInfo.InvariantCulture) || destination[..written].Contains('E'))
        {
            written = 0;
            return false;
        }

        if (!destination[..written].Contains('.'))
        {
            // A whole real keeps a point, so that it reads back as a real.
            ".0".CopyTo(destination[written..]);
            written += 2;
        }

        return true;
    }

    /// <summary>A number without an exponent, which PDF does not allow; reals read back to the same double.</summary>
    internal static string FormatNumber(PdfNumber number)
    {
        Span<char> text = stackalloc char[ShortNumberLength];
        if (TryFormatNumber(number.Value, number.IsInteger, text, out var written))
        {
            return new string(text[..written]);
        }

        var value = number.Value;
        if (!double.IsFinite(value))
        {
            return "0";
        }

        if (number.IsInteger && Math.Abs(value) < 9e15 && value == Math.Floor(value))
        {
            return value == 0 && double.IsNegative(value) ? "-0" : ((long)value).ToString(CultureInfo.InvariantCulture);
        }

        var shortest = value.ToString("R", CultureInfo.InvariantCulture);
        var exponentAt = shortest.IndexOf('E', StringComparison.Ordinal);
        if (exponentAt < 0)
        {
            // A whole real keeps a point, so that it reads back as a real.
            return shortest.Contains('.', StringComparison.Ordinal) ? shortest : shortest + ".0";
        }

        // The shortest form 1.5E-07 has one decimal in its significand: 1 + 7 decimals in fixed notation.
        var exponent = int.Parse(shortest.AsSpan(exponentAt + 1), CultureInfo.InvariantCulture);
        var point = shortest.IndexOf('.', StringComparison.Ordinal);
        var significandDecimals = point is >= 0 && point < exponentAt ? exponentAt - point - 1 : 0;
        var decimals = Math.Max(0, significandDecimals - exponent);
        var fixedPoint = value.ToString("F" + decimals.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        return decimals > 0 ? fixedPoint : fixedPoint + ".0";
    }

    /// <summary>A name with # escapes (7.3.5) for delimiters, whitespace, # and bytes outside printable ASCII.</summary>
    private static void WriteName(PdfOutput output, string value)
    {
        output.Write((byte)'/');
        foreach (var rune in value.EnumerateRunes())
        {
            var b = rune.Value <= 0xFF ? (byte)rune.Value : (byte)'?'; // One ? per character Latin-1 has not, as its encoder writes.
            if (b is < 0x21 or > 0x7E || NameDelimiters.Contains(b))
            {
                output.Write((byte)'#');
                output.Write((byte)HexDigit(b >> 4));
                output.Write((byte)HexDigit(b & 0xF));
            }
            else
            {
                output.Write(b);
            }
        }
    }

    /// <summary>
    /// A string, hexadecimal when it was read so. A literal string escapes parentheses and backslashes, and its line ends:
    /// a reader turns a raw CR or CR LF into LF (7.3.4.2). Other bytes, binary ones included, stay raw.
    /// </summary>
    private static void WriteString(PdfOutput output, PdfString text)
    {
        if (text.IsHex)
        {
            output.Write((byte)'<');
            foreach (var b in text.Bytes)
            {
                output.Write((byte)HexDigit(b >> 4));
                output.Write((byte)HexDigit(b & 0xF));
            }

            output.Write((byte)'>');
            return;
        }

        output.Write((byte)'(');
        foreach (var b in text.Bytes)
        {
            switch (b)
            {
                case (byte)'(' or (byte)')' or (byte)'\\':
                    output.Write((byte)'\\');
                    output.Write(b);
                    break;
                case (byte)'\r':
                    output.Write("\\r"u8);
                    break;
                case (byte)'\n':
                    output.Write("\\n"u8);
                    break;
                default:
                    output.Write(b);
                    break;
            }
        }

        output.Write((byte)')');
    }

    private static char HexDigit(int value) => (char)(value < 10 ? '0' + value : 'A' + value - 10);
}
