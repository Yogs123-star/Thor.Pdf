// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Text;
using Thor.Pdf.Parsing;
using Thor.Pdf.Tests.TestSupport;

namespace Thor.Pdf.Tests.Parsing;

public sealed class PdfLexerTests
{
    private static List<PdfToken> Tokens(string text)
    {
        var lexer = new PdfLexer(Encoding.Latin1.GetBytes(text));
        var tokens = new List<PdfToken>();
        while (lexer.Next() is { Kind: not PdfTokenKind.EndOfInput } token)
        {
            tokens.Add(token);
        }

        return tokens;
    }

    private static string Bytes(PdfToken token) => Encoding.Latin1.GetString(token.Bytes!);

    [Theory]
    [InlineData("123", 123, true)]
    [InlineData("-17", -17, true)]
    [InlineData("+4", 4, true)]
    [InlineData("3.25", 3.25, false)]
    [InlineData("-.5", -0.5, false)]
    [InlineData("4.", 4, false)]
    [InlineData("12-", 12, true)]
    public void Next_ReadsNumbers(string text, double expected, bool isInteger)
    {
        var token = Assert.Single(Tokens(text));
        Assert.Equal(isInteger ? PdfTokenKind.Integer : PdfTokenKind.Real, token.Kind);
        Assert.Equal(expected, token.Number, 6);
    }

    [Fact]
    public void Next_DecodesHexEscapesInNames()
    {
        var token = Assert.Single(Tokens("/A#20B#23"));
        Assert.Equal(PdfTokenKind.Name, token.Kind);
        Assert.Equal("A B#", token.Text);
    }

    [Fact]
    public void Next_HandlesNestedParenthesesAndEscapesInLiteralStrings()
    {
        var token = Assert.Single(Tokens(@"(a (nested) \(x\) \n\t\101\0612 \\ end)"));
        Assert.Equal("a (nested) (x) \n\tA12 \\ end", Bytes(token));
    }

    [Fact]
    public void Next_JoinsLinesAfterBackslashAndNormalizesEndOfLine()
    {
        var token = Assert.Single(Tokens("(one\\\r\ntwo\r\nthree)"));
        Assert.Equal("onetwo\nthree", Bytes(token));
    }

    [Fact]
    public void Next_PadsOddHexStringsAndIgnoresWhitespace()
    {
        var token = Assert.Single(Tokens("<48 65 6C6C 6F 7>"));
        Assert.Equal(PdfTokenKind.HexString, token.Kind);
        Assert.Equal(new byte[] { 0x48, 0x65, 0x6C, 0x6C, 0x6F, 0x70 }, token.Bytes);
    }

    [Fact]
    public void Next_SkipsCommentsAndRecognizesDelimiters()
    {
        var kinds = Tokens("% comment\n<< /K [1 2] >> {x} obj").Select(t => t.Kind).ToArray();
        Assert.Equal(
            [
                PdfTokenKind.DictionaryStart, PdfTokenKind.Name, PdfTokenKind.ArrayStart, PdfTokenKind.Integer,
                PdfTokenKind.Integer, PdfTokenKind.ArrayEnd, PdfTokenKind.DictionaryEnd, PdfTokenKind.ProcedureStart,
                PdfTokenKind.Keyword, PdfTokenKind.ProcedureEnd, PdfTokenKind.Keyword,
            ],
            kinds);
    }

    [Theory]
    [InlineData("()", "")]
    [InlineData("(plain text)", "plain text")]
    [InlineData("(a (b) c)", "a (b) c")]
    [InlineData("(a \\) b \\( c)", "a ) b ( c")]
    [InlineData("(\\n\\r\\t\\b\\f)", "\n\r\t\b\f")]
    [InlineData("(\\101\\60\\7)", "A0\a")]
    [InlineData("(\\0612)", "12")]
    [InlineData("(\\8\\q\\\\)", "8q\\")]
    [InlineData("(a\\\r\nb\\\nc\\\rd)", "abcd")]
    [InlineData("(a\rb\r\nc\nd\n\re)", "a\nb\nc\nd\n\ne")]
    [InlineData("(unterminated", "unterminated")]
    [InlineData("(escape at the end\\", "escape at the end")]
    [InlineData("(open (nested", "open (nested")]
    public void Next_DecodesLiteralStrings(string text, string expected)
    {
        var token = Assert.Single(Tokens(text));
        Assert.Equal(PdfTokenKind.LiteralString, token.Kind);
        Assert.Equal(expected, Bytes(token));
    }

