// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using Thor.Pdf.Document;
using Thor.Pdf.Fonts;
using Thor.Pdf.Tests.TestSupport;
using Thor.Pdf.Text;
using static Thor.Pdf.Tests.TestSupport.TestDocuments;

namespace Thor.Pdf.Tests.Text;

public sealed class TextExtractionTests
{
    /// <summary>400 digits: a number beyond the range of a double.</summary>
    private const string HugeDigits = "0000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000"
        + "0000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000"
        + "0000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000"
        + "0000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000";

    private static string Extract(string content) => TestDocuments.Open(content).Pages[0].ExtractText();

    private static PdfDocument OpenWithFont(string fontDictionary, string content) =>
        PdfDocument.Open(Create([content], new Dictionary<string, string> { ["F1"] = fontDictionary }));

    [Fact]
    public void ShowText_ExtractsASimpleString()
    {
        Assert.Equal("Hello World", Extract(TextAt(72, 700, "Hello World")));
    }

    [Fact]
    public void ShowTextArray_TurnsLargeGapsIntoSpacesAndIgnoresKerning()
    {
        Assert.Equal("Hello World", Extract("BT /F1 10 Tf 72 700 Td [(Hel) -20 (lo) -600 (World)] TJ ET"));
    }

    [Fact]
    public void Lines_AreInReadingOrderWhateverTheDrawingOrder()
    {
        var text = Extract(TextAt(72, 680, "second line") + TextAt(200, 700, "right") + TextAt(72, 700, "first"));
        Assert.Equal("first right\nsecond line", text);
    }

    [Fact]
    public void Lines_TolerateBaselinesThatStraddleAWholePoint()
    {
        // iText truncates the perpendicular distance to an integer and would split this into two lines.
        Assert.Equal("abcd", Extract(TextAt(72, 699.9, "ab") + TextAt(82, 700.1, "cd")));
    }

    [Fact]
    public void Operators_MoveToNextLineWithLeading()
    {
        var text = Extract("BT /F1 10 Tf 12 TL 72 700 Td (one) Tj T* (two) Tj (three) ' 1 0 (four) \" ET");
        Assert.Equal("one\ntwo\nthree\nfour", text);
    }

    [Fact]
    public void TextRise_KeepsSuperscriptsOnTheirLine()
    {
        Assert.Equal("E=mc2 ok", Extract("BT /F1 10 Tf 72 700 Td (E=mc) Tj 4 Ts (2) Tj 0 Ts ( ok) Tj ET"));
    }

    [Fact]
    public void WordSpacing_AppliesToTheSpaceCharacterOnly()
    {
        using var document = TestDocuments.Open("BT /F1 10 Tf 3 Tw 2 Tc 72 700 Td (a b) Tj ET");
        var glyphs = document.Pages[0].GetText().Glyphs;
        Assert.Equal(72, glyphs[0].Bounds.Left, 3);
        Assert.Equal(79, glyphs[1].Bounds.Left, 3);
        Assert.Equal(89, glyphs[2].Bounds.Left, 3);
    }

    [Fact]
    public void HorizontalScaling_NarrowsGlyphs()
    {
        using var document = TestDocuments.Open("BT /F1 10 Tf 50 Tz 72 700 Td (ab) Tj ET");
        var glyphs = document.Pages[0].GetText().Glyphs;
        Assert.Equal(2.5, glyphs[0].Bounds.Width, 3);
        Assert.Equal(74.5, glyphs[1].Bounds.Left, 3);
    }

    [Fact]
    public void GlyphBoxes_UseAscentAndDescentOfTheFont()
    {
        using var document = TestDocuments.Open(TextAt(72, 700, "A", 10));
        var glyph = Assert.Single(document.Pages[0].GetText().Glyphs);
        Assert.Equal(new Thor.Pdf.Geometry.PdfRectangle(72, 698, 77, 708), glyph.Bounds);
        Assert.Equal(10, glyph.FontSize, 6);
        Assert.Equal("TestMono", glyph.FontName);
    }

