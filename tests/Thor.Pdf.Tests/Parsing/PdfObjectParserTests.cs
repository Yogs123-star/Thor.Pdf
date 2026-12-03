// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Text;
using Thor.Pdf.Objects;
using Thor.Pdf.Parsing;

namespace Thor.Pdf.Tests.Parsing;

public sealed class PdfObjectParserTests
{
    private static PdfObject Parse(string text, Func<PdfReference, PdfObject?>? lengths = null) =>
        new PdfObjectParser(new PdfLexer(Encoding.Latin1.GetBytes(text)), true, lengths).ReadObject();

    [Fact]
    public void ReadObject_ParsesNestedDictionariesArraysAndReferences()
    {
        var value = Assert.IsType<PdfDictionary>(Parse("<< /Type /Page /Kids [1 0 R 2 0 R] /Box [0 0 612.5 792] /Flag true /Inner << /N null >> >>"));
        Assert.Equal("Page", Assert.IsType<PdfName>(value.Get("Type")).Value);
        var kids = Assert.IsType<PdfArray>(value.Get("Kids"));
        Assert.Equal(new ObjectId(2, 0), Assert.IsType<PdfReference>(kids[1]).Id);
        Assert.Equal(612.5, Assert.IsType<PdfNumber>(Assert.IsType<PdfArray>(value.Get("Box"))[2]).Value);
        Assert.True(Assert.IsType<PdfBoolean>(value.Get("Flag")).Value);
        Assert.False(Assert.IsType<PdfDictionary>(value.Get("Inner")).ContainsKey("N"));
    }

    /// <summary>One parser reuses a list per nesting depth for array items: arrays read one after another, or nested, stay apart.</summary>
    [Fact]
    public void ReadObject_KeepsNestedAndSuccessiveArraysApart()
    {
        var parser = new PdfObjectParser(new PdfLexer(Encoding.Latin1.GetBytes("[1 [2 [3 4] 5] [6]] [7 8] []")), allowReferences: false);
        var first = Assert.IsType<PdfArray>(parser.ReadObject());
        var second = Assert.IsType<PdfArray>(parser.ReadObject());
        var third = Assert.IsType<PdfArray>(parser.ReadObject());

        Assert.Equal("[1 [2 [3 4] 5] [6]]", Describe(first));
        Assert.Equal("[7 8]", Describe(second));
        Assert.Empty(third);
    }

    [Fact]
    public void ReadObject_KeepsArraysInsideDictionariesInsideArraysApart()
    {
        var parser = new PdfObjectParser(new PdfLexer(Encoding.Latin1.GetBytes("[1 << /A [2 3] /B [4] >> [5]] [6]")), allowReferences: false);
        var outer = Assert.IsType<PdfArray>(parser.ReadObject());
        var inner = Assert.IsType<PdfDictionary>(outer[1]);

        Assert.Equal(3, outer.Count);
        Assert.Equal("[2 3]", Describe(inner.Get("A")!));
        Assert.Equal("[4]", Describe(inner.Get("B")!));
        Assert.Equal("[5]", Describe(outer[2]));
        Assert.Equal("[6]", Describe(parser.ReadObject()));
    }

    /// <summary>An array cut short by the nesting limit leaves its items behind; the next array at the same depth must not see them.</summary>
    [Fact]
    public void ReadObject_StartsCleanAfterAnArrayCutShortByAnException()
    {
        var text = "[1 2 " + new string('[', PdfObjectParser.MaxNestingDepth + 40) + new string(']', PdfObjectParser.MaxNestingDepth + 41) + " [7 8]";
        var parser = new PdfObjectParser(new PdfLexer(Encoding.Latin1.GetBytes(text)), allowReferences: false);
        Assert.Throws<PdfLimitExceededException>(() => parser.ReadObject());

        var arrays = new List<PdfArray>();
        for (var value = parser.ReadObject(); value is not PdfNull; value = parser.ReadObject())
        {
            if (value is PdfArray array)
            {
                arrays.Add(array);
            }
        }

        Assert.All(arrays, array => Assert.DoesNotContain(array, item => item is PdfNumber { Value: 1 or 2 }));
        Assert.Equal("[7 8]", Describe(arrays[^1]));
    }

    [Fact]
    public void SmallIntegers_AreSharedAndKeepTheirValue()
    {
        Assert.Same(PdfNumber.Integer(-15), PdfNumber.Integer(-15));
        Assert.Equal(-1024, PdfNumber.Integer(-1024).Value);
        Assert.Equal(1023, PdfNumber.Integer(1023).Value);
        Assert.NotSame(PdfNumber.Integer(1024), PdfNumber.Integer(1024));
        Assert.Equal(1024, PdfNumber.Integer(1024).Value);
        Assert.True(double.IsNegative(PdfNumber.Integer(-0.0).Value));
        Assert.False(double.IsNegative(PdfNumber.Integer(0.0).Value));
        Assert.All(new[] { -15.0, 0, 1023, 5000 }, value => Assert.True(PdfNumber.Integer(value).IsInteger));
    }