    [Fact]
    public void Next_KeepsOnlyTheLowByteOfLargeOctalEscapes()
    {
        Assert.Equal(new byte[] { 0xFF, 0x08 }, Assert.Single(Tokens("(\\777\\410)")).Bytes);
    }

    [Theory]
    [InlineData("<>", "")]
    [InlineData("<414>", "4140")]
    [InlineData("<4 1\n4\t2>", "4142")]
    [InlineData("<4G1z>", "41")]
    [InlineData("<aBcD>", "ABCD")]
    [InlineData("<7>", "70")]
    [InlineData("<41", "41")]
    [InlineData("<41 4", "4140")]
    public void Next_DecodesHexStrings(string text, string expectedHex)
    {
        var token = Assert.Single(Tokens(text));
        Assert.Equal(PdfTokenKind.HexString, token.Kind);
        Assert.Equal(expectedHex, Convert.ToHexString(token.Bytes!));
    }

    [Theory]
    [InlineData("/Name", "Name")]
    [InlineData("/", "")]
    [InlineData("/A#20B", "A B")]
    [InlineData("/#41#42", "AB")]
    [InlineData("/a#2Fb", "a/b")]
    [InlineData("/A#2", "A#2")]
    [InlineData("/A#G0", "A#G0")]
    [InlineData("/A#", "A#")]
    [InlineData("/F1.5-x_y*", "F1.5-x_y*")]
    public void Next_ReadsNames(string text, string expected)
    {
        var token = Assert.Single(Tokens(text));
        Assert.Equal(PdfTokenKind.Name, token.Kind);
        Assert.Equal(expected, token.Text);
    }

    [Fact]
    public void Next_ReadsBytesAbove127InNamesAsLatin1()
    {
        var token = Assert.Single(Tokens(Encoding.Latin1.GetString([(byte)'/', 0xE9, (byte)'#', (byte)'e', (byte)'9'])));
        Assert.Equal(new string((char)0xE9, 2), token.Text);
    }

    [Fact]
    public void Next_ResumesRightAfterEachStringAndName()
    {
        var tokens = Tokens("/F1/F2(a)(b\\)c)<41><4>/F3[(x)]%c\n/F4<<>>(\r\n)Tj");
        Assert.Equal(
            [
                "Name:F1", "Name:F2", "LiteralString:a", "LiteralString:b)c", "HexString:A", "HexString:@", "Name:F3",
                "ArrayStart:", "LiteralString:x", "ArrayEnd:", "Name:F4", "DictionaryStart:", "DictionaryEnd:",
                "LiteralString:\n", "Keyword:Tj",
            ],
            tokens.Select(t => $"{t.Kind}:{t.Text ?? (t.Bytes is null ? string.Empty : Bytes(t))}"));
        Assert.Equal([0, 3, 6, 9, 15, 19, 22, 25, 26, 29, 33, 36, 38, 40, 44], tokens.Select(t => t.Offset));
    }

    /// <summary>
    /// A string without escapes, a hexadecimal string and a name without <c>#</c> allocate their bytes or their text
    /// and nothing else: each used to grow a list or a string builder (OPT-07).
    /// </summary>
    [OptimizedBuildFact]
    public void Next_AllocatesOnlyTheBytesOfStringsAndNames()
    {
        Assert.InRange(BytesPerToken("<0041004200430044>"), 0, 40);
        Assert.InRange(BytesPerToken("(Lorem ipsum dolor sit amet, l'ecole 2000-01 consectetur adipiscing elit.)"), 0, 104);
        Assert.InRange(BytesPerToken("/F1"), 0, 40);
    }