    [Theory]
    [InlineData("ABCDEF+TestMono", "TestMono")]
    [InlineData("TestMono", "TestMono")]
    [InlineData("ABCDEF+", "ABCDEF+")]
    [InlineData("ABCDEf+TestMono", "ABCDEf+TestMono")]
    [InlineData("ABCDEFG+TestMono", "ABCDEFG+TestMono")]
    public void GlyphFontName_DropsOnlyASixLetterSubsetTag(string baseFont, string expected)
    {
        using var document = OpenWithFont(MonoFont(baseFont), TextAt(72, 700, "ab"));
        Assert.All(document.Pages[0].GetText().Glyphs, glyph => Assert.Equal(expected, glyph.FontName));
    }

    /// <summary>
    /// Operands that are not numbers count as 0, operators with too few operands do nothing, booleans stay operands,
    /// and stray closing brackets are dropped. Numbers too large for a double count as 0.
    /// </summary>
    [Theory]
    [InlineData("BT /F1 10 Tf 72 700 Td (a) Tc (b) Tj ET", "b", 72, 698)]
    [InlineData("BT /F1 10 Tf 1 0 0 1 72 Tm (c) Tj ET", "c", 0, -2)]
    [InlineData("BT /F1 10 Tf true 72 700 Td (f) Tj ET", "f", 0, 70)]
    [InlineData("BT /F1 10 Tf 72 700 ] Td (g) Tj ET", "g", 72, 698)]
    [InlineData("BT /F1 10 Tf 72 700 Td 1" + HugeDigits + " Tc (de) Tj ET", "de", 72, 698)]
    public void Operators_ReadTheirOperandsLeniently(string content, string text, double left, double bottom)
    {
        using var document = TestDocuments.Open(content);
        var page = document.Pages[0].GetText();
        Assert.Equal(text, page.Text);
        Assert.Equal(left, page.Glyphs[0].Bounds.Left, 6);
        Assert.Equal(bottom, page.Glyphs[0].Bounds.Bottom, 6);
        Assert.Equal(left + (5 * (text.Length - 1)), page.Glyphs[^1].Bounds.Left, 6);
    }

    /// <summary>More than 4,096 operands are garbage: they are dropped, and the operator takes the first of those that remain.</summary>
    [Fact]
    public void Operators_DropOperandsBeyondTheLimit()
    {
        var garbage = string.Concat(Enumerable.Repeat("9 ", 5000));
        using var document = TestDocuments.Open("BT /F1 10 Tf " + garbage + "72 700 Td (h) Tj ET");
        var glyph = Assert.Single(document.Pages[0].GetText().Glyphs);
        Assert.Equal(9, glyph.Bounds.Left, 6);
        Assert.Equal(7, glyph.Bounds.Bottom, 6);
    }

    /// <summary>
    /// Strings and <c>TJ</c> arrays as the content reader decodes them: escapes, nesting and hexadecimal digits. Only the
    /// last operand of <c>Tj</c>, <c>'</c> and <c>TJ</c> is shown, if it has the right type; strings read before an
    /// inline image are dropped. In a <c>TJ</c> array only strings and numbers count, and nested arrays are skipped whole.
    /// </summary>
    [Theory]
    [InlineData("(a\\)b\\(c\\101) Tj", "a)b(cA", "72 77 82 87 92 97")]
    [InlineData("(a(b)c) Tj", "a(b)c", "72 77 82 87 92")]
    [InlineData("<41 42\n4> Tj", "AB@", "72 77 82")]
    [InlineData("(x) (y) Tj", "y", "72")]
    [InlineData("1 2 (z) \"", "z", "72")]
    [InlineData("[(a) [(b) [(c)]] (d)] TJ", "ad", "72 77")]
    [InlineData("[(a) /N true null foo { } << /K (x) >> >> (b)] TJ", "ab", "72 77")]
    [InlineData("[(a) -1000 (b) 200.5 (c) 1" + HugeDigits + " (d)] TJ", "abcd", "72 87 89.995 94.995")]
    [InlineData("[(a)] [(b)] TJ", "b", "72")]
    [InlineData("(a) TJ [(b)] Tj [(c)] ' () Tj <> Tj [] TJ", "", "")]
    [InlineData("(a) BI /L 1 ID x EI Tj", "", "")]
    [InlineData("[(a) (b) TJ", "", "")]
    public void ShowOperators_ReadStringsAndArrays(string operations, string text, string lefts)
    {
        using var document = TestDocuments.Open("BT /F1 10 Tf 72 700 Td " + operations + " ET");
        var page = document.Pages[0].GetText();
        Assert.Equal(text, string.Concat(page.Glyphs.Select(glyph => glyph.Text)));
        Assert.Equal(lefts, string.Join(' ', page.Glyphs.Select(glyph => Math.Round(glyph.Bounds.Left, 6).ToString(CultureInfo.InvariantCulture))));
        Assert.Empty(page.Warnings);
    }

