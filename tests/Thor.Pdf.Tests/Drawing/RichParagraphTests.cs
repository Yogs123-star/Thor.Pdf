// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Thor.Pdf.Document;
using Thor.Pdf.Drawing;

namespace Thor.Pdf.Tests.Drawing;

/// <summary>Paragraphs of several runs: words across runs, lines as high as their tallest run, colours and lines.</summary>
public sealed class RichParagraphTests
{
    private static readonly PdfStandardFont Mono = PdfStandardFont.Courier;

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

    private static string Content(PdfDocument document)
    {
        var tree = (Thor.Pdf.Model.PdfDictionary)document.Resolve(document.Catalog["Pages"]!);
        var page = (Thor.Pdf.Model.PdfDictionary)document.Resolve(((Thor.Pdf.Model.PdfArray)document.Resolve(tree["Kids"]!))[0]);
        var contents = document.Resolve(page["Contents"]!);
        var items = contents is Thor.Pdf.Model.PdfArray array ? array.ToArray() : [contents];
        return string.Concat(items.Select(item => System.Text.Encoding.ASCII.GetString(((Thor.Pdf.Model.PdfStream)document.Resolve(item)).GetData())));
    }

    [Fact]
    public void Runs_AreReadBackAsOneText_AndAWordAcrossRunsIsNotBroken()
    {
        // 6 units a character at size 10: "aaa bbb" is 42 wide, more than 40.
        using var reread = Drawn(canvas => canvas.DrawParagraph(
            [new("aaa bb", Mono, 10), new("b ccc", PdfStandardFont.CourierBold, 10)], 20, 300, 40));

        Assert.Equal("aaa\nbbb\nccc", reread.Pages[0].ExtractText());
    }

    [Fact]
    public void ALine_IsAsHighAsItsTallestRun_TheBaselinesLinedUp()
    {
        double height = 0;
        using var reread = Drawn(canvas => height = canvas.DrawParagraph(
            [new("small ", Mono, 10), new("BIG", Mono, 20), new("\nnext", Mono, 10)], 20, 300, 300, lineSpacing: 1));

        // Courier at size 20: ascent 12.58, descent 3.14, half leading (20 - 15.72) / 2 above both.
        var lines = reread.Pages[0].GetText().Lines;
        Assert.Equal(2, lines.Count);
        Assert.Equal(30, height, 9);
        // Glyph boxes reach the descent below the baseline: 1.57 at size 10, 3.14 at size 20.
        var big = lines[0].Glyphs.First(glyph => glyph.Text == "B").Bounds.Bottom;
        Assert.Equal(300 - 2.14 - 12.58 - 3.14, big, 6);
        Assert.Equal(big + 1.57, lines[0].Glyphs[0].Bounds.Bottom, 6);
    }

    [Fact]
    public void ColoursAndLines_AreDrawnInASavedState()
    {
        using var reread = Drawn(canvas => canvas.DrawParagraph(
            [new("plain ", Mono, 10), new("red", Mono, 10) { Color = PdfColor.Rgb(1, 0, 0), Underline = true, Strikethrough = true }], 20, 300, 300));

        var content = Content(reread);
        Assert.Contains("q\n1 0 0 rg\nBT\n", content, StringComparison.Ordinal);
        Assert.Equal(2, content.Split(" re\n").Length - 1);
        Assert.EndsWith("Q\n", content, StringComparison.Ordinal);
        Assert.Equal("plain red", reread.Pages[0].ExtractText());
    }

    [Fact]
    public void JustifiedRuns_FillTheWidth()
    {
        using var reread = Drawn(canvas => canvas.DrawParagraph(
            [new("aa bb ", Mono, 10), new("cc dd ee", PdfStandardFont.CourierBold, 10)], 20, 300, 70, PdfTextAlignment.Justify));

        var lines = reread.Pages[0].GetText().Lines;
        Assert.Equal(2, lines.Count);
        Assert.Equal(90, lines[0].Glyphs[^1].Bounds.Right, 6);
    }

    [Fact]
    public void WrongRuns_AreRefused_BeforeAnythingIsDrawn()
    {
        using var document = PdfDocument.Create();
        document.AddBlankPage(400, 400);
        using var canvas = document.DrawOnPage(0);

        Assert.Throws<ArgumentException>(() => canvas.DrawParagraph([], 0, 300, 100));
        Assert.Throws<ArgumentException>(() => canvas.DrawParagraph([new("ok ", Mono, 10), new("中", Mono, 10)], 0, 300, 100));
        Assert.Throws<ArgumentOutOfRangeException>(() => canvas.DrawParagraph([new("ok", Mono, 0)], 0, 300, 100));
        Assert.Throws<ArgumentNullException>(() => canvas.DrawParagraph([null!], 0, 300, 100));
    }
}
