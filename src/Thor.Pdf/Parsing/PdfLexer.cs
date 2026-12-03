// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Buffers;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace Thor.Pdf.Parsing;

/// <summary>Kinds of lexical tokens of the PDF syntax (ISO 32000-1, 7.2).</summary>
internal enum PdfTokenKind
{
    EndOfInput,
    Integer,
    Real,
    Name,
    LiteralString,
    HexString,
    ArrayStart,
    ArrayEnd,
    DictionaryStart,
    DictionaryEnd,
    ProcedureStart,
    ProcedureEnd,
    Keyword,
}

/// <summary>One lexical token. <see cref="Text"/> holds names and keywords, <see cref="Bytes"/> holds strings.</summary>
/// <remarks>
/// Shape fixed at lot A2 (OPT-04), which the content stream reader relies on and lexer work (OPT-07) keeps. It stays a
/// value type. <see cref="Kind"/>, <see cref="Offset"/>, <see cref="Text"/> (names and keywords) and
/// <see cref="Number"/> (integers and reals) keep their meaning. <see cref="Bytes"/> holds the decoded bytes of a
/// literal or hexadecimal string, exactly as long as the string, never shared nor changed once the token is made; how
/// the lexer builds them is free; only a string token from <see cref="PdfLexer.Next(List{byte})"/> has none, its bytes
/// being in the list given. Members may be added; removing one or changing its meaning means updating both.
/// </remarks>
internal readonly record struct PdfToken(PdfTokenKind Kind, int Offset, string? Text = null, double Number = 0, byte[]? Bytes = null)
{
    public bool IsKeyword(string keyword) => Kind == PdfTokenKind.Keyword && string.Equals(Text, keyword, StringComparison.Ordinal);
}

/// <summary>Splits PDF bytes into tokens. Lenient on malformed input, as real files often are.</summary>
internal sealed class PdfLexer
{
    /// <summary>The bytes that end a name (whitespace and delimiters), plus '#', which starts an escape.</summary>
    private static readonly SearchValues<byte> NameEnds = SearchValues.Create("\0\t\n\f\r ()<>[]{}/%#"u8);

    /// <summary>The bytes a literal string cannot be copied through: parentheses, backslash, carriage return.</summary>
    private static readonly SearchValues<byte> LiteralSpecials = SearchValues.Create("()\\\r"u8);

    /// <summary>The powers of ten that are exact doubles and that a real of at most 15 digits divides by.</summary>
    private static readonly double[] PowersOfTen = [1e0, 1e1, 1e2, 1e3, 1e4, 1e5, 1e6, 1e7, 1e8, 1e9, 1e10, 1e11, 1e12, 1e13, 1e14, 1e15];

    private readonly ReadOnlyMemory<byte> _data;

    public PdfLexer(ReadOnlyMemory<byte> data) => _data = data;

    public int Position { get; set; }

    public int Length => _data.Length;

    public ReadOnlyMemory<byte> Data => _data;

    public static bool IsWhitespace(byte b) => b is 0x00 or 0x09 or 0x0A or 0x0C or 0x0D or 0x20;

    public static bool IsDelimiter(byte b) => b is (byte)'(' or (byte)')' or (byte)'<' or (byte)'>' or (byte)'['
        or (byte)']' or (byte)'{' or (byte)'}' or (byte)'/' or (byte)'%';

    public static bool IsRegular(byte b) => !IsWhitespace(b) && !IsDelimiter(b);

    public PdfToken Peek()
    {
        var saved = Position;
        var token = Next();
        Position = saved;
        return token;
    }

    public PdfToken Next() => Next(null);