    /// <summary>A <c>TJ</c> array may nest as deep as any other object, and no deeper.</summary>
    [Fact]
    public void ShowArrays_NestAsDeepAsOtherObjects()
    {
        static string Nested(int depth) => "BT /F1 10 Tf 72 700 Td [(a) " + new string('[', depth - 1) + new string(']', depth) + " TJ ET";

        using var deepest = TestDocuments.Open(Nested(Thor.Pdf.Parsing.PdfObjectParser.MaxNestingDepth + 1));
        Assert.Equal("a", deepest.Pages[0].GetText().Text);
        using var tooDeep = TestDocuments.Open(Nested(Thor.Pdf.Parsing.PdfObjectParser.MaxNestingDepth + 2));
        Assert.Throws<PdfLimitExceededException>(() => tooDeep.Pages[0].GetText());
    }

    /// <summary>A font dictionary written directly in the resources, not as a reference, is read once and found again from the cache.</summary>
    [Fact]
    public void InlineFontDictionaries_AreReadAndSelectedAgain()
    {
        var bytes = SinglePage(new TestPdfBuilder(), $"<< /Font << /F1 {MonoFont()} >> >>", "BT /F1 10 Tf 72 700 Td (ab) Tj /F1 10 Tf (cd) Tj /F1 12 Tf (e) Tj ET");
        using var document = PdfDocument.Open(bytes);
        var text = document.Pages[0].GetText();
        Assert.Equal("abcde", text.Text);
        Assert.All(text.Glyphs, glyph => Assert.Equal("TestMono", glyph.FontName));
        Assert.Equal(12, text.Glyphs[^1].FontSize, 6);
        Assert.Empty(text.Warnings);
    }

    [Fact]
    public void MissingFonts_AreReplacedByAFallbackWithStandardEncodingAndHalfEmWidths()
    {
        using var document = TestDocuments.Open("BT /Nope 10 Tf 72 700 Td (It's) Tj ET", "BT 72 700 Td (ok) Tj ET");
        var missing = document.Pages[0].GetText();
        Assert.Equal("It" + SimpleEncodings.Standard[0x27] + "s", missing.Text);
        Assert.All(missing.Glyphs, glyph => Assert.Equal("Fallback", glyph.FontName));
        Assert.Equal(new Thor.Pdf.Geometry.PdfRectangle(72, 697.5, 77, 707.5), missing.Glyphs[0].Bounds);
        Assert.Contains(missing.Warnings, w => w.Contains("'Nope' was not found", StringComparison.Ordinal));

        var unset = document.Pages[1].GetText();
        Assert.Equal("ok", unset.Text);
        Assert.Equal("Fallback", unset.Glyphs[0].FontName);
        Assert.Contains(unset.Warnings, w => w.Contains("before any font was selected", StringComparison.Ordinal));
    }

