// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Thor.Pdf.Tests.TestSupport;
using static Thor.Pdf.Tests.TestSupport.TestDocuments;

namespace Thor.Pdf.Tests.Text;

/// <summary>
/// Columns: lines a gutter splits are read column by column when the file draws each side as a flow of its own and
/// each side holds lines of text; otherwise, as tables mostly are, line by line across the page.
/// </summary>
public sealed class ColumnLayoutTests
{
    private static readonly string[] Left = ["Left column, its first line of", "text, then a second line that", "goes on to a third line before", "the left column ends on line 4."];
    private static readonly string[] Right = ["Right column, its first line of", "text, then a second line that", "goes on to a third line before", "the right column ends on a fourth."];

    [Fact]
    public void ColumnsDrawnOneAfterTheOther_AreReadColumnByColumn()
    {
        var text = Extract(Column(72, 700, Left) + Column(320, 700, Right));

        Assert.Equal(string.Join('\n', [.. Left, .. Right]), text);
    }

    [Fact]
    public void ColumnsDrawnRightFirst_AreStillReadLeftFirst()
    {
        var text = Extract(Column(320, 700, Right) + Column(72, 700, Left));

        Assert.Equal(string.Join('\n', [.. Left, .. Right]), text);
    }

    [Fact]
    public void ColumnsDrawnRowByRow_AreReadAcrossAsTablesAre()
    {
        var content = string.Concat(Enumerable.Range(0, 4).Select(i => TextAt(72, 700 - (12 * i), Left[i]) + TextAt(320, 700 - (12 * i), Right[i])));

        Assert.Equal(string.Join('\n', Enumerable.Range(0, 4).Select(i => Left[i] + " " + Right[i])), Extract(content));
    }

    [Fact]
    public void ShortCellsDrawnColumnByColumn_AreReadAcrossAsLabelsAndValues()
    {
        string[] labels = ["Name:", "Town:", "Phone:", "Mail:"];
        string[] values = ["Jean Dupont", "Lyon", "06 00 00 00 00", "jean@example.org"];

        var text = Extract(Column(72, 700, labels) + Column(320, 700, values));

        Assert.Equal(string.Join('\n', labels.Zip(values, (label, value) => label + " " + value)), text);
    }

    [Fact]
    public void TwoLinesDrawnColumnByColumn_AreNotColumns()
    {
        var text = Extract(Column(72, 700, Left[..2]) + Column(320, 700, Right[..2]) + TableRows);

        Assert.Equal(Left[0] + " " + Right[0] + "\n" + Left[1] + " " + Right[1] + "\n" + TableText, text);
    }

    [Fact]
    public void ColumnsOfUnequalLength_KeepTheirLastLinesInTheirColumn()
    {
        var text = Extract(Column(72, 700, Left) + Column(320, 700, Right[..3]));

        Assert.Equal(string.Join('\n', [.. Left, .. Right[..3]]), text);
    }

    [Fact]
    public void ATitleAboveAndAFooterBelow_FrameTheColumns()
    {
        var content = TextAt(72, 730, "A title across the whole width of the page, above both columns") + Column(72, 700, Left) + Column(320, 700, Right)
            + TextAt(72, 600, "A footer across the whole width of the page, below both columns");

        var text = Extract(content);

        Assert.Equal(string.Join('\n', ["A title across the whole width of the page, above both columns", .. Left, .. Right, "A footer across the whole width of the page, below both columns"]), text);
    }

    [Fact]
    public void ThreeColumns_AreReadOneAfterTheOther()
    {
        string[] middle = ["Middle column, its first line", "of text, then a second line", "that goes on to a third line", "and the middle one ends here."];
        string[] narrowLeft = ["Narrow left, its first line..", "of text, then a second line.", "that goes on to a third line", "and the narrow one ends here"];
        string[] narrowRight = ["Narrow right, a first line...", "of text, then a second line.", "that goes on to a third line", "and the right one ends here."];

        var text = Extract(Column(20, 700, narrowLeft) + Column(200, 700, middle) + Column(380, 700, narrowRight), size: 6);

        Assert.Equal(string.Join('\n', [.. narrowLeft, .. middle, .. narrowRight]), text);
    }

    [Fact]
    public void AGapInOneColumn_KeepsThatColumnWhole()
    {
        // The left column skips a line, as under a figure; its lines below still come before the right column.
        string[] lower = ["the left column starts again", "below the gap, on a second", "line, and ends on a third one."];
        var content = Column(72, 700, Left[..3]) + Column(72, 652, lower) + Column(320, 700, [.. Right, .. Right[..3]]);

        var text = Extract(content);

        Assert.Equal(string.Join('\n', [.. Left[..3], .. lower, .. Right, .. Right[..3]]), text);
    }