    /// <summary>
    /// Reads the next token. With <paramref name="strings"/>, a literal or hexadecimal string is decoded at the end of
    /// that list rather than into <see cref="PdfToken.Bytes"/>, so that a caller reusing its buffer reads strings
    /// without allocating.
    /// </summary>
    public PdfToken Next(List<byte>? strings)
    {
        SkipWhitespaceAndComments();
        var span = _data.Span;
        if (Position >= span.Length)
        {
            return new PdfToken(PdfTokenKind.EndOfInput, Position);
        }

        var start = Position;
        var b = span[Position];
        switch (b)
        {
            case (byte)'[':
                Position++;
                return new PdfToken(PdfTokenKind.ArrayStart, start);
            case (byte)']':
                Position++;
                return new PdfToken(PdfTokenKind.ArrayEnd, start);
            case (byte)'{':
                Position++;
                return new PdfToken(PdfTokenKind.ProcedureStart, start);
            case (byte)'}':
                Position++;
                return new PdfToken(PdfTokenKind.ProcedureEnd, start);
            case (byte)'/':
                return ReadName(start);
            case (byte)'(':
                return strings is null ? ReadLiteralString(start) : ReadString(start, strings);
            case (byte)'<':
                if (Position + 1 < span.Length && span[Position + 1] == (byte)'<')
                {
                    Position += 2;
                    return new PdfToken(PdfTokenKind.DictionaryStart, start);
                }

                return strings is null ? ReadHexString(start) : ReadString(start, strings);
            case (byte)'>':
                if (Position + 1 < span.Length && span[Position + 1] == (byte)'>')
                {
                    Position += 2;
                    return new PdfToken(PdfTokenKind.DictionaryEnd, start);
                }

                Position++;
                return new PdfToken(PdfTokenKind.Keyword, start, ">");
            case (byte)')':
                Position++;
                return new PdfToken(PdfTokenKind.Keyword, start, ")");
            default:
                return ReadRegular(start);
        }
    }

    public void SkipWhitespaceAndComments()
    {
        var span = _data.Span;
        while (Position < span.Length)
        {
            var b = span[Position];
            if (IsWhitespace(b))
            {
                Position++;
            }
            else if (b == (byte)'%')
            {
                while (Position < span.Length && span[Position] != 0x0A && span[Position] != 0x0D)
                {
                    Position++;
                }
            }
            else
            {
                return;
            }
        }
    }

    private PdfToken ReadName(int start)
    {
        var span = _data.Span;
        Position++;

        // Fast path: a name without '#' is its bytes as they are.
        var length = span[Position..].IndexOfAny(NameEnds);
        var end = length < 0 ? span.Length : Position + length;
        if (end == span.Length || span[end] != (byte)'#')
        {
            var name = Encoding.Latin1.GetString(span[Position..end]);
            Position = end;
            return new PdfToken(PdfTokenKind.Name, start, name);
        }

        var builder = new StringBuilder();
        while (Position < span.Length && IsRegular(span[Position]))
        {
            var b = span[Position];
            if (b == (byte)'#' && Position + 2 < span.Length && HexValue(span[Position + 1]) >= 0 && HexValue(span[Position + 2]) >= 0)
            {
                builder.Append((char)((HexValue(span[Position + 1]) << 4) | HexValue(span[Position + 2])));
                Position += 3;
            }
            else
            {
                builder.Append((char)b);
                Position++;
            }
        }

        return new PdfToken(PdfTokenKind.Name, start, builder.ToString());
    }

    /// <summary>Decodes the literal or hexadecimal string at <see cref="Position"/> at the end of <paramref name="output"/>.</summary>
    private PdfToken ReadString(int start, List<byte> output)
    {
        var span = _data.Span;
        if (span[Position] == (byte)'(')
        {
            Position++;
            ReadLiteral(span, output);
            return new PdfToken(PdfTokenKind.LiteralString, start);
        }

        var digits = HexDigits();
        var count = output.Count;
        CollectionsMarshal.SetCount(output, count + HexLength(digits));
        DecodeHex(digits, CollectionsMarshal.AsSpan(output)[count..]);
        return new PdfToken(PdfTokenKind.HexString, start);
    }