    [Fact]
    public void RotatedText_IsReadAlongItsDirection()
    {
        using var document = TestDocuments.Open("BT /F1 10 Tf 0 1 -1 0 300 400 Tm (Up) Tj ET");
        var text = document.Pages[0].GetText();
        Assert.Equal("Up", text.Text);
        Assert.Equal(new Thor.Pdf.Geometry.PdfRectangle(292, 400, 302, 405), text.Glyphs[0].Bounds);
    }

    [Fact]
    public void FakeBold_IsReadOnce()
    {
        Assert.Equal("Bold", Extract(TextAt(72, 700, "Bold") + TextAt(72.3, 700.2, "Bold")));
    }

    [Fact]
    public void ActualText_ReplacesTheGlyphsItCovers()
    {
        Assert.Equal("final", Extract("BT /F1 10 Tf 72 700 Td /Span << /ActualText (fi) >> BDC (X) Tj EMC (nal) Tj ET"));
        Assert.Equal("ok", Extract("BT /F1 10 Tf 72 700 Td (ok) Tj /Span << /ActualText () >> BDC (-) Tj EMC ET"));
    }

    [Fact]
    public void ActualText_IsFoundThroughNamedProperties()
    {
        var bytes = Create(["BT /F1 10 Tf 72 700 Td /Span /P1 BDC (X) Tj EMC ET"], extraResources: "/Properties << /P1 << /ActualText <FEFF00E9> >> >>");
        using var document = PdfDocument.Open(bytes);
        Assert.Equal("é", document.Pages[0].ExtractText());
    }

    [Fact]
    public void WinAnsiEncoding_DecodesAccentedCharacters()
    {
        Assert.Equal("L'école €", Extract(TextAt(72, 700, "L'école \u0080")));
    }

    [Fact]
    public void StandardEncoding_MapsQuoteRight()
    {
        using var document = OpenWithFont(MonoFont(encoding: "/StandardEncoding"), TextAt(72, 700, "It's"));
        Assert.Equal("It’s", document.Pages[0].ExtractText());
    }

    [Fact]
    public void Differences_MapGlyphNamesThroughTheAdobeGlyphList()
    {
        var font = MonoFont(encoding: "<< /BaseEncoding /WinAnsiEncoding /Differences [65 /eacute /f_i /uni0152 /g99] >>");
        using var document = OpenWithFont(font, TextAt(72, 700, "ABCD"));
        Assert.Equal("éfiŒ" + char.ConvertFromUtf32(0xFFFD), document.Pages[0].ExtractText());
    }

    /// <summary>The names a1 to a191 follow the ITC Zapf Dingbats Glyph List in that font only, as the AGL specification says.</summary>
    [Theory]
    [InlineData("<< /Type /Font /Subtype /Type1 /BaseFont /ZapfDingbats >>", "4 4", "✔ ✔")]
    [InlineData("<< /Type /Font /Subtype /Type1 /BaseFont /ABCDEF+ZapfDingbats /Encoding << /Differences [65 /a20 /a1] >> >>", "AB", "✔✁")]
    [InlineData("<< /Type /Font /Subtype /Type1 /BaseFont /Dingbats >>", "4", "✔")]
    [InlineData("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding << /Differences [65 /a20] >> >>", "A", "�")]
    public void ZapfDingbatsNames_MapThroughTheirOwnListInThatFontOnly(string font, string text, string expected)
    {
        using var document = OpenWithFont(font, TextAt(72, 700, text));
        Assert.Equal(expected, document.Pages[0].ExtractText());
    }

