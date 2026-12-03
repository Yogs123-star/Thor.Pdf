// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Text;
using Thor.Pdf.Document;
using Thor.Pdf.Drawing;
using Thor.Pdf.Model;
using Thor.Pdf.Tests.TestSupport;

namespace Thor.Pdf.Tests.Drawing;

/// <summary>Text is drawn with the 14 standard fonts, measured from their AFM metrics, and read back by the extractor.</summary>
public sealed class TextTests
{
    private static readonly string[] FontNames =
    [
        "Helvetica", "Helvetica-Bold", "Helvetica-Oblique", "Helvetica-BoldOblique",
        "Times-Roman", "Times-Bold", "Times-Italic", "Times-BoldItalic",
        "Courier", "Courier-Bold", "Courier-Oblique", "Courier-BoldOblique",
        "Symbol", "ZapfDingbats",
    ];

    public static TheoryData<string> AllFonts() => new(FontNames);

    private static PdfStandardFont FontNamed(string name) => PdfStandardFont.All.Single(font => font.Name == name);

    private static PdfDocument Drawn(Action<PdfCanvas> draw)
    {
        using var document = PdfDocument.Create();
        document.AddBlankPage(400, 200);
        using (var canvas = document.DrawOnPage(0))
        {
            draw(canvas);
        }

        using var output = new MemoryStream();
        document.Save(output);
        return PdfDocument.Open(output.ToArray());
    }

    private static PdfDictionary PageObject(PdfDocument document)
    {
        var tree = (PdfDictionary)document.Resolve(document.Catalog["Pages"]);
        return (PdfDictionary)document.Resolve(((PdfArray)document.Resolve(tree["Kids"]))[0]);
    }

    private static PdfDictionary Fonts(PdfDocument document) =>
        (PdfDictionary)document.Resolve(((PdfDictionary)document.Resolve(PageObject(document)["Resources"]))["Font"]);

    private static string Content(PdfDocument document)
    {
        var contents = document.Resolve(PageObject(document)["Contents"]);
        var items = contents is PdfArray array ? array.ToArray() : [contents];
        return string.Concat(items.Select(item => Encoding.ASCII.GetString(((PdfStream)document.Resolve(item)).GetData())));
    }

    [Fact]
    public void TheFourteenFonts_AreListedWithTheirPostScriptNames()
    {
        Assert.Equal(FontNames, PdfStandardFont.All.Select(font => font.Name));
        Assert.Same(PdfStandardFont.Helvetica, FontNamed("Helvetica"));
        Assert.Same(PdfStandardFont.ZapfDingbats, FontNamed("ZapfDingbats"));
    }

    [Fact]
    public void TextIsMeasured_FromTheAfmWidths()
    {
        // Helvetica: H 722, e 556, l 222, o 556.
        Assert.Equal(22.78, PdfStandardFont.Helvetica.MeasureText("Hello", 10), 10);
        Assert.Equal(6 * 600 * 12 / 1000.0, PdfStandardFont.Courier.MeasureText("abc € ", 12), 10);
        Assert.Equal(0, PdfStandardFont.TimesRoman.MeasureText(string.Empty, 12));
    }

    [Fact]
    public void Text_IsWrittenBetweenBTAndETWithItsFontSizeAndPosition()
    {
        using var reread = Drawn(canvas => canvas.DrawText("Hi", PdfStandardFont.Helvetica, 12, 72, 100.5));

        Assert.Contains("BT\n/F1 12 Tf\n72 100.5 Td\n<4869> Tj\nET\n", Content(reread), StringComparison.Ordinal);
        var font = (PdfDictionary)reread.Resolve(Fonts(reread)["F1"]);
        Assert.Equal(new PdfName("Font"), font["Type"]);
        Assert.Equal(new PdfName("Type1"), font["Subtype"]);
        Assert.Equal(new PdfName("Helvetica"), font["BaseFont"]);
        Assert.Equal(new PdfName("WinAnsiEncoding"), font["Encoding"]);
    }

    [Theory]
    [MemberData(nameof(AllFonts))]
    public void TextInEachFont_IsReadBackIdentical(string name)
    {
        var text = name switch
        {
            "Symbol" => "αβγ∑∞",
            "ZapfDingbats" => "✓✈❤",
            _ => "Déjà vu : « œuvre » à 20 € — fin.",
        };
        using var reread = Drawn(canvas => canvas.DrawText(text, FontNamed(name), 12, 20, 100));

        Assert.Equal(text, reread.Pages[0].ExtractText().Trim());
        var font = (PdfDictionary)reread.Resolve(Fonts(reread)["F1"]);
        Assert.Equal(new PdfName(name), font["BaseFont"]);
        Assert.Equal(name is "Symbol" or "ZapfDingbats", !font.ContainsKey("Encoding"));
    }