    private PdfToken ReadLiteralString(int start)
    {
        var span = _data.Span;
        Position++;

        // Fast path: no escape, nested parenthesis nor carriage return before the end: the bytes are the source.
        var length = span[Position..].IndexOfAny(LiteralSpecials);
        if (length >= 0 && span[Position + length] == (byte)')')
        {
            var bytes = span.Slice(Position, length).ToArray();
            Position += length + 1;
            return new PdfToken(PdfTokenKind.LiteralString, start, Bytes: bytes);
        }

        var output = new List<byte>();
        ReadEscapedLiteral(span, output);
        return new PdfToken(PdfTokenKind.LiteralString, start, Bytes: [.. output]);
    }

    /// <summary>Decodes a literal string from just after its opening parenthesis, as <see cref="ReadLiteralString"/> does, at the end of <paramref name="output"/>.</summary>
    private void ReadLiteral(ReadOnlySpan<byte> span, List<byte> output)
    {
        var length = span[Position..].IndexOfAny(LiteralSpecials);
        if (length >= 0 && span[Position + length] == (byte)')')
        {
            output.AddRange(span.Slice(Position, length));
            Position += length + 1;
            return;
        }

        ReadEscapedLiteral(span, output);
    }

    /// <summary>Decodes the rest of a literal string with its escapes, nesting and end of lines, up to the closing parenthesis.</summary>
    private void ReadEscapedLiteral(ReadOnlySpan<byte> span, List<byte> output)
    {
        var depth = 1;
        while (Position < span.Length)
        {
            var b = span[Position++];
            switch (b)
            {
                case (byte)'(':
                    depth++;
                    output.Add(b);
                    break;
                case (byte)')':
                    depth--;
                    if (depth == 0)
                    {
                        return;
                    }

                    output.Add(b);
                    break;
                case (byte)'\\':
                    ReadEscape(span, output);
                    break;
                case 0x0D:
                    output.Add(0x0A);
                    if (Position < span.Length && span[Position] == 0x0A)
                    {
                        Position++;
                    }

                    break;
                default:
                    output.Add(b);
                    break;
            }
        }
    }

    private void ReadEscape(ReadOnlySpan<byte> span, List<byte> output)
    {
        if (Position >= span.Length)
        {
            return;
        }

        var e = span[Position++];
        switch (e)
        {
            case (byte)'n': output.Add(0x0A); break;
            case (byte)'r': output.Add(0x0D); break;
            case (byte)'t': output.Add(0x09); break;
            case (byte)'b': output.Add(0x08); break;
            case (byte)'f': output.Add(0x0C); break;
            case 0x0D:
                if (Position < span.Length && span[Position] == 0x0A)
                {
                    Position++;
                }

                break;
            case 0x0A:
                break;
            case >= (byte)'0' and <= (byte)'7':
                var value = e - '0';
                for (var i = 0; i < 2 && Position < span.Length && span[Position] is >= (byte)'0' and <= (byte)'7'; i++)
                {
                    value = (value * 8) + (span[Position++] - '0');
                }

                output.Add((byte)(value & 0xFF));
                break;
            default:
                output.Add(e);
                break;
        }
    }

    /// <summary>Reads a hexadecimal string into an array of its exact size: other bytes are skipped, and an odd last digit is followed by 0.</summary>
    private PdfToken ReadHexString(int start)
    {
        var digits = HexDigits();
        var bytes = new byte[HexLength(digits)];
        DecodeHex(digits, bytes);
        return new PdfToken(PdfTokenKind.HexString, start, Bytes: bytes);
    }

    /// <summary>The source between the opening '&lt;' at <see cref="Position"/> and the closing '&gt;' (or the end), which is skipped.</summary>
    private ReadOnlySpan<byte> HexDigits()
    {
        var span = _data.Span;
        Position++;
        var length = span[Position..].IndexOf((byte)'>');
        var digits = length < 0 ? span[Position..] : span.Slice(Position, length);
        Position = length < 0 ? span.Length : Position + length + 1;
        return digits;
    }