    [Theory]
    [InlineData(72, 49)]
    [InlineData(225, 60)]
    public void LinesThatLeaveTooNarrowAGutter_EndTheColumns(double x, int length)
    {
        // The left column ends at 222 at most above the line, the right one starts at 320. A line from 72 to 317, or
        // from 225 on, leaves 3 points of gutter, under half a font size: it closes the gutter, and neither part
        // keeps three lines a side.
        var content = Column(72, 700, Left) + Column(320, 700, Right) + TextAt(x, 682, new string('x', length));

        var text = Extract(content);

        Assert.Contains(Left[0] + " " + Right[0], text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(2, 4)]
    [InlineData(4, 2)]
    public void ASideWithFewerThanThreeLines_IsNoColumn(int left, int right)
    {
        var text = Extract(Column(72, 700, Left[..left]) + Column(320, 700, Right[..right]) + TableRows);

        Assert.StartsWith(Left[0] + " " + Right[0], text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ASideOfShortCells_IsNoColumn(bool shortLeft)
    {
        string[] cells = ["Name:", "Town:", "Phone:", "Mail:"];
        var (left, right) = shortLeft ? (cells, Right) : (Left, cells);

        var text = Extract(Column(72, 700, left) + Column(320, 700, right));

        Assert.StartsWith(left[0] + " " + right[0], text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ARunningHeadWithAPageNumber_StaysAboveTheColumns(bool drawnFirst)
    {
        // Title and number are drawn one after the other: with the columns, they would break the drawing order rule.
        var head = TextAt(72, 730, "Journal of Examples 2024") + TextAt(480, 730, "Page 3");
        var columns = Column(72, 700, Left) + Column(320, 700, Right);

        var text = Extract(drawnFirst ? head + columns : columns + head);

        Assert.Equal(string.Join('\n', ["Journal of Examples 2024 Page 3", .. Left, .. Right]), text);
    }

    [Theory]
    [InlineData(true, 268, "12")]
    [InlineData(false, 268, "12")]
    [InlineData(true, 270, "a note from the gutter on")]
    public void TextInsideTheGutter_StaysBelowTheColumns(bool drawnFirst, double x, string below)
    {
        // A page number in the gutter, or a note that starts there: more than a font size into it, neither ends a column line.
        var columns = Column(72, 700, Left) + Column(320, 700, Right);

        var text = Extract(drawnFirst ? TextAt(x, 640, below) + columns : columns + TextAt(x, 640, below));

        Assert.Equal(string.Join('\n', [.. Left, .. Right, below]), text);
    }

    [Fact]
    public void ANoteStartingInTheGutterBetweenColumnLines_EndsTheColumns()
    {
        // Text born in the gutter is no line of the right column: the columns end there, and neither part keeps three lines.
        var text = Extract(Column(72, 700, Left) + Column(320, 700, Right) + TextAt(270, 682, "a note from the gutter on"));

        Assert.StartsWith(Left[0] + " " + Right[0], text, StringComparison.Ordinal);
    }

    [Fact]
    public void FormFieldsFacingTheirLabels_AreReadBesideThem()
    {
        // Filled fields draw their values as annotation appearances, after the page: not a column of text.
        string[] labels = ["Name and first name of the applicant:", "Full address of the main home:", "Telephone number during the day:", "Electronic mail for the answer:"];
        string[] values = ["Jean-Baptiste Dupont de la Tour", "12 rue des Lilas, 69003 Lyon", "+33 6 12 34 56 78 (after six)", "jean-baptiste@example.org"];
        var builder = new TestPdfBuilder();
        var font = builder.Add(MonoFont());
        var widgets = values.Select((value, i) =>
        {
            var appearance = builder.AddStream(TextAt(0, 2, value), $"/Type /XObject /Subtype /Form /BBox [0 0 250 12] /Resources << /Font << /F1 {font} 0 R >> >>");
            return builder.Add($"<< /Type /Annot /Subtype /Widget /FT /Tx /Rect [320 {698 - (12 * i)} 570 {710 - (12 * i)}] /AP << /N {appearance} 0 R >> >>");
        }).ToList();
        var bytes = SinglePage(builder, $"<< /Font << /F1 {font} 0 R >> >>", Column(72, 700, labels), $"/Annots [{string.Join(' ', widgets.Select(w => $"{w} 0 R"))}]");

        using var document = Thor.Pdf.Document.PdfDocument.Open(bytes);

        Assert.Equal(string.Join('\n', labels.Zip(values, (label, value) => label + " " + value)), document.Pages[0].ExtractText());
    }

    [Theory]
    [InlineData("0 1 -1 0 792 0")]
    [InlineData("0 -1 1 0 0 612")]
    public void RotatedColumns_AreReadColumnByColumn(string rotation)
    {
        var text = Extract($"q {rotation} cm\n" + Column(72, 700, Left) + Column(320, 700, Right) + "Q\n");

        Assert.Equal(string.Join('\n', [.. Left, .. Right]), text);
    }

    [Fact]
    public void ColumnsBesideAMarginNoteInAnotherDirection_AreReadColumnByColumn()
    {
        // A line up the margin, as arXiv prints its identifier: a second writing direction on the page.
        const string note = "arXiv:2611.00001v1 [cs.CL] 23 Nov 2026";
        var text = Extract($"BT /F1 10 Tf 0 1 -1 0 40 200 Tm ({note}) Tj ET\n" + Column(72, 700, Left) + Column(320, 700, Right));

        Assert.Contains(string.Join('\n', [.. Left, .. Right]), text, StringComparison.Ordinal);
        Assert.Contains(note, text.Split('\n'));
    }

    [Theory]
    [InlineData(15, true)]
    [InlineData(14, false)]
    public void ASideOfFifteenGlyphsALine_IsAColumn(int length, bool columns)
    {
        var right = Enumerable.Range(0, 4).Select(i => string.Concat(Enumerable.Range(0, length).Select(k => (char)('a' + ((i + k) % 26))))).ToArray();

        var text = Extract(Column(72, 700, Left) + Column(320, 700, right));

        IEnumerable<string> expected = columns ? [.. Left, .. right] : Left.Zip(right, (l, r) => l + " " + r);
        Assert.Equal(string.Join('\n', expected), text);
    }

    [Theory]
    [InlineData(9, true)]
    [InlineData(7, false)]
    public void AGutterOfEightTenthsOfAnEm_SplitsColumns(double gutter, bool columns)
    {
        // Glyphs 5 points wide at 10 points, lines of one length: every line leaves the same gap, 0.9 or 0.7 em.
        var left = Enumerable.Range(1, 4).Select(i => $"Left column line {i}, all as long").ToArray();
        var right = Enumerable.Range(1, 4).Select(i => $"Right column line {i}, as long too").ToArray();

        var text = Extract(Column(72, 700, left) + Column(72 + (5 * left[0].Length) + gutter, 700, right));

        IEnumerable<string> expected = columns ? [.. left, .. right] : left.Zip(right, (l, r) => l + " " + r);
        Assert.Equal(string.Join('\n', expected), text);
    }

    [Fact]
    public void LinesOfStaggeredGaps_CostLittle()
    {
        // Three lines of 40,000 glyphs, pairs 1 point wide every 2.5 points, staggered by 1.25 points from one line to
        // the next: 20,000 wide gaps a line, none of which keeps a gutter open. Quadratic, it took 16 s; it must not.
        var line = "[" + string.Concat(Enumerable.Repeat("(ab) -1500 ", 20000)) + "] TJ";
        var content = string.Concat(Enumerable.Range(0, 3).Select(l =>
            string.Create(System.Globalization.CultureInfo.InvariantCulture, $"BT /F1 1 Tf {10 + (1.25 * (l % 2))} {700 - (12 * l)} Td {line} ET\n")));
        var watch = System.Diagnostics.Stopwatch.StartNew();

        Extract(content);

        Assert.InRange(watch.ElapsedMilliseconds, 0, 3000);
    }

    [Fact]
    public void ColumnsBeyondTheLimit_AreReadAcross()
    {
        // 18 narrow columns drawn one after the other: 16 gutters split, the last two columns stay side by side.
        var columns = Enumerable.Range(1, 18).Select(c => Enumerable.Range(0, 3).Select(l => $"col{c:00}-line{l}-xxxxx").ToArray()).ToArray();
        var content = string.Concat(columns.Select((lines, c) => Column(20 + (20 * c), 700, lines)));

        var text = Extract(content, size: 2);

        var expected = columns[..16].SelectMany(lines => lines).Concat(Enumerable.Range(0, 3).Select(l => columns[16][l] + " " + columns[17][l]));
        Assert.Equal(string.Join('\n', expected), text);
    }

    /// <summary>
    /// Three rows of a table lower on the page: lines with a wide gap, at 107 to 150, so that the page is searched
    /// for gutters rather than skipped. Their second cell spans the gutter of the columns, which they do not join.
    /// </summary>
    private static string TableRows => string.Concat(Enumerable.Range(0, 3).Select(i =>
        TextAt(72, 500 - (12 * i), $"cell {i}a") + TextAt(150, 500 - (12 * i), $"cell {i}b runs across the middle of page")));

    private static string TableText => string.Join('\n', Enumerable.Range(0, 3).Select(i => $"cell {i}a cell {i}b runs across the middle of page"));

    private static string Extract(string content, double size = 10)
    {
        using var document = Open(content.Replace("/F1 10 Tf", $"/F1 {size.ToString(System.Globalization.CultureInfo.InvariantCulture)} Tf", StringComparison.Ordinal));
        return document.Pages[0].ExtractText();
    }

    /// <summary>The lines of one column, drawn top to bottom, 12 points apart.</summary>
    private static string Column(double x, double top, string[] lines) =>
        string.Concat(lines.Select((line, i) => TextAt(x, top - (12 * i), line)));
}