    /// <summary>The font program's own encoding applies only when /Encoding names no base encoding (OPT-19).</summary>
    [Theory]
    [InlineData("", "ΑβC")]
    [InlineData("/Encoding << /Differences [66 /B] >>", "ΑBC")]
    [InlineData("/Encoding /WinAnsiEncoding", "ABC")]
    [InlineData("/Encoding << /BaseEncoding /WinAnsiEncoding /Differences [66 /beta] >>", "AβC")]
    public void EmbeddedType1Encoding_AppliesOnlyWithoutABaseEncoding(string encoding, string expected)
    {
        var builder = new TestPdfBuilder();
        var program = builder.AddStream("%!PS-AdobeFont-1.0\n/Encoding 256 array\ndup 65 /Alpha put\ndup 66 /beta put\nreadonly def\ncurrentfile eexec", "/Length1 99", compress: true);
        var widths = string.Join(' ', Enumerable.Repeat(500, 224));
        var font = builder.Add($"<< /Type /Font /Subtype /Type1 /BaseFont /TestEmbedded /FirstChar 32 /LastChar 255 /Widths [{widths}] {encoding} /FontDescriptor << /Type /FontDescriptor /FontName /TestEmbedded /Flags 4 /FontFile {program} 0 R >> >>");
        Assert.Equal(expected, ReadSinglePage(builder, font, $"{builder.AddStream(TextAt(72, 700, "ABC"))} 0 R").Text);
    }

    [Fact]
    public void StandardFonts_UseBuiltInMetricsWhenWidthsAreMissing()
    {
        using var document = OpenWithFont("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>", TextAt(100, 700, "Hello", 12));
        var line = Assert.Single(document.Pages[0].GetText().Lines);
        Assert.Equal(100, line.Bounds.Left, 3);
        Assert.Equal(127.336, line.Bounds.Right, 3);
        Assert.Equal(697.516, line.Bounds.Bottom, 3);
        Assert.Equal(708.616, line.Bounds.Top, 3);
    }

    [Fact]
    public void Type3Fonts_ScaleWidthsWithTheFontMatrix()
    {
        var font = "<< /Type /Font /Subtype /Type3 /FontMatrix [0.01 0 0 0.01 0 0] /FontBBox [0 -20 100 80] /FirstChar 65 /LastChar 66 /Widths [50 50] /Encoding << /Differences [65 /A /B] >> /CharProcs << >> >>";
        using var document = OpenWithFont(font, TextAt(72, 700, "AB"));
        var glyphs = document.Pages[0].GetText().Glyphs;
        Assert.Equal("AB", document.Pages[0].ExtractText());
        Assert.Equal(77, glyphs[1].Bounds.Left, 3);
        Assert.Equal(708, glyphs[1].Bounds.Top, 3);
    }

    [Theory]
    [InlineData("[65 /a65 /a66 67 /.notdef 233 /a233]", "414243E9", "AB�é")]
    [InlineData("[65 /a65 /a66 67 /a1 233 /a233]", "414243E9", "����")]
    [InlineData("[39 /a39 46 /a46 48 /a48 /a49 136 /a136]", "27302E3188", "�0.1�")]
    [InlineData("[34 /a34 49 /a49 /a50 92 /a92 97 /a97 123 /a123]", "5C61227B3132", "“a”–12")]
    [InlineData("[21 /a21 97 /a97 123 /a123]", "617B15", "a{–")]
    public void Type3FontsNamedAfterTheirCodes_ReadTheTexEncodingOnlyWhenEveryNameFollowsItsCode(string differences, string codes, string expected)
    {
        // /a1 at code 67 is not TeX's convention (ZapfDingbats names its glyphs a1 to a191 at other codes). A font with
        // no letter may be TS1: only its digits and the punctuation TS1 shares with T1 are read. OT1's quotes and dashes
        // make a font OT1 unless it also uses 16 to 31, where T1 has its own.
        var font = $"<< /Type /Font /Subtype /Type3 /FontMatrix [0.01 0 0 0.01 0 0] /FontBBox [0 -20 100 80] /FirstChar 0 /LastChar 255 /Widths [{string.Join(' ', Enumerable.Repeat(50, 256))}] /Encoding << /Differences {differences} >> /CharProcs << >> >>";
        using var document = OpenWithFont(font, $"BT /F1 10 Tf 72 700 Td <{codes}> Tj ET");
        Assert.Equal(expected, document.Pages[0].ExtractText());
    }