    [Theory]
    [InlineData("Symbol", "∑", "2211")]
    [InlineData("Symbol", "Δ", "2206")]
    [InlineData("ZapfDingbats", "✓", "2713")]
    [InlineData("ZapfDingbats", "❤", "2764")]
    public void SymbolicFonts_CarryAToUnicodeCMap_ForReadersWithoutTheirGlyphLists(string name, string text, string unicode)
    {
        // MuPDF reads ZapfDingbats codes as Latin letters without it.
        using var reread = Drawn(canvas => canvas.DrawText(text, FontNamed(name), 12, 20, 100));

        var font = (PdfDictionary)reread.Resolve(Fonts(reread)["F1"]);
        var cmap = Encoding.ASCII.GetString(((PdfStream)reread.Resolve(font["ToUnicode"])).GetData());
        Assert.Contains("<00> <FF>", cmap, StringComparison.Ordinal);
        Assert.Contains($"<{FontNamed(name).Encode(text)[0]:X2}> <{unicode}>\n", cmap, StringComparison.Ordinal);
        Assert.Equal(text == "Δ" ? "∆" : text, reread.Pages[0].ExtractText().Trim());
    }

    [Fact]
    public void LatinFonts_HaveNoToUnicodeCMap()
    {
        using var reread = Drawn(canvas => canvas.DrawText("Hi", PdfStandardFont.Helvetica, 12, 20, 100));

        Assert.False(((PdfDictionary)reread.Resolve(Fonts(reread)["F1"])).ContainsKey("ToUnicode"));
    }

    [Fact]
    public void TheGlyphsOfReadText_AreWhereTheyWereDrawn()
    {
        using var reread = Drawn(canvas => canvas.DrawText("Hello", PdfStandardFont.Helvetica, 10, 50, 80));

        var glyphs = reread.Pages[0].GetText().Glyphs;
        Assert.Equal(5, glyphs.Count);
        Assert.Equal(50, glyphs[0].Bounds.Left, 6);
        Assert.Equal(50 + PdfStandardFont.Helvetica.MeasureText("Hello", 10), glyphs[4].Bounds.Right, 6);
    }

    [Fact]
    public void AFontDrawnTwice_IsAddedOnceAndKeepsItsName()
    {
        using var document = PdfDocument.Create();
        document.AddBlankPage(400, 200);
        document.AddBlankPage(400, 200);
        foreach (var (page, y) in new[] { (0, 100), (0, 50), (1, 100) })
        {
            using var canvas = document.DrawOnPage(page);
            canvas.DrawText("a", PdfStandardFont.TimesRoman, 10, 10, y)
                .DrawText("b", PdfStandardFont.Courier, 10, 20, y)
                .DrawText("c", PdfStandardFont.TimesRoman, 10, 30, y);
        }

        using var output = new MemoryStream();
        document.Save(output);
        using var reread = PdfDocument.Open(output.ToArray());
        var fonts = Fonts(reread);
        Assert.Equal(["F1", "F2"], fonts.Keys.Order());
        var tree = (PdfDictionary)reread.Resolve(reread.Catalog["Pages"]);
        var second = (PdfDictionary)reread.Resolve(((PdfArray)reread.Resolve(tree["Kids"]))[1]);
        var secondFonts = (PdfDictionary)reread.Resolve(((PdfDictionary)reread.Resolve(second["Resources"]))["Font"]);
        Assert.Equal(fonts["F1"], secondFonts["F1"]);
        Assert.Equal("abcabc", reread.Pages[0].ExtractText().Replace(" ", string.Empty, StringComparison.Ordinal).Replace("\n", string.Empty, StringComparison.Ordinal));
    }

    [Fact]
    public void TextInColour_IsPaintedWithTheFillColour()
    {
        using var document = PdfDocument.Create();
        document.AddBlankPage(400, 200);
        using (var canvas = document.DrawOnPage(0))
        {
            canvas.SetFillColor(PdfColor.Rgb(1, 0, 0)).DrawText("Rouge", PdfStandardFont.HelveticaBold, 20, 10, 10);
        }

        using var output = new MemoryStream();
        document.Save(output);
        using var reread = PdfDocument.Open(output.ToArray());
        Assert.Equal("Rouge", reread.Pages[0].ExtractText().Trim());
        Assert.Contains("1 0 0 rg\nBT\n", Content(reread), StringComparison.Ordinal);
    }

