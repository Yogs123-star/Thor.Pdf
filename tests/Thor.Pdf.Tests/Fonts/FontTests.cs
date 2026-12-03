// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Text;
using Thor.Pdf.Fonts;
using Thor.Pdf.Tests.TestSupport;

namespace Thor.Pdf.Tests.Fonts;

public sealed class FontTests
{
    private static CMap Parse(string text) => CMapParser.Parse(Encoding.Latin1.GetBytes(text));

    [Fact]
    public void CMap_ReadsCodesOfMixedLengthsFromCodespaces()
    {
        var cmap = Parse("2 begincodespacerange <00> <80> <8140> <9FFC> endcodespacerange");
        byte[] bytes = [0x41, 0x81, 0x40, 0x42];
        var first = cmap.ReadCode(bytes, 0);
        var second = cmap.ReadCode(bytes, 1);
        Assert.Equal(new CharCode(0x41, 1), first);
        Assert.Equal(new CharCode(0x8140, 2), second);
        Assert.Equal(new CharCode(0x42, 1), cmap.ReadCode(bytes, 3));
    }

    [Fact]
    public void CMap_FallsBackOnTheShortestCodeLength()
    {
        var cmap = Parse("1 begincodespacerange <0000> <7FFF> endcodespacerange");
        Assert.Equal(new CharCode(0xFF01, 2), cmap.ReadCode([0xFF, 0x01], 0));
        Assert.Equal(new CharCode(0xFF, 1), cmap.ReadCode([0xFF], 0));
    }

    [Fact]
    public void CMap_MapsBfCharAndBothBfRangeForms()
    {
        var cmap = Parse(
            "1 begincodespacerange <0000> <FFFF> endcodespacerange\n"
            + "2 beginbfchar <0001> <0066006C> <0002> /eacute endbfchar\n"
            + "2 beginbfrange <0010> <0012> <0041> <0020> <0021> [<00E0> <D83DDE00>] endbfrange");
        Assert.Equal("fl", cmap.ToUnicode(1));
        Assert.Equal("é", cmap.ToUnicode(2));
        Assert.Equal("C", cmap.ToUnicode(0x12));
        Assert.Equal("\U0001F600", cmap.ToUnicode(0x21));
        Assert.Null(cmap.ToUnicode(0x99));
    }

