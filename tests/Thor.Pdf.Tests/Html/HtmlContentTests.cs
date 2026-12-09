// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Diagnostics;
using System.Text;
using Thor.Pdf.Document;
using Thor.Pdf.Html;
using Thor.Pdf.Model;
using Thor.Pdf.Text;

namespace Thor.Pdf.Tests.Html;

/// <summary>Lists, tables, images, links and the outline of converted HTML.</summary>
public sealed class HtmlContentTests : IDisposable
{
    // A red pixel.
    private const string Pixel = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8DwHwAFBQIAX8jx0gAAAABJRU5ErkJggg==";

    // Half an inch of page margin and the body's 8px.
    private const double Left = 36 + 6;

    private readonly string _directory = Directory.CreateTempSubdirectory("thorpdf-html-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static PdfDocument Converted(string html, HtmlConversionOptions? options = null)
    {
        using var document = HtmlConverter.Convert(html, options);
        using var output = new MemoryStream();
        document.Save(output);
        return PdfDocument.Open(output.ToArray());
    }

    private static string Text(PdfDocument document) => document.ExtractText().Replace(' ', ' ');

    private static PdfTextGlyph Glyph(PdfDocument document, string text, int page = 0) =>
        document.Pages[page].GetText().Glyphs.First(glyph => glyph.Text == text);

    private static PdfDictionary Page(PdfDocument document, int page = 0)
    {
        var tree = (PdfDictionary)document.Resolve(document.Catalog["Pages"]!);
        return (PdfDictionary)document.Resolve(((PdfArray)document.Resolve(tree["Kids"]!))[page]);
    }

    private static string Content(PdfDocument document, int page = 0)
    {
        var contents = document.Resolve(Page(document, page)["Contents"]!);
        var items = contents is PdfArray array ? array.ToArray() : [contents];
        return string.Concat(items.Select(item => Encoding.ASCII.GetString(((PdfStream)document.Resolve(item)).GetData())));
    }

    private static List<PdfDictionary> Links(PdfDocument document, int page = 0) =>
        document.Resolve(Page(document, page)["Annots"]) is PdfArray annots
            ? [.. annots.Select(annot => (PdfDictionary)document.Resolve(annot))]
            : [];

    private static PdfDictionary Dictionary(PdfDocument document, PdfDictionary parent, string key) =>
        (PdfDictionary)document.Resolve(parent[key]!);

    private static string Title(PdfDocument document, PdfDictionary item) => ((PdfString)document.Resolve(item["Title"]!)).Text;

    [Fact]
    public void Lists_NumberTheirItems_FromStartAndValue_InTheirStyle()
    {
        using var document = Converted(
            "<ol start=3><li>x<li value=10>y<li>z</ol><ol type=i><li>p<li>q</ol><ol reversed><li>r<li>s</ol>" +
            "<ul style='list-style: upper-alpha'><li>u</ul>");

        Assert.Equal("3. x\n10. y\n11. z\ni. p\nii. q\n2. r\n1. s\nA. u", Text(document));
        // Markers hang left of the content, which the list's 40px of padding moves right.
        Assert.True(Glyph(document, "3").Bounds.Right < Left + 30);
        Assert.Equal(Left + 30, Glyph(document, "x").Bounds.Left, 6);
    }

    [Fact]
    public void Bullets_AreShapes_BesideTheFirstLine_EvenOfANestedList()
    {
        using var document = Converted("<ul><li>a<li><ul><li>b</ul></li><li style='list-style: square'>c<li style='list-style:none'>d</ul>");

        Assert.Equal("a\nb\nc\nd", Text(document));
        var content = Content(document);
        // Two discs (one for a, one for the item holding the nested list), a circle, a square.
        Assert.Equal(3, content.Split(" c\n").Length - 1 is var curves ? curves / 4 : 0);
        Assert.Contains("\nS\n", content, StringComparison.Ordinal);
    }

    [Fact]
    public void AnEmptyItem_TakesALine_ForItsMarker()
    {
        using var empty = Converted("<ul><li>a<li><li>b</ul>");
        using var full = Converted("<ul><li>a<li>c<li>b</ul>");

        Assert.Equal(Glyph(full, "b").Bounds.Bottom, Glyph(empty, "b").Bounds.Bottom, 6);
    }

    [Fact]
    public void DefinitionTerms_AreNotBold()
    {
        using var document = Converted("<dl><dt>t<dd>d</dl>");

        Assert.Equal("Times-Roman", Glyph(document, "t").FontName);
    }

    [Theory]
    [InlineData(4, "upper-roman", "IV")]
    [InlineData(1999, "lower-roman", "mcmxcix")]
    [InlineData(4000, "lower-roman", "4000")]
    [InlineData(28, "lower-alpha", "ab")]
    [InlineData(0, "lower-alpha", "0")]
    [InlineData(5, "decimal-leading-zero", "05")]
    [InlineData(-3, "decimal", "-3")]
    public void Counters_AreWritten_InTheirStyle(int value, string kind, string expected) =>
        Assert.Equal(expected, HtmlLayout.CounterText(value, kind));

    [Fact]
    public void Tables_ShrinkToTheirContent_CellsSideBySide_AndSpansAcrossColumns()
    {
        using var document = Converted("<table border=1><tr><td>a</td><td>bbbbbbbb</td></tr><tr><td colspan=2>c</td></tr></table>");

        Assert.Equal("a bbbbbbbb\nc", Text(document));
        var (a, b, c) = (Glyph(document, "a"), Glyph(document, "b"), Glyph(document, "c"));
        Assert.True(b.Bounds.Left > a.Bounds.Right);
        Assert.Equal(a.Bounds.Left, c.Bounds.Left, 6);
        Assert.True(c.Bounds.Top < a.Bounds.Bottom);
        Assert.True(document.Pages[0].GetText().Glyphs.Max(glyph => glyph.Bounds.Right) < 200);
    }

    [Fact]
    public void PercentWidths_ShareTheTable()
    {
        using var document = Converted(
            "<body style='margin:0'><table style='width:100%; border-spacing:0'><tr><td width=25% style='padding:0'>a<td style='padding:0'>b</table>");

        var width = 595.2756 - 72;
        Assert.Equal(36 + (width / 4), Glyph(document, "b").Bounds.Left, 3);
    }

    [Fact]
    public void RowSpans_KeepTheirColumns_AndCellsAlignInTheMiddle()
    {
        using var document = Converted("<table><tr><td rowspan=2>x<td>a<tr><td>b</table><table><tr><td>m<td>1<br>2<br>3</table>");

        Assert.Equal(Glyph(document, "a").Bounds.Left, Glyph(document, "b").Bounds.Left, 6);
        Assert.Equal(Glyph(document, "2").Bounds.Bottom, Glyph(document, "m").Bounds.Bottom, 6);
    }

    [Fact]
    public void CollapsedBorders_AreDrawnOnce_WhereCellsMeet()
    {
        const string Cells = "<tr><td style='border:2pt solid; padding:0'>a<td style='border:2pt solid; padding:0'>b</table>";
        using var separate = Converted("<table style='border-spacing:0'>" + Cells);
        using var collapsed = Converted("<table style='border-collapse:collapse'>" + Cells);

        Assert.Equal(Glyph(separate, "b").Bounds.Left - 2, Glyph(collapsed, "b").Bounds.Left, 6);
        Assert.Equal(Glyph(separate, "a").Bounds.Left, Glyph(collapsed, "a").Bounds.Left, 6);
    }

    [Fact]
    public void Sections_AreLaidHeaderFirst_FooterLast_CaptionAbove()
    {
        using var document = Converted(
            "<table><caption>T</caption><tfoot><tr><td>f</tfoot><tbody><tr><td>b</tbody><thead><tr><td>h</thead></table>");

        Assert.Equal("T\nh\nb\nf", Text(document));
    }

    [Fact]
    public void PresentationalAttributes_StyleTables_WithoutInjectingDeclarations()
    {
        var html = HtmlDocument.Parse(
            "<table cellpadding=10 cellspacing=4 border=2 align=center bgcolor=ff0000><tr valign=top><td nowrap width=50 bgcolor='red; display:none'>x</table>");
        var styles = HtmlStyles.Compute(html);
        var table = html.Body.Descendants().First(element => element.Name == "table");
        var cell = html.Body.Descendants().First(element => element.Name == "td");

        Assert.Equal(7.5, styles[cell].Padding.Top.Value);
        Assert.Equal((3.0, 3.0), styles[table].BorderSpacing);
        Assert.Equal(1.5, styles[table].BorderWidth.Left);
        Assert.Equal(0.75, styles[cell].BorderWidth.Left);
        Assert.Equal(CssUnit.Auto, styles[table].Margin.Left.Unit);
        Assert.NotNull(styles[table].BackgroundColor);
        Assert.Equal("table-cell", styles[cell].Display);
        Assert.Null(styles[cell].BackgroundColor);
        Assert.Equal("top", styles[cell].VerticalAlign);
        Assert.Equal("nowrap", styles[cell].WhiteSpace);
        Assert.Equal(37.5, styles[cell].Width.Value);
    }

    [Fact]
    public void Images_FromDataUrls_StandInTheLine_AtTheirSize()
    {
        using var document = Converted($"<p>a<img src='data:image/png;base64,{Pixel}' width=20 height=10>b</p>");

        Assert.Contains(" Do", Content(document), StringComparison.Ordinal);
        Assert.Equal(15, Glyph(document, "b").Bounds.Left - Glyph(document, "a").Bounds.Right, 1);
    }

    [Fact]
    public void Images_FromFiles_AreReadUnderTheBaseDirectoryOnly_ElseTheirAltShows()
    {
        File.WriteAllBytes(Path.Combine(_directory, "pixel.png"), Convert.FromBase64String(Pixel));
        File.WriteAllText(Path.Combine(_directory, "page.html"), "<img src='pixel.png' alt='inside'><img src='../pixel.png' alt='outside'><img src='broken.png' alt='missing'>");

        using var converted = HtmlConverter.ConvertFile(Path.Combine(_directory, "page.html"));
        using var output = new MemoryStream();
        converted.Save(output);
        using var document = PdfDocument.Open(output.ToArray());

        Assert.Equal("outsidemissing", Text(document));
        Assert.Single(Content(document).Split(" Do").Skip(1));
    }

    [Fact]
    public void Links_BecomeAnnotations_ToUrlsAndToElements()
    {
        using var document = Converted(
            "<p><a href='https://example.com/a b'>web</a> <a href='#t'>inside</a> <a href='javascript:alert(1)'>js</a> <a href='page.html'>rel</a></p>" +
            "<h2 id=t style='break-before:page'>target</h2>");

        var links = Links(document);
        Assert.Equal(2, links.Count);
        var action = Dictionary(document, links[0], "A");
        Assert.Equal("https://example.com/a%20b", ((PdfString)document.Resolve(action["URI"]!)).Text);
        var destination = (PdfArray)document.Resolve(links[1]["Dest"]!);
        Assert.Equal(((PdfArray)document.Resolve(((PdfDictionary)document.Resolve(document.Catalog["Pages"]!))["Kids"]!))[1], destination[0]);
        var web = Glyph(document, "w");
        var rect = ((PdfArray)document.Resolve(links[0]["Rect"]!)).Select(n => ((PdfNumber)document.Resolve(n)).Value).ToArray();
        Assert.True(rect[0] <= web.Bounds.Left + 0.01 && rect[2] >= Glyph(document, "b").Bounds.Right - 0.01);
    }

    [Fact]
    public void Headings_MakeTheOutline_NestedByLevel()
    {
        using var document = Converted("<h1>A</h1><h2>B</h2><h3>B1</h3><h2>C</h2><h1>D <b>bold</b></h1><h4 style='display:none'>hidden</h4>");

        var outlines = Dictionary(document, document.Catalog, "Outlines");
        Assert.Equal(5, ((PdfNumber)document.Resolve(outlines["Count"]!)).Value);
        var a = Dictionary(document, outlines, "First");
        Assert.Equal("A", Title(document, a));
        var b = Dictionary(document, a, "First");
        Assert.Equal("B", Title(document, b));
        Assert.Equal("B1", Title(document, Dictionary(document, b, "First")));
        Assert.Equal("C", Title(document, Dictionary(document, b, "Next")));
        Assert.Equal("D bold", Title(document, Dictionary(document, a, "Next")));
        Assert.Equal("D bold", Title(document, Dictionary(document, outlines, "Last")));
    }

    [Fact]
    public void HostileTables_StayFast_AndThrowNothing()
    {
        var wide = new StringBuilder("<table>");
        for (var r = 0; r < 300; r++)
        {
            wide.Append("<tr><td colspan=1000>x<td rowspan=0>y<td>z");
        }

        var nested = string.Concat(Enumerable.Repeat("<table><tr><td>", 120)) + "deep";
        var watch = Stopwatch.StartNew();
        using (Converted(wide.ToString()))
        {
        }

        using (var document = Converted(nested))
        {
            // The nested paddings leave the innermost cell no room: its word breaks between characters, on the page.
            Assert.Contains("deep", Text(document).Replace("\n", "", StringComparison.Ordinal), StringComparison.Ordinal);
        }

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), watch.Elapsed.ToString());
    }

    [Fact]
    public void ReviewedCases_RootListItem_ShortTableHeight_TableWithoutRows()
    {
        using (var root = Converted("<style>html{display:list-item}</style><p>x"))
        {
            Assert.Contains("x", Text(root), StringComparison.Ordinal);
        }

        using (var tall = Converted("<table height=10><tr><td>a<br>b<br>c</table><p>after"))
        {
            Assert.True(Glyph(tall, "f").Bounds.Top < Glyph(tall, "c").Bounds.Bottom);
        }

        using var cells = Converted("<div style='display:table'><div style='display:table-cell'>A</div><div style='display:table-cell'>B</div></div>");
        Assert.Equal("A\nB", Text(cells));
    }

    [Fact]
    public void HugePngs_AreNotDecoded()
    {
        // A grey PNG of 9000 by 9000 zeros: 81 megapixels from a few hundred kilobytes.
        const int Side = 9000;
        using var idat = new MemoryStream();
        using (var zlib = new System.IO.Compression.ZLibStream(idat, System.IO.Compression.CompressionLevel.SmallestSize, leaveOpen: true))
        {
            var row = new byte[Side + 1];
            for (var y = 0; y < Side; y++)
            {
                zlib.Write(row);
            }
        }

        using var png = new MemoryStream();
        png.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]);
        void Chunk(string type, byte[] data)
        {
            png.Write([(byte)(data.Length >> 24), (byte)(data.Length >> 16), (byte)(data.Length >> 8), (byte)data.Length]);
            png.Write(Encoding.ASCII.GetBytes(type));
            png.Write(data);
            png.Write(new byte[4]); // CRCs are not checked.
        }

        Chunk("IHDR", [0, 0, Side >> 8, Side & 0xFF, 0, 0, Side >> 8, Side & 0xFF, 8, 0, 0, 0, 0]);
        Chunk("IDAT", idat.ToArray());
        Chunk("IEND", []);

        var before = GC.GetTotalAllocatedBytes(precise: true);
        using var document = Converted($"<img src='data:image/png;base64,{Convert.ToBase64String(png.ToArray())}' alt='big'>");
        Assert.Equal("big", Text(document));
        Assert.True(GC.GetTotalAllocatedBytes(precise: true) - before < 60_000_000);
    }

    [Fact]
    public void RandomTableAndListSoup_ThrowsNothing()
    {
        string[] pieces =
        [
            "<table>", "</table>", "<tr>", "<td>", "<th colspan=3>", "<td rowspan=2>", "</td>", "<caption>c", "<thead>",
            "<tfoot>", "<ul>", "<ol start=-5>", "<li>", "</li>", "text ", "<a href='#x'>", "</a>", "<h2 id=x>h", "</h2>",
            "<img src='data:image/png;base64," + Pixel + "' width=50%>", "<img src='data:x'>", "<br>", "<p>",
            "<td style='width:30pt; border:1pt solid'>", "<table style='border-collapse:collapse; width:50%'>",
            "<td style='vertical-align:bottom'>", "<li value=x>", "<div style='display:table-cell'>",
        ];
        var random = new Random(4);
        for (var i = 0; i < 300; i++)
        {
            var html = string.Concat(Enumerable.Range(0, random.Next(1, 60)).Select(_ => pieces[random.Next(pieces.Length)]));
            using var document = Converted(html);
            Assert.True(document.Pages.Count >= 1, html);
        }
    }

    [Theory]
    [InlineData("2pt")]
    [InlineData(".2em")]
    public void LetterSpacing_SpacesTheCharacters_ThroughTc_AndIsReset(string spacing)
    {
        using var document = Converted($"<p style='font-family: monospace; font-size: 10pt; letter-spacing: {spacing}'>ab</p><p style='font-family: monospace; font-size: 10pt'>cd</p>");

        // Courier is 6 points a character at size 10, and 2 points more.
        Assert.Equal(8, Glyph(document, "b").Bounds.Left - Glyph(document, "a").Bounds.Left, 6);
        Assert.Equal(6, Glyph(document, "d").Bounds.Left - Glyph(document, "c").Bounds.Left, 6);
        var content = Content(document);
        Assert.Contains("2 Tc\n", content, StringComparison.Ordinal);
        Assert.Contains("0 Tc\nET\n", content, StringComparison.Ordinal);
    }

    [Fact]
    public void LetterSpacing_WidensTheWords_ThatTheLinesAreBrokenFrom()
    {
        // "aaa bbb" is 42 points; with 1 point after each character, 49: more than the 45 of the box.
        const string Style = "font-family: monospace; font-size: 10pt; width: 45pt";
        using var plain = Converted($"<p style='{Style}'>aaa bbb</p>");
        using var spaced = Converted($"<p style='{Style}; letter-spacing: 1pt'>aaa bbb</p>");

        Assert.Equal("aaa bbb", Text(plain).Trim());
        Assert.Equal("aaa\nbbb", Text(spaced).Trim().ReplaceLineEndings("\n"));
    }
}