    [Fact]
    public void CharactersTheFontCannotShow_AreRefusedBeforeAnythingIsWritten()
    {
        using var document = PdfDocument.Create();
        document.AddBlankPage(400, 200);
        using var canvas = document.DrawOnPage(0);

        var error = Assert.Throws<ArgumentException>(() => canvas.DrawText("ab中", PdfStandardFont.Helvetica, 10, 0, 0));
        Assert.Equal("text", error.ParamName);
        Assert.Throws<ArgumentException>(() => canvas.DrawText("a\nb", PdfStandardFont.Helvetica, 10, 0, 0));
        Assert.Throws<ArgumentException>(() => canvas.DrawText("\U0001F600", PdfStandardFont.Helvetica, 10, 0, 0));
        Assert.Throws<ArgumentException>(() => canvas.DrawText("é", PdfStandardFont.Symbol, 10, 0, 0));
        Assert.Throws<ArgumentException>(() => PdfStandardFont.ZapfDingbats.MeasureText("a", 10));
        Assert.Throws<ArgumentNullException>(() => canvas.DrawText(null!, PdfStandardFont.Helvetica, 10, 0, 0));
        Assert.Throws<ArgumentNullException>(() => canvas.DrawText("a", (PdfStandardFont)null!, 10, 0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => canvas.DrawText("a", PdfStandardFont.Helvetica, double.NaN, 0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => canvas.DrawText("a", PdfStandardFont.Helvetica, 10, double.PositiveInfinity, 0));
        canvas.MoveTo(0, 0);
        Assert.Throws<InvalidOperationException>(() => canvas.DrawText("a", PdfStandardFont.Helvetica, 10, 0, 0));
    }

    [Fact]
    public void TextOverAPageWithItsOwnFont_TakesTheNextFreeNameAndBothAreRead()
    {
        using var document = TestDocuments.Open(TestDocuments.TextAt(72, 700, "Kept text"));
        using (var canvas = document.DrawOnPage(0))
        {
            canvas.DrawText("Added", PdfStandardFont.CourierBold, 10, 72, 600);
        }

        using var output = new MemoryStream();
        document.Save(output, new PdfSaveOptions { Incremental = true });
        using var reread = PdfDocument.Open(output.ToArray());
        Assert.Equal("Kept text\nAdded", reread.Pages[0].ExtractText());
        var fonts = Fonts(reread);
        Assert.Equal(["F1", "F2"], fonts.Keys.Order());
        Assert.Equal(new PdfName("Courier-Bold"), ((PdfDictionary)reread.Resolve(fonts["F2"]))["BaseFont"]);
    }

    [Fact]
    public void WinAnsiCharacters_AreWrittenWithTheirAnnexDCodes()
    {
        // Euro, e acute, bullet, no-break space, soft hyphen, oe, em dash.
        using var reread = Drawn(canvas => canvas.DrawText("€é•\u00A0\u00ADœ—", PdfStandardFont.TimesRoman, 10, 0, 0));

        Assert.Contains("<80E995A0AD9C97> Tj", Content(reread), StringComparison.Ordinal);
        foreach (var unused in new[] { "\u007F", "\u0080", "\u0081", "\u009D" })
        {
            Assert.Throws<ArgumentException>(() => PdfStandardFont.TimesRoman.MeasureText(unused, 10));
        }
    }

    [Fact]
    public void SymbolTakesGreekCapitalDeltaOmegaAndMu_ForItsSignGlyphs()
    {
        using var reread = Drawn(canvas => canvas.DrawText("ΔΩμ∆Ωµ", PdfStandardFont.Symbol, 10, 0, 0));

        Assert.Contains("<44576D44576D> Tj", Content(reread), StringComparison.Ordinal);
    }

    [Fact]
    public void AFontDrawnInTwoDocuments_IsAddedToEach()
    {
        using var first = Drawn(canvas => canvas.DrawText("one", PdfStandardFont.Helvetica, 10, 0, 0));
        using var second = Drawn(canvas => canvas.DrawText("two", PdfStandardFont.Helvetica, 10, 0, 0));

        Assert.Equal("one", first.Pages[0].ExtractText().Trim());
        Assert.Equal("two", second.Pages[0].ExtractText().Trim());
        Assert.IsType<PdfDictionary>(second.Resolve(Fonts(second)["F1"]));
    }

    [Fact]
    public void AFontFirstUsedFromManyThreads_MeasuresTheSame()
    {
        var widths = new double[64];
        Parallel.For(0, widths.Length, i => widths[i] = PdfStandardFont.TimesBoldItalic.MeasureText("Déjà vu", 10));

        Assert.All(widths, width => Assert.Equal(widths[0], width));
        Assert.True(widths[0] > 0);
    }

    [Fact]
    public void EmptyText_WritesNothing()
    {
        using var reread = Drawn(canvas => canvas.DrawText(string.Empty, PdfStandardFont.Helvetica, 10, 0, 0));

        Assert.False(((PdfDictionary)reread.Resolve(PageObject(reread)["Resources"])).ContainsKey("Font"));
    }
}