    private static string Describe(PdfObject value) => value switch
    {
        PdfArray array => "[" + string.Join(' ', array.Select(Describe)) + "]",
        PdfNumber number => number.ToString() + (number.IsInteger ? string.Empty : "r") + (double.IsNegative(number.Value) && number.Value == 0 ? "-" : string.Empty),
        PdfDictionary dictionary => "<<" + string.Join(' ', dictionary.Entries.Select(entry => "/" + entry.Key + " " + Describe(entry.Value))) + ">>",
        PdfReference reference => "R(" + reference.Id + ")",
        PdfName name => "/" + name.Value,
        PdfKeyword keyword => "K:" + keyword.Value,
        PdfString text => "S:" + Convert.ToHexString(text.Bytes),
        _ => value.GetType().Name + ":" + value,
    };

    /// <summary>Arrays whose integers may or may not start a reference, around every way a look-ahead can stop.</summary>
    public static TheoryData<string> ArrayTexts =>
    [
        "[1 0 R 2 0 R]", "[1 2 3 0 R 4]", "[1 2 3]", "[1 2 R]", "[1 R]", "[R 1 0 R R]", "[0 0 R]", "[-1 0 R]", "[1 -2 R]",
        "[1.0 0 R]", "[1 0.5 R]", "[2147483647 2147483647 R]", "[2147483648 0 R 1 2147483648 R]", "[1 2 3 4 5 6 R 7 8]",
        "[1 2 [3 4 R] 5 6 R]", "[1 << /A 2 0 R /B [3 4 5 R] >> 6]", "[1 2 >> 3 0 R]", "[1 2 /N 3 0 R]", "[1 2 (s) <41> 3]",
        "[1 2 obj 4 0 R]", "[1 2 true null 3 4 R]", "[1 2 { 3 0 R }]", "[5 6", "[5 6 0", "[5 6 0 R", "[1 2 3 R R 4 5 R]",
        "[-0 0 R 0 -0 R]", "[ 1  0\nR\t2 0 R ]", "[1 0 R] 9", "[1 2 3] 4 0 R", "[]", "[[[1 2 3 0 R]]]",
    ];

    [Theory]
    [MemberData(nameof(ArrayTexts))]
    public void ReadObject_ReadsArraysAsTheFirstImplementationDid(string text) => AssertReadAsFirstWritten(text);

    [Fact]
    public void ReadObject_ReadsRandomArraysAsTheFirstImplementationDid()
    {
        string[] pieces = ["0", "1", "2", "7", "-1", "-0", "3.5", "2147483647", "2147483648", "99999999999", "R", "R", "obj", "/N", "(s)", "<41>", "[", "]", ">>", "<<", "true", "null", "{", "}"];
        var random = new Random(25);
        for (var i = 0; i < 3000; i++)
        {
            var count = random.Next(1, 30);
            AssertReadAsFirstWritten("[" + string.Join(' ', Enumerable.Range(0, count).Select(_ => pieces[random.Next(pieces.Length)])) + "] 5 0 R 6");
        }
    }

    /// <summary>An integer item at the nesting limit is still refused, and one just inside it still read.</summary>
    [Fact]
    public void ReadObject_KeepsTheNestingLimitForIntegerItems()
    {
        var depth = PdfObjectParser.MaxNestingDepth;
        Assert.Throws<PdfLimitExceededException>(() => Parse(new string('[', depth + 1) + "1 2 0 R 3" + new string(']', depth + 1)));
        AssertReadAsFirstWritten(new string('[', depth) + "1 2 0 R 3" + new string(']', depth));
    }

    /// <summary>Reads every object of <paramref name="text"/> both ways and compares them, and where each left the lexer.</summary>
    private static void AssertReadAsFirstWritten(string text)
    {
        var bytes = Encoding.Latin1.GetBytes(text);
        var expected = new FirstImplementation(new PdfLexer(bytes));
        var parser = new PdfObjectParser(new PdfLexer(bytes));
        while (true)
        {
            var before = parser.Lexer.Position;
            var wanted = expected.ReadObject();
            var actual = parser.ReadObject();
            Assert.True(Describe(wanted) == Describe(actual), $"{text} at {before}: {Describe(wanted)} against {Describe(actual)}");
            Assert.True(expected.Lexer.Position == parser.Lexer.Position, $"{text} at {before}: ends at {expected.Lexer.Position} against {parser.Lexer.Position}");
            if (actual is PdfNull && parser.Lexer.Position >= bytes.Length)
            {
                return;
            }
        }
    }

    /// <summary>Arrays, dictionaries and references read as the parser read them before OPT-25; other objects are left to the parser.</summary>
    private sealed class FirstImplementation(PdfLexer lexer)
    {
        public PdfLexer Lexer => lexer;

        public PdfObject ReadObject() => ReadObject(lexer.Next(), 0);

        private PdfObject ReadObject(PdfToken token, int depth)
        {
            if (depth > PdfObjectParser.MaxNestingDepth)
            {
                throw new PdfLimitExceededException("nested");
            }

            return token.Kind switch
            {
                PdfTokenKind.Integer => ReadNumberOrReference(token),
                PdfTokenKind.ArrayStart => ReadArray(depth),
                PdfTokenKind.DictionaryStart => ReadDictionary(depth),
                _ => new PdfObjectParser(lexer).ReadObject(token, depth),
            };
        }

