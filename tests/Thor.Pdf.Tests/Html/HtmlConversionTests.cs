// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Diagnostics;
using System.Text;
using Thor.Pdf.Document;
using Thor.Pdf.Html;

namespace Thor.Pdf.Tests.Html;

/// <summary>HTML laid out in pages: blocks, margins, text, page breaks, @page, linked sheets and files.</summary>
public sealed class HtmlConversionTests : IDisposable
{
    // Half an inch of page margin and the body's 8px.
    private const double Left = 36 + 6;

    private readonly string _directory = Directory.CreateTempSubdirectory("thorpdf-html-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static PdfDocument Reread(PdfDocument document)
    {
        using (document)
        {
            using var output = new MemoryStream();
            document.Save(output);
            return PdfDocument.Open(output.ToArray());
        }
    }

    private static PdfDocument Converted(string html, HtmlConversionOptions? options = null) =>
        Reread(HtmlConverter.Convert(html, options));

    private static string Text(PdfDocument document) => document.ExtractText().Replace(' ', ' ');

    private static string Content(PdfDocument document, int page = 0)
    {
        var tree = (Thor.Pdf.Model.PdfDictionary)document.Resolve(document.Catalog["Pages"]!);
        var dictionary = (Thor.Pdf.Model.PdfDictionary)document.Resolve(((Thor.Pdf.Model.PdfArray)document.Resolve(tree["Kids"]!))[page]);
        var contents = document.Resolve(dictionary["Contents"]!);
        var items = contents is Thor.Pdf.Model.PdfArray array ? array.ToArray() : [contents];
        return string.Concat(items.Select(item => Encoding.ASCII.GetString(((Thor.Pdf.Model.PdfStream)document.Resolve(item)).GetData())));
    }

    private static double FirstBottom(string html)
    {
        using var document = Converted(html);
        return document.Pages[0].GetText().Glyphs[0].Bounds.Bottom;
    }

    [Fact]
    public void Paragraphs_AreReadBack_InlineElementsInTheirLine()
    {
        using var document = Converted("<p>Hello <b>bold</b> and <i>italic</i> world</p><p>Second</p>");

        Assert.Equal("Hello bold and italic world\nSecond", Text(document));
        var fonts = document.Pages[0].GetText().Glyphs.Select(glyph => glyph.FontName).Distinct().ToArray();
        Assert.Equal(["Times-Roman", "Times-Bold", "Times-Italic"], fonts);
        Assert.Equal(Left, document.Pages[0].GetText().Glyphs[0].Bounds.Left, 6);
    }

    [Fact]
    public void WhiteSpace_CollapsesOrIsKept_AsWhiteSpaceSays()
    {
        using var document = Converted(
            "<p>  a \n\t b  </p><pre>x  y\n\tz\n</pre><p style='white-space: pre-line'>m   n\no</p><p>c<br>d<br></p>");

        Assert.Equal("a b\nx  y\n        z\nm n\no\nc\nd", Text(document));
    }

    [Fact]
    public void FontFamilies_PickTheClosestStandardFont_AndOthersShowAsQuestionMarks()
    {
        using var document = Converted(
            "<p style='font-family: Arial, sans-serif'>a</p><p style='font: bold 10pt \"Courier New\"'>b</p><p>中&shy;x</p>");

        Assert.Equal(["Helvetica", "Courier-Bold", "Times-Roman"], document.Pages[0].GetText().Glyphs.Select(glyph => glyph.FontName).Distinct());
        Assert.Equal("a\nb\n?x", Text(document));
    }

    [Fact]
    public void SiblingMargins_Collapse_ToTheLarger()
    {
        // Times at 12pt: lines 14.4 apart.
        using var document = Converted(
            "<body style='margin:0'><div style='margin-bottom:20pt'>a</div><div style='margin-top:30pt'>b</div>");

        var glyphs = document.Pages[0].GetText().Glyphs;
        Assert.Equal(14.4 + 30, glyphs[0].Bounds.Bottom - glyphs[1].Bounds.Bottom, 6);
    }

    [Fact]
    public void AParentsMargin_CollapsesWithItsFirstChilds_UnlessABorderSeparatesThem()
    {
        var alone = FirstBottom("<body style='margin:0'><p style='margin:30pt 0 0'>x</p>");
        var nested = FirstBottom("<body style='margin:0'><div style='margin-top:20pt'><p style='margin:30pt 0 0'>x</p></div>");
        var bordered = FirstBottom("<body style='margin:0'><div style='margin-top:20pt; border-top: 1pt solid'><p style='margin:30pt 0 0'>x</p></div>");

        Assert.Equal(alone, nested, 6);
        Assert.Equal(alone - 21, bordered, 6);
    }

    [Fact]
    public void Widths_PaddingAndAutoMargins_PlaceTheContent()
    {
        using var document = Converted(
            "<div style='width:100pt; margin:0 auto; text-align:right'>x</div>" +
            "<div style='padding-left:10%; border-left: 2pt solid red'>y</div>");

        var glyphs = document.Pages[0].GetText().Glyphs;
        var column = 595.2756 - 72 - 12;
        Assert.Equal(Left + (column / 2) + 50, glyphs[0].Bounds.Right, 6);
        Assert.Equal(Left + 2 + (column / 10), glyphs[1].Bounds.Left, 6);
    }

    [Fact]
    public void TextIndentAndAlignment_PlaceTheLines()
    {
        using var document = Converted(
            "<p style='text-indent: 20pt'>a</p><p style='text-align:center; font-family: monospace; font-size: 10pt'>abcd</p>");

        var glyphs = document.Pages[0].GetText().Glyphs;
        Assert.Equal(Left + 20, glyphs[0].Bounds.Left, 6);
        Assert.Equal(Left + ((595.2756 - 84 - 24) / 2), glyphs[1].Bounds.Left, 6);
    }

    [Fact]
    public void BackgroundsAndBorders_ArePainted_TheBodysOnTheWholePage()
    {
        using var document = Converted(
            "<body style='background: #00ff00'><div style='background: red; border: 1pt dashed blue'>x</div>");

        var content = Content(document);
        Assert.Contains("0 1 0 rg\n0 0 595.2756 841.8898 re\nf", content, StringComparison.Ordinal);
        Assert.Contains("1 0 0 rg\n", content, StringComparison.Ordinal);
        Assert.Contains("0 0 1 RG\n", content, StringComparison.Ordinal);
        Assert.Contains("[3 3] 0 d", content, StringComparison.Ordinal);
    }

    [Fact]
    public void LongDocuments_BreakIntoPages_BetweenLines()
    {
        var html = string.Concat(Enumerable.Range(0, 100).Select(i => $"<p>line {i}</p>"));
        using var document = Converted(html);

        Assert.Equal(4, document.Pages.Count);
        Assert.Equal(string.Join('\n', Enumerable.Range(0, 100).Select(i => $"line {i}")), string.Join('\n', document.Pages.Select(page => page.ExtractText())));
        foreach (var glyph in document.Pages.SelectMany(page => page.GetText().Glyphs))
        {
            Assert.InRange(glyph.Bounds.Bottom, 36, 841.8898 - 36);
            Assert.InRange(glyph.Bounds.Top, 36, 841.8898 - 36);
        }
    }

    [Fact]
    public void ABoxAcrossPages_IsPaintedInAPieceOnEach()
    {
        using var document = Converted("<div style='background: red'>" + string.Concat(Enumerable.Repeat("<p>x</p>", 40)) + "</div>");

        Assert.Equal(2, document.Pages.Count);
        Assert.All([0, 1], page => Assert.Contains("1 0 0 rg\n", Content(document, page), StringComparison.Ordinal));
    }

    [Fact]
    public void PageBreaks_StartNewPages_ButNotAnEmptyOneAtTheEnd()
    {
        using var document = Converted(
            "<p>a</p><p style='break-before: page'>b</p><p style='page-break-after: always'>c</p><p>d</p><h1 style='break-after: page'>e</h1>");

        Assert.Equal(["a", "b\nc", "d\ne"], document.Pages.Select(page => page.ExtractText()));
        Assert.Equal(FirstBottom("<p>b</p>"), document.Pages[1].GetText().Glyphs[0].Bounds.Bottom, 6);
    }

    [Fact]
    public void AtPage_SetsTheSizeAndMargins()
    {
        using var document = Converted("<style>@page { size: letter landscape; margin: 1in 2in } @page :first { margin: 0 }</style>x");

        Assert.Equal(792, document.Pages[0].MediaBox.Width, 6);
        Assert.Equal(612, document.Pages[0].MediaBox.Height, 6);
        Assert.Equal(144 + 6, document.Pages[0].GetText().Glyphs[0].Bounds.Left, 6);

        using var custom = Converted("<style>@page { size: 100mm 50mm }</style>x");
        Assert.Equal(100 / 25.4 * 72, custom.Pages[0].MediaBox.Width, 6);
        Assert.Equal(50 / 25.4 * 72, custom.Pages[0].MediaBox.Height, 6);
    }

    [Fact]
    public void AnInvalidOrTinyPageSize_IsSkippedOrClamped()
    {
        using var document = Converted("<style>@page { size: letter } @page { size: garbage } @page { size: a4 2pt }</style>x");
        Assert.Equal(612, document.Pages[0].MediaBox.Width, 6);

        using var tiny = Converted("<style>@page { size: 1pt; margin: 0 }</style>x");
        Assert.Equal(3, tiny.Pages[0].MediaBox.Width, 6);
    }

    [Fact]
    public void TextOverflowingAFixedHeight_IsStillDrawn_OnTheNextPages()
    {
        using var document = Converted("<div style='height: 10pt'>" + string.Concat(Enumerable.Repeat("<p>x</p>", 100)) + "</div>");

        Assert.Equal(4, document.Pages.Count);
        Assert.Equal(100, document.Pages.Sum(page => page.ExtractText().Count(c => c == 'x')));
    }

    [Fact]
    public void ABoxWhoseFirstLineMovesToTheNextPage_StartsThere()
    {
        // 52 lines of 14.4 fill page one (769.9 high) up to 748.8: the box's line goes to page two, and so does its background.
        using var document = Converted(
            "<body style='margin:0'>" + string.Concat(Enumerable.Repeat("<div>x</div>", 53)) + "<div style='background: red'>y</div>");

        Assert.Equal(2, document.Pages.Count);
        Assert.DoesNotContain("1 0 0 rg", Content(document, 0), StringComparison.Ordinal);
        Assert.Contains("1 0 0 rg", Content(document, 1), StringComparison.Ordinal);
    }

    [Fact]
    public void ManyBoxesOnManyPages_AreDrawnQuickly()
    {
        var watch = Stopwatch.StartNew();
        using var document = HtmlConverter.Convert(string.Concat(Enumerable.Repeat("<div style='border: 1px solid; break-after: page'>x</div>", 3000)));

        Assert.Equal(3000, document.Pages.Count);
        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 5);
    }