    private static int HexLength(ReadOnlySpan<byte> digits)
    {
        var count = 0;
        foreach (var b in digits)
        {
            count += HexValue(b) >= 0 ? 1 : 0;
        }

        return (count + 1) / 2;
    }

    /// <summary>Writes the bytes of <paramref name="digits"/> into <paramref name="bytes"/>, <see cref="HexLength"/> long: other bytes are skipped, and an odd last digit is followed by 0.</summary>
    private static void DecodeHex(ReadOnlySpan<byte> digits, Span<byte> bytes)
    {
        bytes.Clear();
        var nibble = 0;
        foreach (var b in digits)
        {
            var v = HexValue(b);
            if (v >= 0)
            {
                bytes[nibble / 2] |= (byte)(nibble % 2 == 0 ? v << 4 : v);
                nibble++;
            }
        }
    }

    private PdfToken ReadRegular(int start)
    {
        var span = _data.Span;
        while (Position < span.Length && IsRegular(span[Position]))
        {
            Position++;
        }

        if (Position == start)
        {
            // A stray delimiter we do not otherwise handle: consume it as a one-byte keyword.
            Position++;
        }

        var bytes = span[start..Position];
        if (TryParseNumber(bytes, out var number, out var isInteger))
        {
            return new PdfToken(isInteger ? PdfTokenKind.Integer : PdfTokenKind.Real, start, null, number);
        }

        return new PdfToken(PdfTokenKind.Keyword, start, KeywordPool.Get(bytes));
    }

    /// <summary>Parses a PDF number straight from its bytes, without allocating.</summary>
    internal static bool TryParseNumber(ReadOnlySpan<byte> text, out double value, out bool isInteger)
    {
        value = 0;
        isInteger = false;
        var i = 0;
        var negative = false;
        while (i < text.Length && (text[i] == '+' || text[i] == '-'))
        {
            negative ^= text[i] == '-';
            i++;
        }

        var digits = 0;
        var dot = false;
        var end = i;
        for (; end < text.Length; end++)
        {
            var c = text[end];
            if (c is >= (byte)'0' and <= (byte)'9')
            {
                digits++;
            }
            else if (c == '.' && !dot)
            {
                dot = true;
            }
            else
            {
                break;
            }
        }

        // Tolerate stray signs or dots after the digits (for example "12-"), as seen in broken files.
        if (digits == 0 || (end != text.Length && !IsLenientSuffix(text, end)))
        {
            return false;
        }

        if (!dot && digits <= 15)
        {
            long integer = 0;
            for (var j = i; j < end; j++)
            {
                integer = (integer * 10) + (text[j] - '0');
            }

            value = negative ? -integer : integer;
            isInteger = true;
            return true;
        }

        if (digits <= 15)
        {
            // Below 10^15 the digits and the power of ten are exact doubles: one division rounds once, to the double
            // that parsing gives, without its cost, for the reals of /Widths and of page content (OPT-25).
            long significand = 0;
            var scale = 0;
            for (var j = i; j < end; j++)
            {
                if (text[j] == '.')
                {
                    scale = end - j - 1;
                    continue;
                }

                significand = (significand * 10) + (text[j] - '0');
            }

            value = significand / PowersOfTen[scale];
        }
        else if (!double.TryParse(text[i..end], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value))
        {
            return false;
        }

        value = negative ? -value : value;
        isInteger = !dot;
        return true;
    }

    private static bool IsLenientSuffix(ReadOnlySpan<byte> text, int index)
    {
        for (var j = index; j < text.Length; j++)
        {
            if (text[j] is not ((byte)'-' or (byte)'+' or (byte)'.'))
            {
                return false;
            }
        }

        return true;
    }

    internal static int HexValue(byte b) => b switch
    {
        >= (byte)'0' and <= (byte)'9' => b - '0',
        >= (byte)'a' and <= (byte)'f' => b - 'a' + 10,
        >= (byte)'A' and <= (byte)'F' => b - 'A' + 10,
        _ => -1,
    };
}
