// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Text;
using Thor.Pdf.Document;
using Thor.Pdf.Drawing;
using Thor.Pdf.Model;

namespace Thor.Pdf.Tests.Drawing;

/// <summary>Tables of text: rows as high as their highest cell, text inside the padding, borders stroked.</summary>
public sealed class TableTests
{
    // Courier: every glyph 6 units wide at size 10; a line is 12 high.
    private static readonly PdfStandardFont Mono = PdfStandardFont.Courier;

    private static readonly string[][] Cells = [["aaa bbb ccc", "x"], ["y", "z"]];

    private static readonly double[] Widths = [60, 40];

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

    private static PdfDictionary PageObject(PdfDocument document)
    {
        var tree = (PdfDictionary)document.Resolve(document.Catalog["Pages"]!);
        return (PdfDictionary)document.Resolve(((PdfArray)document.Resolve(tree["Kids"]!))[0]);
    }

    private static string Content(PdfDocument document)
    {
        var contents = document.Resolve(PageObject(document)["Contents"]!);
        var items = contents is PdfArray array ? array.ToArray() : [contents];
        return string.Concat(items.Select(item => Encoding.ASCII.GetString(((PdfStream)document.Resolve(item)).GetData())));
    }

    [Fact]
    public void Rows_AreAsHighAsTheirHighestCell_AndCellsStartInsideThePadding()
    {
        double height = 0;
        using var reread = Drawn(canvas => height = canvas.DrawTable(Cells, Widths, Mono, 10, 20, 300));

        // Row 0: "aaa bbb" / "ccc" in 52 wide, two lines, 24 + 8; row 1: one line, 12 + 8.
        Assert.Equal(52, height, 9);
        var glyphs = reread.Pages[0].GetText().Glyphs;
        var x = glyphs.Single(glyph => glyph.Text == "x");
        var y = glyphs.Single(glyph => glyph.Text == "y");
        Assert.Equal(20 + 60 + 4, x.Bounds.Left, 6);
        Assert.Equal(20 + 4, y.Bounds.Left, 6);
        var a = glyphs.First(glyph => glyph.Text == "a");
        Assert.Equal(32, a.Bounds.Bottom - y.Bounds.Bottom, 6); // y is one row of 32 below.
        Assert.Contains("ccc", reread.Pages[0].ExtractText(), StringComparison.Ordinal);
    }

    [Fact]
    public void Borders_AreOneRectanglePerCell()
    {
        using var reread = Drawn(canvas => canvas.DrawTable(Cells, Widths, Mono, 10, 20, 300));

        var rectangles = Content(reread).Split('\n').Where(line => line.EndsWith(" re", StringComparison.Ordinal)).ToArray();
        Assert.Equal(["20 268 60 32 re", "80 268 40 32 re", "20 248 60 20 re", "80 248 40 20 re"], rectangles);
    }

    [Fact]
    public void WithoutBorders_NothingIsStroked()
    {
        using var reread = Drawn(canvas => canvas.DrawTable(Cells, Widths, Mono, 10, 20, 300, borders: false));

        Assert.DoesNotContain(" re\n", Content(reread), StringComparison.Ordinal);
    }

    public static TheoryData<string[][], Type> WrongCells() => new()
    {
        { [["a", "b"], ["c"]], typeof(ArgumentException) },
        { [["a", "b"], ["c", "中"]], typeof(ArgumentException) },
        { [["a", "b"], ["c", null!]], typeof(ArgumentNullException) },
        { [["a", "b"], null!], typeof(ArgumentNullException) },
    };

    [Theory]
    [MemberData(nameof(WrongCells))]
    public void WrongCells_AreRefusedBeforeAnythingIsDrawn(string[][] cells, Type exception)
    {
        using var document = PdfDocument.Create();
        document.AddBlankPage(400, 400);
        using (var canvas = document.DrawOnPage(0))
        {
            Assert.Throws(exception, () => canvas.DrawTable(cells, Widths, Mono, 10, 20, 300));
        }

        using var output = new MemoryStream();
        document.Save(output);
        using var reread = PdfDocument.Open(output.ToArray());
        Assert.False(PageObject(reread).ContainsKey("Contents"));
    }

    [Fact]
    public void WrongSizes_AreRefused()
    {
        using var document = PdfDocument.Create();
        document.AddBlankPage(400, 400);
        using var canvas = document.DrawOnPage(0);

        Assert.Throws<ArgumentOutOfRangeException>(() => canvas.DrawTable(Cells, [60, 8], Mono, 10, 20, 300)); // Not wider than the padding.
        Assert.Throws<ArgumentOutOfRangeException>(() => canvas.DrawTable(Cells, [60, double.NaN], Mono, 10, 20, 300));
        Assert.Throws<ArgumentOutOfRangeException>(() => canvas.DrawTable(Cells, Widths, Mono, 10, 20, 300, padding: -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => canvas.DrawTable(Cells, Widths, Mono, 10, 20, double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => canvas.DrawTable(Cells, Widths, Mono, 0, 20, 300));
    }

    [Fact]
    public void EmptyCellsAndLineBreaks_AreLinesOfTheirRow()
    {
        double height = 0;
        using var reread = Drawn(canvas => height = canvas.DrawTable([["", "one\ntwo\nthree"]], Widths, Mono, 10, 20, 300));

        Assert.Equal((3 * 12) + 8, height, 9);
        Assert.Equal("one\ntwo\nthree", reread.Pages[0].ExtractText());
    }

    [Fact]
    public void ASizeOutOfRange_IsRefusedEvenForAnEmptyTable()
    {
        using var document = PdfDocument.Create();
        document.AddBlankPage(400, 400);
        using var canvas = document.DrawOnPage(0);

        Assert.Throws<ArgumentOutOfRangeException>(() => canvas.DrawTable([], Widths, Mono, double.NaN, 20, 300));
        Assert.Throws<ArgumentOutOfRangeException>(() => canvas.DrawTable([], Widths, Mono, 10, 20, 300, lineSpacing: -1));
    }

    [Fact]
    public void ACellPlacedOutOfRange_LeavesNothingDrawn()
    {
        using var document = PdfDocument.Create();
        document.AddBlankPage(400, 400);
        using (var canvas = document.DrawOnPage(0))
        {
            // The second row's top falls past 3.4e38 below the first.
            Assert.Throws<ArgumentOutOfRangeException>(() => canvas.DrawTable([["a"], ["b"]], [60], Mono, 1e38, 20, -2e38, lineSpacing: 1));
        }

        using var output = new MemoryStream();
        document.Save(output);
        using var reread = PdfDocument.Open(output.ToArray());
        Assert.False(PageObject(reread).ContainsKey("Contents"));
    }

    [Fact]
    public void AnEmptyTable_DrawsNothing()
    {
        double height = -1;
        using var reread = Drawn(canvas => height = canvas.DrawTable([], Widths, Mono, 10, 20, 300));

        Assert.Equal(0, height);
        Assert.False(PageObject(reread).ContainsKey("Contents"));
    }
}