    [Fact]
    public void ALongParagraphOfManyRuns_IsDrawnQuickly()
    {
        var watch = Stopwatch.StartNew();
        using var document = HtmlConverter.Convert("<p style='width: 20pt'>" + string.Concat(Enumerable.Repeat("<b>ab</b>", 20000)));

        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 5);
    }

    [Fact]
    public void TheTitle_IsTheDocumentsTitle()
    {
        using var document = Converted("<title> My\n report </title><p>x");

        Assert.Equal("My report", document.Info.Title);
    }

    [Fact]
    public void LinkedAndImportedSheets_AreRead_FromTheBaseDirectoryOnly()
    {
        Directory.CreateDirectory(Path.Combine(_directory, "css"));
        File.WriteAllText(Path.Combine(_directory, "css", "main.css"), "@import 'more.css'; @import url(\"../../outside.css\"); .a { font-family: monospace }");
        File.WriteAllText(Path.Combine(_directory, "css", "more.css"), ".b { font-weight: bold }");
        File.WriteAllText(Path.Combine(_directory, "page.html"),
            "<link rel=stylesheet href='css/main.css?v=2'><link rel='alternate stylesheet' href='css/more.css'>" +
            "<link rel=stylesheet href='http://example.com/x.css'><p class=a>a</p><p class=b>b</p>");

        using var document = Reread(HtmlConverter.ConvertFile(Path.Combine(_directory, "page.html")));
        Assert.Equal(["Courier", "Times-Bold"], document.Pages[0].GetText().Glyphs.Select(glyph => glyph.FontName));

        // Without a base directory, nothing is read.
        using var none = Converted("<link rel=stylesheet href='" + Path.Combine(_directory, "css", "main.css") + "'><p class=a>a</p>");
        Assert.Equal("Times-Roman", none.Pages[0].GetText().Glyphs[0].FontName);
    }

    // Pages 100pt high without margins, lines 20pt high.
    private const string SmallPages = "<style>@page { size: 200pt 100pt; margin: 0 } body { margin: 0; font-size: 10pt; line-height: 20pt } p, h2 { margin: 0 }</style>";

    [Fact]
    public void AMarginCrossingAnUnforcedBreak_IsTruncated()
    {
        using var document = Converted(SmallPages + "<div style='height: 90pt'></div><p style='margin-top: 30pt'>x</p>");

        Assert.Equal(2, document.Pages.Count);
        // The line starts the second page, not the 20pt of margin left below its top.
        Assert.True(document.Pages[1].GetText().Glyphs[0].Bounds.Top > 90);
    }

    [Fact]
    public void AMarginAfterAForcedBreak_IsKept()
    {
        using var document = Converted(SmallPages + "<p>a</p><p style='break-before: page; margin-top: 30pt'>x</p>");

        Assert.True(document.Pages[1].GetText().Glyphs[0].Bounds.Top < 75);
    }

    [Fact]
    public void AHeading_MovesToTheNextPage_WithTheLineAfterIt()
    {
        using var document = Converted(SmallPages + "<div style='height: 50pt'></div><h2>Head</h2><h2>Sub</h2><p>body</p>");

        Assert.Equal("\fHead\nSub\nbody", Text(document));
        Assert.True(document.Pages[1].GetText().Glyphs[0].Bounds.Top > 90);
        var outline = (Thor.Pdf.Model.PdfDictionary)document.Resolve(document.Catalog["Outlines"]!);
        var first = (Thor.Pdf.Model.PdfDictionary)document.Resolve(outline["First"]!);
        var destination = (Thor.Pdf.Model.PdfArray)document.Resolve(first["Dest"]!);
        var tree = (Thor.Pdf.Model.PdfDictionary)document.Resolve(document.Catalog["Pages"]!);
        Assert.Equal(((Thor.Pdf.Model.PdfArray)document.Resolve(tree["Kids"]!))[1], destination[0]);
    }

    [Fact]
    public void AHeading_StaysWhereItIs_WhenWhatFollowsFits_OrIsForcedAway_OrCannotFitAnyway()
    {
        using var fits = Converted(SmallPages + "<div style='height: 40pt'></div><h2>Head</h2><p>body</p>");
        using var forced = Converted(SmallPages + "<div style='height: 70pt'></div><h2>Head</h2><p style='break-before: page'>body</p>");
        using var top = Converted(SmallPages + "<h2>Head</h2><p style='line-height: 150pt'>body</p>");

        Assert.Equal("Head\nbody", Text(fits));
        Assert.Equal("Head\fbody", Text(forced));
        Assert.StartsWith("Head", Text(top), StringComparison.Ordinal);
    }

    [Fact]
    public void AHeadingOnTwoLines_MovesWhole_WithItsLinkTargetAndHeight()
    {
        using var document = Converted(SmallPages +
            "<div style='height: 70pt'></div><h2 id='s' style='width: 30pt; height: 60pt'>aaa bbb</h2><p>body</p><p><a href='#s'>go</a></p>");

        Assert.Equal("\faaa\nbbb\nbody\ngo", Text(document));
        var link = (Thor.Pdf.Model.PdfDictionary)document.Resolve(((Thor.Pdf.Model.PdfArray)document.Resolve(PageDictionary(document, 1)["Annots"]!))[0]);
        var destination = (Thor.Pdf.Model.PdfArray)document.Resolve(link["Dest"]!);
        var kids = (Thor.Pdf.Model.PdfArray)document.Resolve(((Thor.Pdf.Model.PdfDictionary)document.Resolve(document.Catalog["Pages"]!))["Kids"]!);
        Assert.Equal(kids[1], destination[0]);
        // The fixed height counts from where the heading moved to: "body" comes 60pt below its top, not over "bbb".
        var glyphs = document.Pages[1].GetText().Glyphs;
        Assert.InRange(glyphs.First(glyph => glyph.Text == "a").Bounds.Bottom - glyphs.First(glyph => glyph.Text == "o").Bounds.Bottom, 55, 65);
    }

    [Fact]
    public void AKeptBlock_HoldingATable_LeavesItsRowsTogether()
    {
        using var document = Converted(SmallPages +
            "<div style='height: 70pt'></div><div style='break-after: avoid'><table style='border-spacing: 0'><tr><td style='padding: 0'>a<br>b<td style='padding: 0'>c<br>d</table></div><p>x</p>");

        // The row would cross the page: it starts the next one, whole.
        Assert.DoesNotContain(document.Pages[0].GetText().Glyphs, glyph => glyph.Text is "a" or "b" or "c" or "d");
        Assert.Equal(document.Pages[1].GetText().Glyphs.First(glyph => glyph.Text == "a").Bounds.Bottom,
            document.Pages[1].GetText().Glyphs.First(glyph => glyph.Text == "c").Bounds.Bottom, 6);
        Assert.Equal(document.Pages[1].GetText().Glyphs.First(glyph => glyph.Text == "b").Bounds.Bottom,
            document.Pages[1].GetText().Glyphs.First(glyph => glyph.Text == "d").Bounds.Bottom, 6);
    }

    private const string Table = "<table style='border-spacing: 0'><thead><tr><th style='padding: 0'>H</thead>";

    private static string Rows(int count, string style = "") =>
        string.Concat(Enumerable.Range(1, count).Select(i => $"<tr><td style='padding: 0; {style}'>r{i}"));

    [Fact]
    public void TableRows_CrossingAPage_StartTheNextOne_UnderACopyOfTheHeader()
    {
        using var crossing = Converted(SmallPages + Table + Rows(5, "line-height: 30pt") + "</table>");
        using var ending = Converted(SmallPages + Table + Rows(9) + "</table>");

        Assert.Equal("H\nr1\nr2\fH\nr3\nr4\fH\nr5", Text(crossing));
        Assert.Equal("H\nr1\nr2\nr3\nr4\fH\nr5\nr6\nr7\nr8\fH\nr9", Text(ending));
    }

    [Fact]
    public void TableRows_CrossingAPage_LeaveACopyOfTheFooterUnderTheLastRowOfThePage()
    {
        const string footer = "<tfoot><tr><td style='padding: 0'>F</tfoot>";
        using var document = Converted(SmallPages + Table + footer + Rows(8) + "</table>");
        using var onePage = Converted(SmallPages + Table + footer + Rows(2) + "</table>");
        using var noHeader = Converted(SmallPages + "<table style='border-spacing: 0'>" + Rows(5) + footer + "</table>");

        Assert.Equal("H\nr1\nr2\nr3\nF\fH\nr4\nr5\nr6\nF\fH\nr7\nr8\nF", Text(document));
        Assert.Equal("H\nr1\nr2\nF", Text(onePage));
        Assert.Equal("r1\nr2\nr3\nr4\nF\fr5\nF", Text(noHeader));
    }

    [Fact]
    public void ANestedTable_KeepsItsRowsWhole_AndRepeatsItsHeader_AcrossPages()
    {
        var inner = Table + string.Concat(Enumerable.Range(1, 3).Select(i => $"<tr><td style='padding: 0'>a{i}<br>b{i}<td style='padding: 0'>c{i}<br>d{i}")) + "</table>";
        // The outer row is taller than a page, so it is cut where it is; the inner rows are not.
        using var document = Converted(SmallPages + "<table style='border-spacing: 0'><tr><td style='padding: 0'><div style='height: 10pt'></div>" + inner + "</table>");

        Assert.Equal("H\na1c1\nb1d1\fH\na2c2\nb2d2\na3c3\nb3d3", Text(document));
    }

    [Fact]
    public void NoWrapTextWiderThanThePage_BreaksBetweenItsWords_InsteadOfRunningPastTheEdge()
    {
        var words = string.Join(" ", Enumerable.Range(0, 12).Select(i => new string((char)('a' + i), 4)));
        using var cell = Converted(SmallPages + $"<table style='border-spacing: 0'><tr><td style='padding: 0'>x<td nowrap style='padding: 0'>{words}</table>");
        using var paragraph = Converted(SmallPages + $"<p style='white-space: nowrap'>{words}</p>");
        using var fits = Converted(SmallPages + "<table style='border-spacing: 0'><tr><td style='padding: 0'>x<td nowrap style='padding: 0'>aa bb</table>");

        foreach (var document in new[] { cell, paragraph })
        {
            Assert.All(document.Pages.SelectMany(page => page.GetText().Glyphs), glyph => Assert.InRange(glyph.Bounds.Right, 0, 200.5));
            var lines = Text(document).Split('\n', '\f', ' ').Where(word => word.Length > 0 && word != "x").ToList();
            Assert.Equal(words.Split(' '), lines);
            Assert.Contains('\n', Text(document));
        }

        Assert.DoesNotContain('\n', Text(fits));
    }

    [Fact]
    public void TheFirstRowOfATable_TakesTheHeadingAndHeaderAboveItAlong()
    {
        using var heading = Converted(SmallPages + "<div style='height: 50pt'></div><h2>Head</h2><table style='border-spacing: 0'>" + Rows(1, "line-height: 40pt") + "</table>");
        using var header = Converted(SmallPages + "<div style='height: 60pt'></div>" + Table + Rows(1, "line-height: 40pt") + "</table>");
        using var both = Converted(SmallPages + "<div style='height: 30pt'></div><h2>Head</h2>" + Table + Rows(1, "line-height: 40pt") + "</table>");

        Assert.Equal("\fHead\nr1", Text(heading));
        Assert.Equal("\fH\nr1", Text(header));
        Assert.Equal("\fHead\nH\nr1", Text(both));
    }

    [Fact]
    public void ARowTallerThanAPage_IsCutWhereItStarts()
    {
        using var document = Converted(SmallPages + "<div style='height: 50pt'></div><table style='border-spacing: 0'><tr><td style='padding: 0'>a<br>b<br>c<br>d<br>e<br>f</table>");

        Assert.Equal("a\nb\fc\nd\ne\nf", Text(document));
    }

    [Fact]
    public void AMovedRow_CountsItsListItemsOnce_AndTheHeaderCopies_AddNoBookmark()
    {
        using var list = Converted(SmallPages + "<div style='height: 70pt'></div><table style='border-spacing: 0'><tr><td style='padding: 0'><ol><li>x<li>y</ol></table><ol><li>z</ol>");
        using var bookmarks = Converted(SmallPages + "<table style='border-spacing: 0'><thead><tr><th style='padding: 0'><h2 id='t'>T</h2></thead>" + Rows(9) + "</table>");

        Assert.Equal("\f1. x\n2. y\n1. z", Text(list));
        var outline = (Thor.Pdf.Model.PdfDictionary)bookmarks.Resolve(bookmarks.Catalog["Outlines"]!);
        Assert.Equal(1, ((Thor.Pdf.Model.PdfNumber)bookmarks.Resolve(outline["Count"]!)).Value);
        Assert.Equal(3, Text(bookmarks).Split('\f').Count(page => page.StartsWith('T')));
    }

    [Fact]
    public void ARowThatDoesNotFitUnderTheHeader_IsCutThere_AndListsInTheHeader_CountFromTheStartInEachCopy()
    {
        using var tall = Converted(SmallPages + Table + Rows(4) + "<tr><td style='padding: 0'>a<br>b<br>c<br>d<br>e</table>");
        using var list = Converted(SmallPages + "<table style='border-spacing: 0'><thead><tr><th style='padding: 0'><ol style='margin: 0'><li>A</ol></thead>" + Rows(5) + "</table>");

        Assert.Equal("H\nr1\nr2\nr3\nr4\fH\na\nb\nc\nd\fe", Text(tall));
        Assert.Equal("1. A\nr1\nr2\nr3\nr4\f1. A\nr5", Text(list));
    }

    private static Thor.Pdf.Model.PdfDictionary PageDictionary(PdfDocument document, int page)
    {
        var tree = (Thor.Pdf.Model.PdfDictionary)document.Resolve(document.Catalog["Pages"]!);
        return (Thor.Pdf.Model.PdfDictionary)document.Resolve(((Thor.Pdf.Model.PdfArray)document.Resolve(tree["Kids"]!))[page]);
    }

    [Fact]
    public void ManyHeadingsInARow_AreLaidOutFast()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        using var document = Converted(SmallPages + string.Concat(Enumerable.Repeat("<h2>h</h2>", 20_000)) + "<p>end</p>");

        Assert.Equal(4001, document.Pages.Count);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), watch.Elapsed.ToString());
    }

    private void CopyFont(string fixture, string name)
    {
        Directory.CreateDirectory(Path.Combine(_directory, "fonts"));
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Fonts", fixture), Path.Combine(_directory, "fonts", name), overwrite: true);
    }

    [Fact]
    public void FontFaces_AreEmbedded_ACharacterTheyLackGoingToTheNextFont()
    {
        CopyFont("test-glyf.ttf", "f.ttf");
        File.WriteAllText(Path.Combine(_directory, "fonts", "f.woff2"), "not a font");
        var html = "<style>@font-face { font-family: \"My Font\"; src: local(Nothing), url(fonts/f.woff2) format('woff2'), url('fonts/f.ttf') }</style>" +
            "<p style=\"font-family: 'my font', sans-serif\">Hello \U0001D400 ü ア</p>";

        using var document = Converted(html, new HtmlConversionOptions { BaseDirectory = _directory });

        var glyphs = document.Pages[0].GetText().Glyphs.Where(glyph => !glyph.IsWhitespace).ToList();
        Assert.All(glyphs.Take(6), glyph => Assert.EndsWith("ThorTestGlyf-Regular", glyph.FontName, StringComparison.Ordinal));
        Assert.Equal("Helvetica", glyphs[6].FontName);
        // The question mark standing for ア is drawn in the first font that has one.
        Assert.EndsWith("ThorTestGlyf-Regular", glyphs[7].FontName, StringComparison.Ordinal);
        Assert.Equal("Hello \U0001D400 ü ?", Text(document));
    }

    [Fact]
    public void FontFaces_AreChosenByStyleThenWeight()
    {
        CopyFont("test-glyf.ttf", "regular.ttf");
        CopyFont("test-cff.otf", "bold.otf");
        var html = "<style>@font-face { font-family: F; src: url(fonts/regular.ttf) } " +
            "@font-face { font-family: F; src: url(fonts/bold.otf); font-weight: 600 900 } p { font-family: F }</style>" +
            "<p>Hello</p><p><b>Hello</b></p><p style='font-weight: 300'>Hello</p><p><i>Hello</i></p>";

        using var document = Converted(html, new HtmlConversionOptions { BaseDirectory = _directory });

        var names = document.Pages[0].GetText().Lines.Select(line => line.Glyphs[0].FontName.Split('+')[^1]).ToArray();
        Assert.Equal(["ThorTestGlyf-Regular", "ThorTestCff-Regular", "ThorTestGlyf-Regular", "ThorTestGlyf-Regular"], names);
    }

    [Fact]
    public void FontFaces_SplitByUnicodeRange_AreAllUsed_AndKeptSpacesStayInTheFont()
    {
        CopyFont("test-glyf.ttf", "latin.ttf");
        CopyFont("test-cff.otf", "other.otf");
        var html = "<style>@font-face { font-family: F; src: url(fonts/latin.ttf); unicode-range: U+0-7F }" +
            "@font-face { font-family: F; src: url(fonts/other.otf); unicode-range: U+4??, U+E9 }</style>" +
            "<pre style='font-family: F'>He  é</pre>";

        using var document = Converted(html, new HtmlConversionOptions { BaseDirectory = _directory });

        var names = document.Pages[0].GetText().Glyphs.Select(glyph => glyph.FontName.Split('+')[^1]).ToArray();
        Assert.All(names[..^1], name => Assert.Equal("ThorTestGlyf-Regular", name));
        Assert.Equal("ThorTestCff-Regular", names[^1]);
    }

    [Fact]
    public void AFamilyWhoseClosestFaceCannotBeRead_IsSkipped_AndGenericNamesCannotBeRedefined()
    {
        CopyFont("test-glyf.ttf", "regular.ttf");
        var html = "<style>@font-face { font-family: F; src: url(fonts/regular.ttf) } @font-face { font-family: F; src: url(fonts/none.woff2); font-weight: bold }" +
            "@font-face { font-family: serif; src: url(fonts/regular.ttf) }</style><p style='font-family: F, monospace'><b>x</b></p><p>y</p>";

        using var document = Converted(html, new HtmlConversionOptions { BaseDirectory = _directory });

        Assert.Equal(["Courier-Bold", "Times-Roman"], document.Pages[0].GetText().Glyphs.Select(glyph => glyph.FontName));
    }

    [Fact]
    public void FontFaces_ThatCannotBeRead_LeaveTheStandardFonts()
    {
        var html = "<style>@font-face { font-family: F; src: url(missing.ttf) } @font-face { font-family: G; src: url(../outside.ttf) }" +
            "@font-face { src: url(x.ttf) }</style><p style='font-family: F, G, monospace'>x</p>";

        using var document = Converted(html, new HtmlConversionOptions { BaseDirectory = _directory });

        Assert.Equal("Courier", document.Pages[0].GetText().Glyphs[0].FontName);
    }

    [Fact]
    public void FontFaceRules_AreRead()
    {
        var atRules = new CssAtRules();
        CssParser.ParseStyleSheet(
            "@font-face { font-family: Open  Sans; src: url(a.ttf), local(x), url(\"b.otf\") format(\"opentype\"); font-weight: bold; font-style: italic }" +
            "@font-face { font-family: 'X'; src: url(c.ttf); font-weight: 900 100 } @font-face { font-family: 1x; src: url(d.ttf) }",
            atRules, directory: "dir");

        Assert.Equal(2, atRules.FontFaces.Count);
        Assert.Equal(new CssFontFace("Open Sans", atRules.FontFaces[0].Sources, 700, 700, "italic", "dir"), atRules.FontFaces[0]);
        Assert.Equal([new("a.ttf", false), new("x", true), new("b.otf", false)], atRules.FontFaces[0].Sources);
        Assert.Equal((100, 900), (atRules.FontFaces[1].MinWeight, atRules.FontFaces[1].MaxWeight));
    }

    [Fact]
    public void Imports_AfterARule_OrNotForPrint_AreSkipped()
    {
        var imported = new List<string>();
        List<CssRule> Import(string url)
        {
            imported.Add(url);
            return [];
        }

        CssParser.ParseStyleSheet(
            "@charset \"x\"; @import 'a.css'; @import url(b.css) screen; @import url( 'c.css' ) print; p {} @import 'd.css';", null, Import);

        Assert.Equal(["a.css", "c.css"], imported);
    }

    [Fact]
    public void Resources_OutsideTheBaseDirectory_OrNotLocal_AreNotResolved()
    {
        var resources = new HtmlResources(_directory);

        Assert.Equal(Path.Combine(_directory, "a.css"), resources.Resolve("a.css", null));
        Assert.Equal(Path.Combine(_directory, "a b.css"), resources.Resolve("/a%20b.css#x", Path.Combine(_directory, "sub")));
        Assert.Equal(Path.Combine(_directory, "sub", "a.css"), resources.Resolve("a.css", Path.Combine(_directory, "sub")));
        Assert.Equal(Path.Combine(_directory, "a.css"), resources.Resolve(new Uri(Path.Combine(_directory, "a.css")).AbsoluteUri, null));
        Assert.Null(resources.Resolve("../a.css", null));
        Assert.Null(resources.Resolve("https://example.com/a.css", null));
        Assert.Null(resources.Resolve("data:text/css,p{}", null));
        Assert.Null(resources.Resolve("//example.com/a.css", null));
        Assert.Null(resources.Resolve("", null));
        Assert.Null(new HtmlResources(null).Resolve("a.css", null));

        // A root is a base directory like any other.
        var root = Path.GetPathRoot(_directory)!;
        Assert.Equal(Path.Combine(root, "a.css"), new HtmlResources(root).Resolve("a.css", null));
    }

    [Fact]
    public void ALinkInsideTheBaseDirectory_IsNotFollowed()
    {
        var outside = Directory.CreateTempSubdirectory("thorpdf-outside-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(outside, "s.css"), "p { font-weight: bold }");
            try
            {
                Directory.CreateSymbolicLink(Path.Combine(_directory, "link"), outside);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return; // Creating links needs a privilege on Windows.
            }

            var resources = new HtmlResources(_directory);
            Assert.NotNull(resources.Resolve("link/s.css", null));
            Assert.Null(resources.ReadStyleSheet("link/s.css", null));
        }
        finally
        {
            Directory.Delete(outside, recursive: true);
        }
    }

    [Fact]
    public void AnImportCycle_EndsAtTheDepthLimit()
    {
        File.WriteAllText(Path.Combine(_directory, "loop.css"), "@import 'loop.css'; p { font-weight: bold }");
        File.WriteAllText(Path.Combine(_directory, "page.html"), "<link rel=stylesheet href=loop.css><p>x");

        using var document = Reread(HtmlConverter.ConvertFile(Path.Combine(_directory, "page.html")));
        Assert.Equal("Times-Bold", document.Pages[0].GetText().Glyphs[0].FontName);
    }

    [Theory]
    [InlineData(new byte[] { 0xEF, 0xBB, 0xBF, (byte)'<', (byte)'p', (byte)'>', 0xC3, 0xA9 })]
    [InlineData(new byte[] { 0xFF, 0xFE, (byte)'<', 0, (byte)'p', 0, (byte)'>', 0, 0xE9, 0 })]
    [InlineData(new byte[] { (byte)'<', (byte)'p', (byte)'>', 0xC3, 0xA9 })]
    public void Files_AreReadInTheEncodingOfTheirByteOrderMark_ElseUtf8(byte[] data) =>
        Assert.Equal("<p>é", HtmlResources.DecodeHtml(data));

    [Fact]
    public void Files_AreReadInTheEncodingTheirMetaDeclares()
    {
        var latin = Encoding.Latin1.GetBytes("<meta charset=\"ISO-8859-1\"><p>é");
        Assert.EndsWith("<p>é", HtmlResources.DecodeHtml([.. latin, 0x80]).TrimEnd('€'), StringComparison.Ordinal);
        Assert.EndsWith("€", HtmlResources.DecodeHtml([.. latin, 0x80]), StringComparison.Ordinal);
        Assert.Equal("é", HtmlResources.DecodeHtml([.. Encoding.ASCII.GetBytes("<meta http-equiv=Content-Type content='text/html; charset=windows-1252'>"), 0xE9])[^1..]);
        Assert.Equal("é", HtmlResources.DecodeCss([.. Encoding.ASCII.GetBytes("@charset \"latin1\"; /*"), 0xE9])[^1..]);
    }

    [Fact]
    public void HiddenElements_AndTheHead_DrawNothing()
    {
        using var document = Converted("<head><style>.x { display: none }</style></head><p class=x>a</p><p hidden>b</p><p>c</p>");

        Assert.Equal("c", Text(document));
    }

    [Fact]
    public void AnEmptyDocument_IsOneBlankPage()
    {
        using var document = Converted(string.Empty);

        Assert.Single(document.Pages);
        Assert.Equal(string.Empty, Text(document));
    }

    [Fact]
    public void TooManyPages_AreRefused_Quickly()
    {
        var watch = Stopwatch.StartNew();
        var html = string.Concat(Enumerable.Repeat("<div style='height: 10000000pt'></div>", 20));

        Assert.Throws<InvalidOperationException>(() => HtmlConverter.Convert(html));
        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 10);
    }

    [Fact]
    public void DeepNesting_IsLaidOut()
    {
        var html = string.Concat(Enumerable.Repeat("<div style='margin-left:1px'><span>", 600)) + "x";

        using var document = Converted(html);
        Assert.Equal("x", Text(document));
    }

    [Fact]
    public void RandomDocuments_NeverThrow()
    {
        string[] pieces =
        [
            "<p>", "</p>", "<div style='margin:-5pt 3% auto; padding: 2em'>", "</div>", "<span style='background: red'>", "</span>",
            "<br>", "text ", "  ", "\n", "<pre>", "</pre>", "<b>", "<h1 style='break-after: page'>", "<style>@page { size: 10pt 10pt; margin: 9pt }</style>",
            "<div style='width: 5pt; border: 3pt dotted'>", "<p style='text-indent: -50pt; text-align: justify'>", "long words without breaks ",
            "<p style='white-space: pre-wrap'>", "\t", "&nbsp;", "中", "<div style='height: 1000pt'>", "<style>@page { size: a5 landscape }</style>",
        ];
        var random = new Random(6);
        for (var round = 0; round < 300; round++)
        {
            var html = string.Concat(Enumerable.Range(0, random.Next(1, 60)).Select(_ => pieces[random.Next(pieces.Length)]));
            using var document = HtmlConverter.Convert(html);
            using var output = new MemoryStream();
            document.Save(output);
        }
    }
}