    private static double BytesPerToken(string text)
    {
        const int Count = 1000;
        var data = Encoding.Latin1.GetBytes(string.Concat(Enumerable.Repeat(text + " ", Count)));
        Lex(data);
        var before = GC.GetAllocatedBytesForCurrentThread();
        Lex(data);
        return (double)(GC.GetAllocatedBytesForCurrentThread() - before) / Count;
    }

    private static void Lex(byte[] data)
    {
        var lexer = new PdfLexer(data);
        while (lexer.Next().Kind != PdfTokenKind.EndOfInput)
        {
        }
    }

    [Fact]
    public void Peek_DoesNotMoveThePosition()
    {
        var lexer = new PdfLexer("1 2"u8.ToArray());
        Assert.Equal(1, lexer.Peek().Number);
        Assert.Equal(1, lexer.Next().Number);
        Assert.Equal(2, lexer.Next().Number);
    }

    /// <summary>
    /// Numbers read exactly as before OPT-25, to the bit, from the parsing copied below: every place of the dot in
    /// numbers of 1 to 17 digits, leading and trailing zeros, signs, lenient suffixes and what is not a number.
    /// </summary>
    [Fact]
    public void TryParseNumber_GivesWhatTheFirstImplementationGave()
    {
        var samples = new List<string>
        {
            "0", "-0", "+0", "0.0", "-0.0", ".0", "-.0", "0.", "5.", ".5", "-.5", "+-5.5", "--2.5", "007.50", "1.2.", "1.2-", "12-",
            ".", "-", "+", "-.", "1.2.3", "1e5", "0.1", "0.2", "0.3", "702.8", "319.4", "1067.2", "-1067.25", "999999999999999",
            "99999999999999.9", "9999999999999999", "0.000000000000001", "0.0000000000000001", "123456789012345.", "1234567890123456.7",
            "4503599627370497.5", "9007199254740993", "0.30000000000000004", "1.7976931348623157", "2.2250738585072014",
        };
        var random = new Random(25);
        for (var i = 0; i < 20000; i++)
        {
            var digits = new string([.. Enumerable.Range(0, random.Next(1, 18)).Select(_ => (char)('0' + random.Next(10)))]);
            var dot = random.Next(digits.Length + 2);
            var number = dot > digits.Length ? digits : digits.Insert(dot, ".");
            samples.Add((random.Next(3) switch { 0 => "-", 1 => "+", _ => string.Empty }) + number);
        }

        foreach (var sample in samples)
        {
            var bytes = Encoding.Latin1.GetBytes(sample);
            var expected = TryParseNumberAsFirstWritten(bytes, out var wanted, out var wantedInteger);
            var actual = PdfLexer.TryParseNumber(bytes, out var value, out var isInteger);
            Assert.True(expected == actual && wantedInteger == isInteger && BitConverter.DoubleToInt64Bits(wanted) == BitConverter.DoubleToInt64Bits(value), $"{sample}: {wanted:R} {wantedInteger} against {value:R} {isInteger}");
        }
    }

    private static bool TryParseNumberAsFirstWritten(ReadOnlySpan<byte> text, out double value, out bool isInteger)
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

        if (digits == 0 || text[end..].ContainsAnyExcept("-+."u8))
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

        if (!double.TryParse(text[i..end], System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out value))
        {
            return false;
        }

        value = negative ? -value : value;
        isInteger = !dot;
        return true;
    }

    [Theory]
    [InlineData("1.2.3")]
    [InlineData("Tj")]
    [InlineData("+")]
    public void Next_TreatsNonNumbersAsKeywords(string text)
    {
        var token = Assert.Single(Tokens(text));
        Assert.Equal(PdfTokenKind.Keyword, token.Kind);
        Assert.Equal(text, token.Text);
    }
}
