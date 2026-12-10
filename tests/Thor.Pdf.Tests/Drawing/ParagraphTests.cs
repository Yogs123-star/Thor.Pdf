// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Thor.Pdf.Document;
using Thor.Pdf.Drawing;

namespace Thor.Pdf.Tests.Drawing;

/// <summary>Text is broken into lines and drawn as paragraphs, aligned, and read back where it was placed.</summary>
public sealed class ParagraphTests
{
    // Courier: every glyph 600 units, so 6 units wide at size 10.
    private static readonly PdfStandardFont Mono = PdfStandardFont.Courier;

    private static readonly PdfEmbeddedFont Glyf =
        PdfEmbeddedFont.FromFile(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Fonts", "test-glyf.ttf"));

    private static PdfDocument Drawn(Action<PdfCanvas> draw)
    {
        using var document = PdfDocument.Create();
        document.AddBlankPage(400, 400);
        using (var canvas = document.DrawOnPage(0))
        {
            draw(canvas);
        }

        using var output = new MemoryStream();
        document.Save(output);
        return PdfDocument.Open(output.ToArray());
    }

    private static string PageContent(PdfDocument document)
    {
        var tree = (Thor.Pdf.Model.PdfDictionary)document.Resolve(document.Catalog["Pages"]!);
        var page = (Thor.Pdf.Model.PdfDictionary)document.Resolve(((Thor.Pdf.Model.PdfArray)document.Resolve(tree["Kids"]!))[0]);
        var contents = document.Resolve(page["Contents"]!);
        var items = contents is Thor.Pdf.Model.PdfArray array ? array.ToArray() : [contents];
        return string.Concat(items.Select(item => System.Text.Encoding.ASCII.GetString(((Thor.Pdf.Model.PdfStream)document.Resolve(item)).GetData())));
    }

    [Theory]
    [InlineData("aaa bbb ccc ddd", 60, new[] { "aaa bbb", "ccc ddd" })]
    [InlineData("aaaa bbbbb", 60, new[] { "aaaa bbbbb" })] // Exactly the width.
    [InlineData("  aaa    bbb  ", 60, new[] { "aaa bbb" })] // Runs of spaces are one, ends dropped.
    [InlineData("a\nb\r\nc\rd", 60, new[] { "a", "b", "c", "d" })]
    [InlineData("a\n\nb", 60, new[] { "a", "", "b" })]
    [InlineData("", 60, new[] { "" })]
    [InlineData("abcdefghijklmnop", 30, new[] { "abcde", "fghij", "klmno", "p" })] // Too long a word, broken.
    [InlineData("ab abcdefghijk cd", 30, new[] { "ab", "abcde", "fghij", "k cd" })]
    [InlineData("abc", 1, new[] { "a", "b", "c" })] // At least one character per line.
    public void Lines_BreakBetweenWordsAndInsideTooLongOnes(string text, double width, string[] lines) =>
        Assert.Equal(lines, Mono.BreakLines(text, 10, width));

    [Fact]
    public void ASurrogatePair_IsNeverBroken()
    {
        const string text = "\U0001D400\U0001D400";

        Assert.Equal(["\U0001D400", "\U0001D400"], Glyf.BreakLines(text, 10, 0.1));
    }

    [Theory]
    [InlineData(0, 10)]
    [InlineData(-1, 10)]
    [InlineData(double.NaN, 10)]
    [InlineData(10, 0)]
    [InlineData(10, double.PositiveInfinity)]
    public void BreakingWithAWrongSizeOrWidth_IsRefused(double size, double width) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => Mono.BreakLines("a", size, width));

    [Fact]
    public void ACharacterTheFontCannotShow_IsRefused() =>
        Assert.Throws<ArgumentException>(() => Mono.BreakLines("a 中", 10, 100));

    [Fact]
    public void AParagraph_IsReadBackLineByLine()
    {
        using var reread = Drawn(canvas => canvas.DrawParagraph("aaa bbb ccc ddd\neee", Mono, 10, 20, 300, 60));

        Assert.Equal("aaa bbb\nccc ddd\neee", reread.Pages[0].ExtractText());
    }

