// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Diagnostics;
using System.Globalization;
using System.Text;
using Thor.Pdf.Document;
using Thor.Pdf.Html;
using Thor.Pdf.Model;

namespace Thor.Pdf.Tests.Html;

/// <summary>SVG drawings, written in the page or read as images, drawn as PDF paths.</summary>
public sealed class SvgTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("thorpdf-svg-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static PdfDocument Converted(string html)
    {
        using var document = HtmlConverter.Convert(html);
        using var output = new MemoryStream();
        document.Save(output);
        return PdfDocument.Open(output.ToArray());
    }

    private static string Content(PdfDocument document, int page = 0)
    {
        var tree = (PdfDictionary)document.Resolve(document.Catalog["Pages"]!);
        var dictionary = (PdfDictionary)document.Resolve(((PdfArray)document.Resolve(tree["Kids"]!))[page]);
        var contents = document.Resolve(dictionary["Contents"]!);
        var items = contents is PdfArray array ? array.ToArray() : [contents];
        return string.Concat(items.Select(item => Encoding.ASCII.GetString(((PdfStream)document.Resolve(item)).GetData())));
    }

    private static int Count(string text, string part) => text.Split(part).Length - 1;

    private static string Segments(string d) => string.Join(' ', SvgPath.Parse(d).Select(s => s.Kind switch
    {
        SvgSegmentKind.Move => FormattableString.Invariant($"M{s.X3},{s.Y3}"),
        SvgSegmentKind.Line => FormattableString.Invariant($"L{s.X3},{s.Y3}"),
        SvgSegmentKind.Curve => FormattableString.Invariant($"C{Math.Round(s.X3, 6)},{Math.Round(s.Y3, 6)}"),
        _ => "Z",
    }));

    [Fact]
    public void Svg_KeepsItsElementsAsWritten_UntilAnHtmlElementBreaksOut()
    {
        var document = HtmlDocument.Parse(
            "<p>a<svg viewBox='0 0 1 1'><circle r=1 /><title>t</title><style>x&lt;y<![CDATA[ a > b ]]></style><path d=''></path><p>after");
        var svg = document.Body.Descendants().Single(element => element.Name == "svg");

        Assert.True(svg.IsSvg);
        Assert.Equal(["circle", "title", "style", "path"], svg.Children.OfType<HtmlElement>().Select(element => element.Name));
        Assert.All(svg.Descendants(), element => Assert.True(element.IsSvg));
        Assert.Equal("x<y a > b ", ((HtmlElement)svg.Children[2]).TextContent);
        Assert.Equal(["p", "p"], document.Body.Children.OfType<HtmlElement>().Select(element => element.Name));
        Assert.Equal("after", document.Body.Children[1] is HtmlElement p ? p.TextContent : null);
        Assert.False(document.Body.Children.OfType<HtmlElement>().Last().IsSvg);
    }

    [Fact]
    public void TheHtmlOfAForeignObject_StaysInTheDrawing_AndEndTagsOfParagraphsLeaveIt()
    {
        var document = HtmlDocument.Parse("<svg><foreignObject><div>Hi</div></foreignObject><rect /></svg><svg><g></p>x");
        var svgs = document.Body.Children.OfType<HtmlElement>().ToList();

        Assert.Equal(["svg", "svg", "p"], svgs.Select(element => element.Name));
        Assert.Equal(["foreignobject", "rect"], svgs[0].Children.OfType<HtmlElement>().Select(element => element.Name));
        Assert.False(svgs[0].Descendants().Single(element => element.Name == "div").IsSvg);
        Assert.Equal("x", document.Body.Children[^1] is HtmlText text ? text.Text : null);
    }

    [Fact]
    public void Paths_ReadEveryCommand_RelativeOrNot_AndStopAtTheFirstError()
    {
        Assert.Equal("M10,20 L15,15 L16.5,15 L16.5,15.5 Z M11,21 L12,22", Segments("M10 20l5-5h1.5v.5zm1,1 1 1"));
        Assert.Equal("M0,0 C5,5 C10,0", Segments("M0 0a5 5 0 1010 0"));
        Assert.Equal("M0,0 C10,0 C20,0", Segments("M0 0Q5 5 10 0T20 0"));
        Assert.Equal("M0,0 C10,0 C20,0", Segments("M0 0C0 5 10 5 10 0S20 -5 20 0"));
        Assert.Equal("M0,0 L1,1", Segments("M0 0 L1 1 L2"));
        Assert.Equal(string.Empty, Segments("L1 1"));
        Assert.Equal("M1,1", Segments("M1 1 x"));
        Assert.Equal("M0,0 L10,0", Segments("M0 0 A0 5 0 0 1 10 0"));
    }

    [Fact]
    public void Arcs_EndWhereTheyAreSent_AndHalfCirclesTakeTwoQuarters()
    {
        var segments = SvgPath.Parse("M0 0 A5 5 0 0 1 10 0");
        Assert.Equal(3, segments.Count);
        Assert.Equal((10, 0), (segments[^1].X3, segments[^1].Y3));
        Assert.Equal(-5, segments[1].Y3, 6); // the sweep flag turns it through negative y first
    }

    [Fact]
    public void Transforms_MultiplyLeftToRight()
    {
        var matrix = SvgPicture.Transform("translate(10 0), rotate(90 10 10) scale(2)")!.Value;
        Assert.Equal((0, 2, -2, 0, 30, 0), (Math.Round(matrix.A, 9), Math.Round(matrix.B, 9), Math.Round(matrix.C, 9), Math.Round(matrix.D, 9), Math.Round(matrix.E, 9), Math.Round(matrix.F, 9)));
        Assert.Null(SvgPicture.Transform("rotate(1 2)"));
        Assert.Null(SvgPicture.Transform("spin(1)"));
    }

    [Fact]
    public void InlineDrawings_StandInTheLine_AsPathsPaintedWithTheirColours()
    {
        using var document = Converted(
            "<p style='color: #00f'>a<svg width=20 height=10><rect width=20 height=10 fill=red /><circle cx=5 cy=5 r=4 fill=currentColor " +
            "stroke=#0f0 stroke-width=2 stroke-dasharray='1 2 3' opacity=.5 /></svg>b</p>");

        var glyphs = document.Pages[0].GetText().Glyphs;
        Assert.Equal(15, glyphs.First(glyph => glyph.Text == "b").Bounds.Left - glyphs.First(glyph => glyph.Text == "a").Bounds.Right, 1);
        var content = Content(document);
        Assert.Contains("1 0 0 rg", content, StringComparison.Ordinal);
        Assert.Contains("0 0 1 rg", content, StringComparison.Ordinal);
        Assert.Contains("0 1 0 RG", content, StringComparison.Ordinal);
        Assert.Contains("[1 2 3 1 2 3] 0 d", content, StringComparison.Ordinal);
        Assert.Equal(1, Count(content, "\nf\n"));
        Assert.Equal(1, Count(content, "\nB\n"));
        Assert.Contains("W n", content, StringComparison.Ordinal);
    }

    [Fact]
    public void Symbols_AreDrawnWhereTheyAreUsed_AndHiddenOnesTakeNoRoom()
    {
        using var document = Converted(
            "<svg width=0 height=0><symbol id=dot viewBox='0 0 2 2'><circle cx=1 cy=1 r=1 fill=red /></symbol></svg>" +
            "<p>a<svg width=10 height=10><use href='#dot' width=10 height=10 /><use xlink:href='#dot' x=5 /></svg>b</p>" +
            "<svg style='display: none'><rect width=5 height=5 /></svg>");

        Assert.Equal(2, Count(Content(document), "\nf\n"));
    }

    [Fact]
    public void SvgFiles_AndDataUrls_AreImages_SizedByTheirAttributesOrViewBox()
    {
        File.WriteAllText(Path.Combine(_directory, "icon.svg"),
            "<?xml version='1.0'?><!DOCTYPE svg><svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 24 12'>" +
            "<defs><linearGradient id='g'><stop offset='0' stop-color='#0f0'/></linearGradient></defs><rect width='24' height='12' fill='url(#g)'/></svg>");
        File.WriteAllText(Path.Combine(_directory, "broken.svg"), "<svg");
        File.WriteAllText(Path.Combine(_directory, "page.html"),
            "<p>a<img src='icon.svg' width=48>b</p><p>c<img src=\"data:image/svg+xml,%3Csvg width='30' height='15'%3E%3Crect width='30' height='15'/%3E%3C/svg%3E\">d</p>" +
            "<img src='broken.svg' alt='alt'>");

        using var converted = HtmlConverter.ConvertFile(Path.Combine(_directory, "page.html"));
        using var output = new MemoryStream();
        converted.Save(output);
        using var document = PdfDocument.Open(output.ToArray());

        var glyphs = document.Pages[0].GetText().Glyphs;
        double Gap(string left, string right) => glyphs.First(g => g.Text == right).Bounds.Left - glyphs.First(g => g.Text == left).Bounds.Right;
        Assert.Equal(36, Gap("a", "b"), 1);
        Assert.Equal(22.5, Gap("c", "d"), 1);
        Assert.Contains("0 1 0 rg", Content(document), StringComparison.Ordinal);
        Assert.Contains("alt", document.ExtractText(), StringComparison.Ordinal);
    }

    [Fact]
    public void TheTitleOfADrawing_IsNotTheTitleOfTheDocument()
    {
        using var document = Converted("<svg><title>Drawing</title></svg>");
        Assert.Null(document.Info.Title);
    }

    [Fact]
    public void UsesOfUses_AndUsesOfThemselves_StopAtTheLimits()
    {
        var html = new StringBuilder("<svg width=10 height=10><defs><g id=a0><rect width=1 height=1 /></g>");
        for (var i = 1; i < 8; i++)
        {
            html.Append(CultureInfo.InvariantCulture, $"<g id=a{i}>").Append(string.Concat(Enumerable.Repeat("<use href=#a" + (i - 1) + " />", 10))).Append("</g>");
        }

        html.Append("<g id=loop><use href=#loop /><rect width=1 height=1 /></g></defs><use href=#a7 /><use href=#loop /></svg>");
        var watch = Stopwatch.StartNew();
        using var document = Converted(html.ToString());

        Assert.InRange(Count(Content(document), "\nf\n"), 1, 100_000);
        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 20);
    }

    [Fact]
    public void ASwitch_DrawsItsFirstDrawableChild_AndAnInvalidPaint_KeepsTheInheritedOne()
    {
        using var document = Converted(
            "<svg width=10 height=10 fill=blue><switch><title>t</title><foreignObject /><g><rect width=5 height=5 fill=nonsense /></g>" +
            "<rect width=9 height=9 fill=red /></switch></svg>");

        var content = Content(document);
        Assert.Contains("0 0 1 rg", content, StringComparison.Ordinal);
        Assert.DoesNotContain("1 0 0 rg", content, StringComparison.Ordinal);
    }

    [Fact]
    public void LongPathsUsedAgainAndAgain_AndLongPaintFallbacks_StayCheap()
    {
        var path = "M0 0" + string.Concat(Enumerable.Repeat(" L1 1", 200_000));
        var fill = string.Concat(Enumerable.Repeat("url(#n) ", 20_000));
        var html = $"<svg width=10 height=10><g id=g><use href=#g /><use href=#g /><path d='{path}' fill='{fill}' stroke=red /></g></svg>";
        var watch = Stopwatch.StartNew();
        using var document = Converted(string.Concat(Enumerable.Repeat(html, 5)));

        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 30);
    }

    private static PdfDictionary Shading(PdfDocument document, string name)
    {
        var tree = (PdfDictionary)document.Resolve(document.Catalog["Pages"]!);
        var page = (PdfDictionary)document.Resolve(((PdfArray)document.Resolve(tree["Kids"]!))[0]);
        var shadings = (PdfDictionary)document.Resolve(((PdfDictionary)document.Resolve(page["Resources"]!))["Shading"]!);
        return (PdfDictionary)document.Resolve(shadings[name]!);
    }

    private static string Numbers(PdfDocument document, PdfObject? array) =>
        string.Join(' ', ((PdfArray)document.Resolve(array!)).Select(item => ((PdfNumber)document.Resolve(item)).Value.ToString(CultureInfo.InvariantCulture)));

    [Fact]
    public void ALinearGradient_IsAnAxialShading_ClippedToTheShape_InItsBoundingBox()
    {
        using var document = Converted(
            "<svg width=100 height=100><defs><linearGradient id=g><stop offset=0 stop-color=red /><stop offset=100% stop-color=#00f /></linearGradient></defs>" +
            "<rect x=10 y=20 width=40 height=30 fill='url(#g)' stroke='url(#g)' /></svg>");

        var content = Content(document);
        Assert.Contains("W n\n40 0 0 30 10 20 cm\n/Sh1 sh", content, StringComparison.Ordinal);
        Assert.Contains("1 0 0 RG", content, StringComparison.Ordinal); // A stroke takes the first stop's colour.
        Assert.Equal(1, Count(content, "\nS\n"));
        var shading = Shading(document, "Sh1");
        Assert.Equal(2, ((PdfNumber)shading["ShadingType"]!).Value);
        Assert.Equal("0 0 1 0", Numbers(document, shading["Coords"]));
        var function = (PdfDictionary)document.Resolve(shading["Function"]!);
        Assert.Equal("1 0 0", Numbers(document, function["C0"]));
        Assert.Equal("0 0 1", Numbers(document, function["C1"]));
    }

    [Fact]
    public void ARadialGradient_TakesItsStopsThroughHref_AndStitchesThem_WithSharpEdgesWhereOffsetsMeet()
    {
        using var document = Converted(
            "<svg width=100 height=100><linearGradient id=a><stop offset=.2 stop-color=red /><stop offset=.5 stop-color=red />" +
            "<stop offset=.5 stop-color=blue /><stop offset=.4 stop-color=lime /></linearGradient>" +
            "<radialGradient id=b href=#a cx=5 cy=6 r=4 fx=4 gradientUnits=userSpaceOnUse gradientTransform='translate(1 2)' />" +
            "<circle cx=5 cy=5 r=5 fill='url(#b)' fill-opacity=.5 /></svg>");

        var content = Content(document);
        Assert.Contains("W n\n1 0 0 1 1 2 cm\n/Sh1 sh", content, StringComparison.Ordinal);
        Assert.Contains(" gs\n", content, StringComparison.Ordinal);
        var shading = Shading(document, "Sh1");
        Assert.Equal(3, ((PdfNumber)shading["ShadingType"]!).Value);
        Assert.Equal("4 6 0 5 6 4", Numbers(document, shading["Coords"]));
        var function = (PdfDictionary)document.Resolve(shading["Function"]!);
        // Red up to 0.5, then lime: its offset cannot go back to 0.4, so it meets blue at 0.5 and blue shows nowhere.
        Assert.Equal(3, ((PdfNumber)function["FunctionType"]!).Value);
        Assert.Equal("0.2 0.5", Numbers(document, function["Bounds"]));
        Assert.Equal(3, ((PdfArray)document.Resolve(function["Functions"]!)).Count);
    }

    [Theory]
    [InlineData("<path d='M 1e400 0 L 0 0' stroke=red />")]
    [InlineData("<linearGradient id=z gradientTransform='scale(0)'><stop /><stop offset=1 /></linearGradient><rect width=5 height=5 fill='url(#z)' />")]
    [InlineData("<radialGradient id=r r=0><stop /><stop offset=1 /></radialGradient><path d='M0 0 H5' fill='url(#r)' /><rect width=5 height=5 fill='url(#r)' />")]
    [InlineData("<linearGradient id=l href=#l x1=1e400><stop /><stop offset=x /></linearGradient><rect width=5 height=5 fill='url(#l)' />")]
    [InlineData("<rect width=1e300 height=1e300 transform='scale(1e300)' />")]
    [InlineData("<rect width=10 height=10 transform='scale(0)' />")]
    [InlineData("<circle r=-5 /><ellipse rx=5 /><line x1=a stroke=red stroke-width=-1 /><polygon points='1 2 3' />")]
    [InlineData("<rect width=5 height=5 style='fill: url(#nothing) ; stroke: url(#x) blue; stroke-dasharray: 0 0; stroke-dashoffset: -3; stroke-miterlimit: 0.5' />")]
    [InlineData("<g transform='matrix(1 2 3)'><use href='nothing' /><use href='#'/></g><svg width=-1><rect width=1 height=1/></svg>")]
    [InlineData("<path d='M0 0 A 1e308 1e308 0 1 1 1e-300 0 z m' fill-rule=evenodd />")]
    public void BrokenDrawings_DrawWhatTheyCan_AndNeverFail(string inside)
    {
        using var document = Converted($"<svg viewBox='0 0 10 10' width=100 height=100>{inside}</svg>");
        Assert.Single(document.Pages);
    }
}