    [Fact]
    public void CompositeFonts_DecodeThroughToUnicodeAndUseCidWidths()
    {
        var builder = new TestPdfBuilder();
        var font = AddCidFont(builder, "2 beginbfchar\n<0003> <0020>\n<0005> <FB01>\nendbfchar\n1 beginbfrange\n<000A> <000C> <0048>\nendbfrange\n1 beginbfrange\n<0010> <0011> [<00E9> <D83DDE00>]\nendbfrange");
        var bytes = SinglePage(builder, $"<< /Font << /F2 {font} 0 R >> >>", "BT /F2 10 Tf 72 700 Td <000A000B0003000C000500100011> Tj ET");

        using var document = PdfDocument.Open(bytes);
        var text = document.Pages[0].GetText();
        Assert.Equal("HI Jﬁé\U0001F600", text.Text);
        Assert.Equal("TestCID", text.Glyphs[0].FontName);
        Assert.Equal(new[] { 72, 79, 86, 88.5, 95.5, 101.5 }, text.Glyphs.Take(6).Select(g => Math.Round(g.Bounds.Left, 3)));
        Assert.Equal(709, text.Glyphs[0].Bounds.Top, 3);
    }

    [Fact]
    public void VerticalFonts_AdvanceDownwards()
    {
        var builder = new TestPdfBuilder();
        var font = AddCidFont(builder, "1 beginbfrange\n<0001> <0002> <0041>\nendbfrange", "/Identity-V", "/DW 1000");
        var bytes = SinglePage(builder, $"<< /Font << /F2 {font} 0 R >> >>", "BT /F2 10 Tf 300 700 Td <00010002> Tj ET");

        using var document = PdfDocument.Open(bytes);
        var glyphs = document.Pages[0].GetText().Glyphs;
        Assert.Equal("AB", document.Pages[0].ExtractText());
        Assert.Equal(690, glyphs[1].Bounds.Top, 3);
    }

    [Fact]
    public void FormXObjects_AreDrawnWithTheirMatrix()
    {
        var builder = new TestPdfBuilder();
        var font = builder.Add(MonoFont());
        var form = builder.AddStream(TextAt(0, 0, "In form"), "/Type /XObject /Subtype /Form /BBox [0 0 200 50] /Matrix [1 0 0 1 100 500]");
        var bytes = SinglePage(builder, $"<< /Font << /F1 {font} 0 R >> /XObject << /X1 {form} 0 R >> >>", "q 1 0 0 1 10 0 cm /X1 Do Q " + TextAt(72, 700, "Page"));

        using var document = PdfDocument.Open(bytes);
        var text = document.Pages[0].GetText();
        Assert.Equal("Page\nIn form", text.Text);
        Assert.Equal(110, text.Lines[1].Bounds.Left, 3);
    }

    [Fact]
    public void FormXObjects_ThatDrawThemselvesAreSkippedWithAWarning()
    {
        var builder = new TestPdfBuilder();
        var font = builder.Add(MonoFont());
        var form = builder.Reserve();
        var formContent = TextAt(0, 0, "Loop") + "/Self Do";
        builder.Set(form, $"<< /Type /XObject /Subtype /Form /BBox [0 0 10 10] /Resources << /Font << /F1 {font} 0 R >> /XObject << /Self {form} 0 R >> >> /Length {formContent.Length} >>\nstream\n{formContent}\nendstream");
        var bytes = SinglePage(builder, $"<< /XObject << /X1 {form} 0 R >> >>", "/X1 Do");

        using var document = PdfDocument.Open(bytes);
        var text = document.Pages[0].GetText();
        Assert.Equal("Loop", text.Text);
        Assert.Contains(text.Warnings, w => w.Contains("Self", StringComparison.Ordinal));
    }

    [Fact]
    public void InlineImages_AreSkipped()
    {
        var content = "q BI /W 2 /H 2 /BPC 8 /CS /G ID \u0001EI\u0002\u0003 EI Q " + TextAt(72, 700, "After image");
        Assert.Equal("After image", Extract(content));
    }