    [Fact]
    public void Lines_AreOneLineBoxApart_TheFirstBaselineBelowHalfTheLeadingAndTheAscent()
    {
        double height = 0;
        using var reread = Drawn(canvas => height = canvas.DrawParagraph("aaa bbb ccc", Mono, 10, 20, 300, 40, lineSpacing: 1.5));

        // Courier: ascent 629, descent -157; line box 15, half leading (15 - 7.86) / 2.
        var lines = reread.Pages[0].GetText().Lines;
        Assert.Equal(3, lines.Count);
        Assert.Equal(45, height, 9);
        for (var i = 1; i < 3; i++)
        {
            Assert.Equal(15, lines[i - 1].Glyphs[0].Bounds.Bottom - lines[i].Glyphs[0].Bounds.Bottom, 6);
        }

        // 300 - (15 - 7.86) / 2 - 6.29 = 290.14.
        var matrices = PageContent(reread).Split('\n').Where(line => line.EndsWith(" Tm", StringComparison.Ordinal)).ToArray();
        Assert.Equal(3, matrices.Length);
        Assert.Equal(290.14, double.Parse(matrices[0].Split(' ')[5], System.Globalization.CultureInfo.InvariantCulture), 9);
    }

    [Theory]
    [InlineData(PdfTextAlignment.Left, 20)]
    [InlineData(PdfTextAlignment.Center, 20 + 9)] // 42 wide in 60.
    [InlineData(PdfTextAlignment.Right, 20 + 18)]
    public void Lines_SitWhereTheAlignmentPutsThem(PdfTextAlignment alignment, double left)
    {
        using var reread = Drawn(canvas => canvas.DrawParagraph("aaa bbb", Mono, 10, 20, 300, 60, alignment));

        var glyphs = reread.Pages[0].GetText().Glyphs;
        Assert.Equal(left, glyphs[0].Bounds.Left, 6);
        Assert.Equal(left + 42, glyphs[^1].Bounds.Right, 6);
    }

    [Theory]
    [InlineData("standard")]
    [InlineData("embedded")]
    public void JustifiedLines_FillTheWidth_ExceptTheLastOfEachParagraph(string kind)
    {
        PdfDrawingFont font = kind == "standard" ? PdfStandardFont.TimesRoman : Glyf;
        const string text = "one two three four five six seven eight nine ten\nlast line";
        var expected = font.BreakLines(text, 9.7, 150.3);
        using var reread = Drawn(canvas => canvas.DrawParagraph(text, font, 9.7, 20.1, 300, 150.3, PdfTextAlignment.Justify));

        var lines = reread.Pages[0].GetText().Lines;
        Assert.Equal(expected.Count, lines.Count);
        Assert.Equal(string.Join('\n', expected), reread.Pages[0].ExtractText());
        for (var i = 0; i < lines.Count; i++)
        {
            var (start, end) = (lines[i].Glyphs[0].Bounds.Left, lines[i].Glyphs[^1].Bounds.Right);
            Assert.Equal(20.1, start, 6);
            var last = expected[i].EndsWith("ten", StringComparison.Ordinal) || i == lines.Count - 1;
            Assert.Equal(last ? 20.1 + font.MeasureText(expected[i], 9.7) : 20.1 + 150.3, end, 6);
        }
    }

    [Fact]
    public void ALineOfOneWord_IsNotSpread()
    {
        using var reread = Drawn(canvas => canvas.DrawParagraph("word\nend", Mono, 10, 20, 300, 100, PdfTextAlignment.Justify));

        Assert.Equal(20 + 24, reread.Pages[0].GetText().Lines[0].Glyphs[^1].Bounds.Right, 6);
    }

    [Fact]
    public void TheHeight_CountsEmptyLines_AndAnEmptyTextDrawsNothing()
    {
        double height = 0, empty = 0;
        using var reread = Drawn(canvas =>
        {
            height = canvas.DrawParagraph("a\n\nb", Mono, 10, 20, 300, 100);
            empty = canvas.DrawParagraph(string.Empty, Mono, 10, 20, 100, 100);
        });

        Assert.Equal(36, height, 9);
        Assert.Equal(12, empty, 9);
        Assert.Equal("a\nb", reread.Pages[0].ExtractText()); // The extractor gives no empty line, but b is two lines below a.
        var lines = reread.Pages[0].GetText().Lines;
        Assert.Equal(24, lines[0].Glyphs[0].Bounds.Bottom - lines[1].Glyphs[0].Bounds.Bottom, 6);
    }