    [OptimizedBuildFact]
    public void CMap_ToUnicode_DoesNotAllocateOnceACodeIsCached()
    {
        var cmap = Parse("1 begincodespacerange <0000> <FFFF> endcodespacerange\n1 beginbfrange <0020> <007E> <0020> endbfrange");
        for (var code = 0x20; code <= 0x80; code++)
        {
            cmap.ToUnicode(code);
        }

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var code = 0x20; code <= 0x80; code++)
        {
            cmap.ToUnicode(code);
        }

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Fact]
    public void CMap_IncrementsTheLastCodePointOfARange()
    {
        Assert.Equal("fj", CMap.Increment("fi", 1));
        Assert.Equal("\U0001F601", CMap.Increment("\U0001F600", 1));
    }

    /// <summary>
    /// <see cref="CMap.Increment"/> gives what it gave before OPT-25, copied below: across the end of the basic plane,
    /// into and past the surrogates and the last code point, after several characters, and around lone surrogates.
    /// </summary>
    [Fact]
    public void CMap_IncrementGivesWhatTheFirstImplementationGave()
    {
        string[] starts =
        [
            string.Empty, "A", "\0", "fi", "ffi", ((char)0xD7FF).ToString(), ((char)0xD7F0).ToString(), ((char)0xE000).ToString(),
            ((char)0xFFFF).ToString(), ((char)0xFFF0).ToString(), "\U00010000", "\U0010FFF0", "\U0010FFFF", "a\U0001F600",
            "\U0001F600a", ((char)0xD800).ToString(), ((char)0xDC00).ToString(), "a" + (char)0xD800, "a" + (char)0xDC00 + "b",
            (char)0xDC00 + "\U0001F600", "x" + (char)0xD800 + "y", ((char)0x20).ToString(), ((char)0x2423).ToString(),
        ];
        int[] offsets = [0, 1, 2, 15, 16, 0x7F, 0xFF, 0x800, 0x2000, 0xFFFF, 0x10000, 0x10FFFF, 0x110000, -1, -0x41];
        foreach (var start in starts)
        {
            foreach (var offset in offsets)
            {
                Assert.True(IncrementAsFirstWritten(start, offset) == CMap.Increment(start, offset), $"{Convert.ToHexString(Encoding.Unicode.GetBytes(start))} + {offset}");
            }
        }
    }

    private static string IncrementAsFirstWritten(string start, int offset)
    {
        if (offset == 0 || start.Length == 0)
        {
            return start;
        }

        var runes = start.EnumerateRunes().Select(rune => rune.Value).ToArray();
        var last = runes[^1] + offset;
        if (last is < 0 or > 0x10FFFF || (last is >= 0xD800 and <= 0xDFFF))
        {
            return start;
        }

        runes[^1] = last;
        var builder = new StringBuilder();
        foreach (var value in runes)
        {
            builder.Append(char.ConvertFromUtf32(value));
        }

        return builder.ToString();
    }

    [Fact]
    public void CMap_ReadsCidMappingsWritingModeAndBaseCMap()
    {
        var cmap = Parse("/WMode 1 def /Identity-V usecmap 1 begincodespacerange <00> <FF> endcodespacerange "
            + "1 begincidchar <20> 5 endcidchar 1 begincidrange <41> <43> 100 endcidrange");
        Assert.True(cmap.IsVertical);
        Assert.Equal("Identity-V", cmap.BaseCMapName);
        Assert.Equal(5, cmap.ToCid(0x20));
        Assert.Equal(102, cmap.ToCid(0x43));
        Assert.Null(cmap.ToCid(0x50));
    }

    [Fact]
    public void CMap_InfersCodespaceWhenMissing()
    {
        var cmap = Parse("1 beginbfchar <0041> <0041> endbfchar");
        Assert.Equal(2, Assert.Single(cmap.Codespaces).Length);
    }

    [Theory]
    [InlineData("A", "A")]
    [InlineData("eacute", "é")]
    [InlineData("fi", "ﬁ")]
    [InlineData("a.sc", "a")]
    [InlineData("f_f_i", "ffi")]
    [InlineData("uni00E9", "é")]
    [InlineData("uni00410042", "AB")]
    [InlineData("u1F600", "\U0001F600")]
    public void GlyphList_MapsNames(string name, string expected)
    {
        Assert.Equal(expected, GlyphList.ToUnicode(name));
    }

    /// <summary>The first, second, middle and last two names in ordinal order: the edges of the binary search.</summary>
    [Theory]
    [InlineData("a1", "✁")]
    [InlineData("a10", "✡")]
    [InlineData("a193", "➪")]
    [InlineData("a98", "❜")]
    [InlineData("a99", "❝")]
    [InlineData("space", " ")]
    public void GlyphList_MapsZapfDingbatsNames(string name, string expected)
    {
        Assert.Equal(expected, GlyphList.ZapfDingbatsToUnicode(name));
        Assert.True(name == "space" || GlyphList.ToUnicode(name) is null, "Dingbats names stay unknown to the Adobe Glyph List.");
    }

    [Theory]
    [InlineData("g99")]
    [InlineData("uniD800")]
    [InlineData("")]
    [InlineData(null)]
    public void GlyphList_ReturnsNullForUnknownNames(string? name)
    {
        Assert.Null(GlyphList.ToUnicode(name));
    }

    [Theory]
    [InlineData("ArialMT", "Helvetica")]
    [InlineData("Arial,BoldItalic", "Helvetica-BoldOblique")]
    [InlineData("ABCDEF+TimesNewRomanPS-BoldMT", "Times-Bold")]
    [InlineData("TimesNewRoman,Italic", "Times-Italic")]
    [InlineData("Times-Roman", "Times-Roman")]
    [InlineData("CourierNewPSMT", "Courier")]
    [InlineData("Symbol", "Symbol")]
    [InlineData("ZapfDingbats", "ZapfDingbats")]
    [InlineData("Calibri", null)]
    public void StandardFonts_RecognizeAliases(string name, string? expected)
    {
        Assert.Equal(expected, StandardFontMetrics.Canonicalize(name));
    }

    [Fact]
    public void StandardFonts_ProvideAfmWidths()
    {
        var helvetica = StandardFontMetrics.Find("Helvetica")!;
        Assert.Equal(722, helvetica.GetWidth("H", null));
        Assert.Equal(556, helvetica.GetWidth(null, "é"));
        Assert.Equal(600, StandardFontMetrics.Find("Courier")!.GetWidth("W", null));
        Assert.Equal("alpha", StandardFontMetrics.Find("Symbol")!.BuiltInEncoding[0x61]);
    }

    [Fact]
    public void SimpleEncodings_FollowAnnexD()
    {
        Assert.Equal("€", SimpleEncodings.WinAnsi[0x80]);
        Assert.Equal("•", SimpleEncodings.WinAnsi[0x81]);
        Assert.Equal("-", SimpleEncodings.WinAnsi[0xAD]);
        Assert.Equal("é", SimpleEncodings.MacRoman[0x8E]);
        Assert.Equal("’", SimpleEncodings.Standard[0x27]);
        Assert.Equal("ﬁ", SimpleEncodings.Standard[0xAE]);
        Assert.Null(SimpleEncodings.Get("UnknownEncoding"));
    }

    [Fact]
    public void Type1Encoding_ReadsDupLinesOfTheFontProgram()
    {
        var program = Encoding.Latin1.GetBytes("%!PS-AdobeFont-1.0\n/Encoding 256 array\ndup 65 /Alpha put\ndup 66/beta put\nreadonly def\ncurrentfile eexec");
        var names = Type1Encoding.Read(program, program.Length)!;
        Assert.Equal("Alpha", names[65]);
        Assert.Equal("beta", names[66]);
        Assert.Null(Type1Encoding.Read(Encoding.Latin1.GetBytes("/Encoding StandardEncoding def"), 0));
    }
}