        private PdfObject ReadNumberOrReference(PdfToken first)
        {
            var saved = lexer.Position;
            var second = lexer.Next();
            if (second.Kind == PdfTokenKind.Integer && first.Number >= 0 && second.Number >= 0 && first.Number <= int.MaxValue && second.Number <= int.MaxValue)
            {
                if (lexer.Next().IsKeyword("R"))
                {
                    return new PdfReference(new ObjectId((int)first.Number, (int)second.Number));
                }
            }

            lexer.Position = saved;
            return PdfNumber.Integer(first.Number);
        }

        private PdfArray ReadArray(int depth)
        {
            var items = new List<PdfObject>();
            while (true)
            {
                var token = lexer.Next();
                if (token.Kind is PdfTokenKind.ArrayEnd or PdfTokenKind.EndOfInput)
                {
                    return new PdfArray([.. items]);
                }

                if (token.Kind != PdfTokenKind.DictionaryEnd)
                {
                    items.Add(ReadObject(token, depth + 1));
                }
            }
        }

        private PdfDictionary ReadDictionary(int depth)
        {
            var entries = new Dictionary<string, PdfObject>(StringComparer.Ordinal);
            while (true)
            {
                var token = lexer.Next();
                if (token.Kind is PdfTokenKind.DictionaryEnd or PdfTokenKind.EndOfInput)
                {
                    break;
                }

                if (token.Kind != PdfTokenKind.Name)
                {
                    if (token.Kind == PdfTokenKind.Keyword && token.Text is "endobj" or "stream" or "obj")
                    {
                        lexer.Position = token.Offset;
                        break;
                    }

                    continue;
                }

                var valueToken = lexer.Next();
                if (valueToken.Kind is PdfTokenKind.DictionaryEnd or PdfTokenKind.EndOfInput)
                {
                    break;
                }

                var value = ReadObject(valueToken, depth + 1);
                if (value is not PdfNull)
                {
                    entries[token.Text!] = value;
                }
            }

            return new PdfDictionary(entries);
        }
    }

    [Fact]
    public void ReadObject_DoesNotMistakeTwoNumbersForAReference()
    {
        var array = Assert.IsType<PdfArray>(Parse("[1 0 0 1 0 0]"));
        Assert.Equal(6, array.Count);
        Assert.All(array, item => Assert.IsType<PdfNumber>(item));
    }

    [Fact]
    public void ReadObject_ReadsStreamWithDirectLength()
    {
        var stream = Assert.IsType<PdfStream>(Parse("<< /Length 5 >>\nstream\r\nHello\nendstream"));
        Assert.Equal("Hello", Encoding.Latin1.GetString(stream.RawData.Span));
    }

    [Fact]
    public void ReadObject_ResolvesIndirectStreamLength()
    {
        var stream = Assert.IsType<PdfStream>(Parse("<< /Length 9 0 R >>\nstream\nabc\nendstream", _ => new PdfNumber(3, true)));
        Assert.Equal("abc", Encoding.Latin1.GetString(stream.RawData.Span));
    }

    [Fact]
    public void ReadObject_RecoversStreamWhenLengthIsWrong()
    {
        var stream = Assert.IsType<PdfStream>(Parse("<< /Length 999 >>\nstream\nabcdef\nendstream\nendobj"));
        Assert.Equal("abcdef", Encoding.Latin1.GetString(stream.RawData.Span));
    }

    [Fact]
    public void ReadIndirectObject_ReadsHeaderAndBody()
    {
        var parser = new PdfObjectParser(new PdfLexer("12 3 obj (text) endobj"u8.ToArray()));
        var (id, value) = parser.ReadIndirectObject();
        Assert.Equal(new ObjectId(12, 3), id);
        Assert.Equal("text", Assert.IsType<PdfString>(value).ToTextString());
    }

    [Fact]
    public void ReadIndirectObject_RejectsMissingHeader()
    {
        var parser = new PdfObjectParser(new PdfLexer("<< >>"u8.ToArray()));
        Assert.Throws<PdfParseException>(() => parser.ReadIndirectObject());
    }

    [Fact]
    public void ReadObject_RejectsExcessiveNesting()
    {
        var text = new string('[', PdfObjectParser.MaxNestingDepth + 2) + new string(']', PdfObjectParser.MaxNestingDepth + 2);
        Assert.Throws<PdfLimitExceededException>(() => Parse(text));
    }

    [Fact]
    public void ToTextString_DecodesUtf16AndPdfDocEncoding()
    {
        Assert.Equal("é€", new PdfString([0xFE, 0xFF, 0x00, 0xE9, 0x20, 0xAC], true).ToTextString());
        Assert.Equal("é•", new PdfString([0xE9, 0x80], false).ToTextString());
        Assert.Equal("ok", new PdfString([0xEF, 0xBB, 0xBF, (byte)'o', (byte)'k'], false).ToTextString());
    }
}