    [Fact]
    public void WrongArguments_AreRefusedBeforeAnythingIsWritten()
    {
        using var document = PdfDocument.Create();
        document.AddBlankPage(400, 400);
        var canvas = document.DrawOnPage(0);

        Assert.Throws<ArgumentNullException>(() => canvas.DrawParagraph(null!, Mono, 10, 0, 0, 10));
        Assert.Throws<ArgumentNullException>(() => canvas.DrawParagraph("a", null!, 10, 0, 0, 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => canvas.DrawParagraph("a", Mono, 10, double.NaN, 0, 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => canvas.DrawParagraph("a", Mono, 10, 0, 0, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => canvas.DrawParagraph("a", Mono, 10, 0, 0, 10, lineSpacing: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => canvas.DrawParagraph("a", Mono, 10, 0, 0, 10, (PdfTextAlignment)9));
        Assert.Throws<ArgumentException>(() => canvas.DrawParagraph("a 中", Mono, 10, 0, 0, 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => canvas.DrawParagraph("a", Mono, 1e39, 0, 0, 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => canvas.DrawParagraph("a", Mono, 10, 3e38, 0, 3e38, PdfTextAlignment.Right));
        Assert.Throws<ArgumentOutOfRangeException>(() => canvas.DrawParagraph("zz\nzz", Glyf, 1e38, 0, -3e38, 1e40));
        canvas.Dispose();

        using var output = new MemoryStream();
        document.Save(output);
        using var reread = PdfDocument.Open(output.ToArray());
        var tree = (Thor.Pdf.Model.PdfDictionary)reread.Resolve(reread.Catalog["Pages"]!);
        var page = (Thor.Pdf.Model.PdfDictionary)reread.Resolve(((Thor.Pdf.Model.PdfArray)reread.Resolve(tree["Kids"]!))[0]);
        Assert.False(page.ContainsKey("Contents"));
        Assert.False(page.ContainsKey("Resources") && ((Thor.Pdf.Model.PdfDictionary)reread.Resolve(page["Resources"]!)).ContainsKey("Font"));
    }

    [Theory]
    [InlineData(PdfTextAlignment.Center)]
    [InlineData(PdfTextAlignment.Right)]
    public void ACharacterWiderThanTheColumn_StartsAtTheLeftEdge(PdfTextAlignment alignment)
    {
        using var reread = Drawn(canvas => canvas.DrawParagraph("ab", Mono, 10, 20, 300, 1, alignment));

        Assert.All(reread.Pages[0].GetText().Glyphs, glyph => Assert.Equal(20, glyph.Bounds.Left, 6));
    }

    [Fact]
    public void AJustifiedLineWithOneSpace_PutsTheWholeRoomThere()
    {
        using var reread = Drawn(canvas => canvas.DrawParagraph("ab cd ef", Mono, 10, 20, 300, 40, PdfTextAlignment.Justify));

        // "ab cd" is 30 wide in 40: the space takes 10 more, so d ends at 60 and its TJ adjustment is -1000.
        var glyphs = reread.Pages[0].GetText().Lines[0].Glyphs;
        Assert.Equal(60, glyphs[^1].Bounds.Right, 6);
        Assert.Contains("[<616220> -1000 <6364>] TJ", PageContent(reread), StringComparison.Ordinal);
    }

    [Fact]
    public void TheFonts_GiveTheirAscentAndDescent()
    {
        Assert.Equal((718, -207), (PdfStandardFont.Helvetica.Ascent, PdfStandardFont.Helvetica.Descent));
        Assert.Equal((800, -200), (Glyf.Ascent, Glyf.Descent));
    }

    [Fact]
    public void ALongParagraph_GoesOnToNewPages_InsertedAfterItsPage()
    {
        using var document = PdfDocument.Create();
        document.AddBlankPage(595, 842);
        document.AddBlankPage(595, 842); // A page after: the paragraph's pages go before it.
        var words = Enumerable.Range(1, 1500).Select(i => $"mot{i}").ToList();
        var end = document.DrawParagraph(0, string.Join(' ', words), PdfStandardFont.Helvetica, 11, 72, 770, 451, bottom: 72, PdfTextAlignment.Justify, continuationTop: 800);

        Assert.True(end.PageIndex >= 1, $"ended on page {end.PageIndex}");
        Assert.Equal(end.PageIndex + 2, document.Pages.Count);
        Assert.InRange(end.Bottom, 72, 800);
        using var output = new MemoryStream();
        document.Save(output);
        using var reread = PdfDocument.Open(output.ToArray());
        var text = string.Concat(Enumerable.Range(0, end.PageIndex + 1).Select(p => reread.Pages[p].ExtractText() + " "));
        Assert.Equal(words, text.Split((char[])[' ', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries));
        Assert.Empty(reread.Pages[end.PageIndex + 1].ExtractText().Trim());
        Assert.Throws<ArgumentException>(() => document.DrawParagraph(0, "x", PdfStandardFont.Helvetica, 11, 72, 100, 451, bottom: 95));
    }
}