    [Fact]
    public void MissingFonts_FallBackAndReportAWarning()
    {
        using var document = TestDocuments.Open("BT /Nope 10 Tf 72 700 Td (Still here) Tj ET");
        var text = document.Pages[0].GetText();
        Assert.Equal("Still here", text.Text);
        Assert.Contains(text.Warnings, w => w.Contains("Nope", StringComparison.Ordinal));
    }

    [Fact]
    public void ContentArrays_AreConcatenated()
    {
        var builder = new TestPdfBuilder();
        var font = builder.Add(MonoFont());
        var first = builder.AddStream("BT /F1 10 Tf 72 700 Td (Split) Tj", compress: true);
        var second = builder.AddStream("( content) Tj ET");
        var pages = builder.Reserve();
        var page = builder.Add($"<< /Type /Page /Parent {pages} 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 {font} 0 R >> >> /Contents [{first} 0 R {second} 0 R] >>");
        builder.Set(pages, $"<< /Type /Pages /Kids [{page} 0 R] /Count 1 >>");
        var catalog = builder.Add($"<< /Type /Catalog /Pages {pages} 0 R >>");

        using var document = PdfDocument.Open(builder.Build(catalog));
        Assert.Equal("Split content", document.Pages[0].ExtractText());
    }

    /// <summary>Parts are joined by a newline, which ends a comment and splits tokens; a lone part's end of data does the same (OPT-08).</summary>
    [Theory]
    [InlineData("Split", "BT /F1 10 Tf 72 700 Td (Split)", "Tj ET")]
    [InlineData("AB", "BT /F1 10 Tf 72 700 Td (A) Tj % no newline", "(B) Tj ET")]
    [InlineData("Kept", "BT /F1 10 Tf 72 700 Td (Kept) Tj ET (dangling")]
    [InlineData("Kept", "BT /F1 10 Tf 72 700 Td (Kept) Tj ET BI /W 1 /H 1 ID x")]
    [InlineData("Kept", "BT /F1 10 Tf 72 700 Td (Kept) Tj ET % comment")]
    [InlineData("Kept", "BT /F1 10 Tf 72 700 Td (Kept) Tj ET [(a) <41")]
    public void ContentParts_AreJoinedBetweenTokens(string expected, params string[] parts)
    {
        var builder = new TestPdfBuilder();
        var font = builder.Add(MonoFont());
        var streams = parts.Select((part, index) => $"{builder.AddStream(part, compress: index % 2 == 0)} 0 R");
        Assert.Equal(expected, ReadSinglePage(builder, font, $"[{string.Join(' ', streams)}]").Text);
    }

    [Fact]
    public void ContentParts_ThatCannotBeDecoded_AreSkippedWithAWarning()
    {
        var builder = new TestPdfBuilder();
        var font = builder.Add(MonoFont());
        var broken = builder.AddStream("garbage", "/Filter /MadeUpDecode");
        var good = builder.AddStream("BT /F1 10 Tf 72 700 Td (Kept) Tj ET");

        var text = ReadSinglePage(builder, font, $"[{broken} 0 R {good} 0 R]");
        Assert.Equal("Kept", text.Text);
        Assert.Contains(text.Warnings, w => w.Contains("MadeUpDecode", StringComparison.Ordinal));
    }

    private static PdfPageText ReadSinglePage(TestPdfBuilder builder, int font, string contents)
    {
        var pages = builder.Reserve();
        var page = builder.Add($"<< /Type /Page /Parent {pages} 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 {font} 0 R >> >> /Contents {contents} >>");
        builder.Set(pages, $"<< /Type /Pages /Kids [{page} 0 R] /Count 1 >>");
        using var document = PdfDocument.Open(builder.Build(builder.Add($"<< /Type /Catalog /Pages {pages} 0 R >>")));
        return document.Pages[0].GetText();
    }

    [Fact]
    public void ExtractText_JoinsPagesWithFormFeeds()
    {
        using var document = TestDocuments.Open(TextAt(72, 700, "One"), TextAt(72, 700, "Two"));
        Assert.Equal("One\fTwo", document.ExtractText());
    }
}
