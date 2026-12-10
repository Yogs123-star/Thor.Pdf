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

    private static PdfDocument Converted(string html, HtmlConversionOptions? options = null)
    {
        using var document = HtmlConverter.Convert(html, options);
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
        // The stroke, white in a soft mask, bounds a second shading: the page strokes nothing itself.
        Assert.Equal(0, Count(content, "\nS\n"));
        Assert.Contains(" gs\n40 0 0 30 10 20 cm\n/Sh2 sh", content, StringComparison.Ordinal);
        Assert.Contains("1 G", Masks(document).Single(), StringComparison.Ordinal);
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
    [InlineData("<mask id=m><rect width=5 height=5 mask='url(#m)' fill=white /></mask><rect width=5 height=5 mask='url(#m)' />")]
    [InlineData("<clipPath id=c><text clip-path='url(#c)'>a</text><use href=#c /></clipPath><g clip-path='url(#c)'><rect width=5 height=5 /></g>")]
    [InlineData("<text x=1e400 y=a dx='' font-size=-3>a<tspan font-size=1e300>b</tspan></text><text font-family='\"' x=1e300>c</text><text />")]
    [InlineData("<linearGradient id=r spreadMethod=repeat x2=1e-300><stop /><stop offset=1 stop-opacity=x /></linearGradient><rect width=1e8 height=5 fill='url(#r)' stroke='url(#r)' />")]
    [InlineData("<radialGradient id=r spreadMethod=reflect fr=1 r=.5><stop /><stop offset=1 /></radialGradient><rect width=5 height=5 fill='url(#r)' />")]
    public void BrokenDrawings_DrawWhatTheyCan_AndNeverFail(string inside)
    {
        using var document = Converted($"<svg viewBox='0 0 10 10' width=100 height=100>{inside}</svg>");
        Assert.Single(document.Pages);
    }

    /// <summary>The content of the groups the soft masks of the first page draw, in order.</summary>
    private static List<string> Masks(PdfDocument document)
    {
        var tree = (PdfDictionary)document.Resolve(document.Catalog["Pages"]!);
        var page = (PdfDictionary)document.Resolve(((PdfArray)document.Resolve(tree["Kids"]!))[0]);
        var masks = new List<string>();
        void Read(PdfDictionary? resources)
        {
            if (resources?["ExtGState"] is not { } states)
            {
                return;
            }

            foreach (var (_, value) in (PdfDictionary)document.Resolve(states))
            {
                if (document.Resolve(value) is PdfDictionary { } state && state["SMask"] is { } mask)
                {
                    var group = (PdfStream)document.Resolve(((PdfDictionary)document.Resolve(mask))["G"]!);
                    masks.Add(Encoding.ASCII.GetString(group.GetData()));
                    Read(group.Dictionary["Resources"] is { } inner ? (PdfDictionary)document.Resolve(inner) : null);
                }
            }
        }

        Read((PdfDictionary)document.Resolve(page["Resources"]!));
        return masks;
    }

    [Fact]
    public void Text_IsLaidOutFromItsPosition_InThePagesFonts_TspansChangingItsStyle()
    {
        using var document = Converted(
            "<svg width=300 height=100 style='font-family: sans-serif'><text x=10 y=30 font-size=20 fill=blue>Hello\n  <tspan font-weight=bold fill=red>world</tspan>" +
            "<tspan dy=-10 font-style=italic> up </tspan></text></svg>");

        var content = Content(document);
        Assert.Contains("0 0 1 rg", content, StringComparison.Ordinal);
        Assert.Contains("1 0 0 rg", content, StringComparison.Ordinal);
        Assert.Contains("Hello world", document.ExtractText(), StringComparison.Ordinal);
        var glyphs = document.Pages[0].GetText().Glyphs;
        var (h, w, u) = (glyphs.First(g => g.Text == "H"), glyphs.First(g => g.Text == "w"), glyphs.First(g => g.Text == "u"));
        Assert.True(w.Bounds.Left > h.Bounds.Right);
        Assert.Equal(7.5, u.Bounds.Bottom - h.Bounds.Bottom, 1); // dy -10 pixels: 7.5 points higher, the page's y going up.
        Assert.True(h.Bounds.Top > h.Bounds.Bottom); // Upright, the drawing's y going down.
        Assert.Contains("Helvetica-Bold", string.Join(' ', glyphs.Select(g => g.FontName)), StringComparison.Ordinal);
    }

    [Fact]
    public void TextAnchor_AlignsEachChunk_OnItsX()
    {
        using var document = Converted(
            "<svg width=300 height=100><text x=100 y=20 text-anchor=middle font-size=20>ab</text><text x=100 y=50 text-anchor=end>cd</text>" +
            "<text x=100 y=80>e<tspan x=200 text-anchor=end>f</tspan></text></svg>");

        var glyphs = document.Pages[0].GetText().Glyphs;
        var g = (string text) => glyphs.First(glyph => glyph.Text == text).Bounds;
        var x = g("e").Left;
        Assert.Equal(x, g("d").Right, 0.5);
        Assert.Equal(x, (g("a").Left + g("b").Right) / 2, 0.5);
        Assert.Equal(x + 75, g("f").Right, 0.5);
    }

    [Fact]
    public void AClipPathOfShapes_IsOneClip_InThePagesSpace_AndOneOfTextIsAMask()
    {
        using var document = Converted(
            "<svg width=100 height=100><clipPath id=c transform='translate(10 0)'><rect width=10 height=10 /><use href=#r x=5 /></clipPath>" +
            "<rect id=r y=20 width=5 height=5 fill=lime />" +
            "<clipPath id=t><text y=50>T</text></clipPath><clipPath id=e><line x2=9 /></clipPath>" +
            "<rect width=50 height=50 fill=red clip-path=url(#c) /><rect width=50 height=50 fill=blue clip-path=url(#t) /><rect width=9 height=9 fill=#ff0 clip-path=url(#e) /></svg>");

        var content = Content(document);
        var red = content.IndexOf("1 0 0 rg", StringComparison.Ordinal);
        var clip = content.LastIndexOf("W n", red, StringComparison.Ordinal);
        Assert.True(clip > 0);
        Assert.Equal(2, Count(content[content.LastIndexOf("q\n", clip, StringComparison.Ordinal)..clip], "h\n")); // Both shapes, one clip.
        Assert.Contains("0 0 1 rg", content, StringComparison.Ordinal);
        Assert.DoesNotContain("1 1 0 rg", content, StringComparison.Ordinal); // A clip of a line has no area: nothing is drawn.
        var mask = Assert.Single(Masks(document));
        Assert.Contains("1 g", mask, StringComparison.Ordinal);
        Assert.DoesNotContain("7 Tr", content, StringComparison.Ordinal);
        Assert.Contains("0 Tr", mask, StringComparison.Ordinal);
    }

    [Fact]
    public void AMask_IsASoftMask_OfTheLuminosityOfItsContent()
    {
        using var document = Converted(
            "<svg width=100 height=100><mask id=m><rect width=50 height=50 fill=white /><circle r=5 fill=#808080 /></mask>" +
            "<g mask=url(#m)><rect width=80 height=80 fill=navy /></g></svg>");

        var content = Content(document);
        Assert.True(content.IndexOf(" gs\n", StringComparison.Ordinal) < content.IndexOf("0 0 0.50196", StringComparison.Ordinal));
        var mask = Assert.Single(Masks(document));
        Assert.Contains("1 1 1 rg", mask, StringComparison.Ordinal);
        Assert.Contains("0.50196", mask, StringComparison.Ordinal);
    }

    [Fact]
    public void SpreadMethods_CopyTheStopsOverTheShape_ReflectFlippingEveryOtherCopy()
    {
        using var document = Converted(
            "<svg width=100 height=100><linearGradient id=g x1=.25 x2=.5 spreadMethod=reflect><stop stop-color=red /><stop offset=1 stop-color=blue /></linearGradient>" +
            "<rect width=40 height=10 fill='url(#g)' /></svg>");

        var shading = Shading(document, "Sh1");
        Assert.Equal("-1 3", Numbers(document, shading["Domain"]));
        Assert.Equal("0 0 1 0", Numbers(document, shading["Coords"]));
        var function = (PdfDictionary)document.Resolve(shading["Function"]!);
        Assert.Equal("-1 3", Numbers(document, function["Domain"]));
        Assert.Equal("0 1 2", Numbers(document, function["Bounds"]));
        Assert.Equal("1 0 0 1 1 0 0 1", Numbers(document, function["Encode"]));
    }

    [Fact]
    public void StopOpacities_AreAGreyShadingOfTheSameGeometry_InASoftMask()
    {
        using var document = Converted(
            "<svg width=100 height=100><linearGradient id=g><stop stop-color=red /><stop offset=1 stop-color=red stop-opacity=.25 /></linearGradient>" +
            "<rect width=40 height=10 fill='url(#g)' /></svg>");

        Assert.Contains("/Sh1 sh", Assert.Single(Masks(document)), StringComparison.Ordinal);
        var tree = (PdfDictionary)document.Resolve(document.Catalog["Pages"]!);
        var page = (PdfDictionary)document.Resolve(((PdfArray)document.Resolve(tree["Kids"]!))[0]);
        var state = ((PdfDictionary)document.Resolve(((PdfDictionary)document.Resolve(page["Resources"]!))["ExtGState"]!)).Select(e => (PdfDictionary)document.Resolve(e.Value)).Single();
        var group = (PdfStream)document.Resolve(((PdfDictionary)document.Resolve(state["SMask"]!))["G"]!);
        var shadings = (PdfDictionary)document.Resolve(((PdfDictionary)document.Resolve(group.Dictionary["Resources"]!))["Shading"]!);
        var grey = (PdfDictionary)document.Resolve(shadings["Sh1"]!);
        Assert.Equal("DeviceGray", ((PdfName)grey["ColorSpace"]!).Value);
        var function = (PdfDictionary)document.Resolve(grey["Function"]!);
        Assert.Equal("1", Numbers(document, function["C0"]));
        Assert.Equal("0.25", Numbers(document, function["C1"]));
    }

    [Fact]
    public void PositionLists_PlaceEachCharacter_AnOuterListReachingIntoItsTspans()
    {
        using var document = Converted(
            "<svg width=300 height=100><text x='10 30 50' y=20 dy='0 4' font-size=20>abcd</text>" +
            "<text x='10 40 70' y=80>e<tspan fill=red>fg</tspan></text></svg>");

        var glyphs = document.Pages[0].GetText().Glyphs;
        var g = (string text) => glyphs.First(glyph => glyph.Text == text).Bounds;
        Assert.Equal(15, g("b").Left - g("a").Left, 1); // 20 pixels: 15 points.
        Assert.Equal(15, g("c").Left - g("b").Left, 1);
        Assert.Equal(3, g("a").Bottom - g("b").Bottom, 1); // dy 4 on b only: the rest stays on its line.
        Assert.Equal(g("b").Bottom, g("c").Bottom, 1);
        Assert.True(g("d").Left >= g("c").Right - 0.1);
        Assert.Equal(45, g("g").Left - g("e").Left, 1);
    }

    [Fact]
    public void TextPath_SetsEachGlyphOnThePath_TurnedAlongIt_FromItsStartOffset()
    {
        using var document = Converted(
            "<svg width=300 height=300><path id=p d='M50 10 V250' /><path id=s d='M0 280 h30' />" +
            "<text font-size=20><textPath href=#p startOffset=10%>abc</textPath></text>" +
            "<text><textPath href=#s>WWWWWWWWWW</textPath></text></svg>");

        var content = Content(document);
        Assert.Contains("0 1 1 0 ", content, StringComparison.Ordinal); // Turned a quarter, clockwise as y goes down.
        var glyphs = document.Pages[0].GetText().Glyphs;
        var (a, c) = (glyphs.First(g => g.Text == "a").Bounds, glyphs.First(g => g.Text == "c").Bounds);
        Assert.True(a.Top > c.Top); // Down the page, along the path.
        Assert.Equal(a.Left, c.Left, 1);
        Assert.InRange(glyphs.Count(g => g.Text == "W"), 1, 3); // Glyphs past the path's end are left out.
    }

    [Fact]
    public void ABoldTheFontLacks_IsDrawnTwice_AndReadOnce()
    {
        var fonts = Directory.CreateDirectory(Path.Combine(_directory, "fonts")).FullName;
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Fonts", "test-glyf.ttf"), Path.Combine(fonts, "f.ttf"));
        using var document = Converted(
            "<style>@font-face { font-family: F; src: url(fonts/f.ttf) }</style>" +
            "<svg width=300 height=100><text x=10 y=50 font-family=F font-weight=bold font-size=20>Hello</text></svg>",
            new HtmlConversionOptions { BaseDirectory = _directory });

        Assert.Equal(2, Count(Content(document), "Tj"));
        Assert.Equal(1, Count(document.ExtractText(), "Hello"));
    }

    [Fact]
    public void AMaskRegion_ClipsWhatItMasks_AndAnEmptyOneHidesIt()
    {
        using var document = Converted(
            "<svg width=100 height=100><mask id=m x=0 y=0 width=.5 height=1><rect width=100 height=100 fill=white /></mask>" +
            "<mask id=e width=0><rect width=100 height=100 fill=white /></mask>" +
            "<rect x=20 width=40 height=40 fill=navy mask=url(#m) /><rect width=9 height=9 fill=#ff0 mask=url(#e) /></svg>");

        var content = Content(document);
        var navy = content.IndexOf("0 0 0.50196", StringComparison.Ordinal);
        var clip = content.LastIndexOf("W n", navy, StringComparison.Ordinal);
        Assert.True(clip > 0 && clip < content.LastIndexOf(" gs\n", navy, StringComparison.Ordinal));
        Assert.DoesNotContain("1 1 0 rg", content, StringComparison.Ordinal);
    }

    [Fact]
    public void ADropShadow_IsTheShapeAgain_MovedAndFilledWithItsFlood_UnderIt_AndOtherFiltersChangeNothing()
    {
        using var document = Converted(
            "<svg width=100 height=100><filter id=f><feDropShadow dx=4 dy=4 stdDeviation=2 flood-color=lime flood-opacity=.5 /></filter>" +
            "<filter id=b><feGaussianBlur stdDeviation=3 /></filter>" +
            "<rect width=20 height=20 fill=blue filter=url(#f) /><rect y=50 width=9 height=9 fill=red filter=url(#b) /></svg>");

        var content = Content(document);
        Assert.True(content.IndexOf("0 1 0 rg", StringComparison.Ordinal) is > 0 and var lime && lime < content.IndexOf("0 0 1 rg", StringComparison.Ordinal));
        var mask = Assert.Single(Masks(document));
        Assert.Contains(" 45 796.8898 cm", mask, StringComparison.Ordinal); // Moved 4 pixels right and down: 3 points.
        Assert.Contains("1 0 0 rg", content, StringComparison.Ordinal);
    }

    [Fact]
    public void Rotate_TurnsEachGlyph_ItsLastNumberGoingOn()
    {
        using var document = Converted("<svg width=300 height=100><text x=10 y=50 rotate='0 90'>abc</text><text x=10 y=80 rotate=90>d</text></svg>");

        var content = Content(document);
        Assert.Equal(3, Count(content, "0 1 1 0 ")); // b and c, then d: a quarter turn, clockwise as y goes down.
        Assert.Equal(1, Count(content, "1 0 0 -1 "));
    }

    [Theory]
    [InlineData("spacing")]
    [InlineData("spacingAndGlyphs")]
    public void TextLength_FitsTheText_SpacedOrStretched(string adjust)
    {
        using var document = Converted($"<svg width=300 height=100><text x=10 y=50 font-size=20 textLength=200 lengthAdjust={adjust}>abc</text></svg>");

        var glyphs = document.Pages[0].GetText().Glyphs;
        var (a, c) = (glyphs.First(g => g.Text == "a").Bounds, glyphs.First(g => g.Text == "c").Bounds);
        Assert.Equal(150, c.Right - a.Left, 0); // 200 pixels: 150 points.
        Assert.Equal(adjust == "spacing", Count(Content(document), " Tj") == 3);
    }

    [Fact]
    public void AnOpacityOverASyntheticBold_IsASoftMask_SoThatItsOverlapIsNotDarker()
    {
        var fonts = Directory.CreateDirectory(Path.Combine(_directory, "fonts")).FullName;
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Fonts", "test-glyf.ttf"), Path.Combine(fonts, "f.ttf"));
        using var document = Converted(
            "<style>@font-face { font-family: F; src: url(fonts/f.ttf) }</style>" +
            "<svg width=300 height=100><text x=10 y=50 font-family=F font-weight=bold fill-opacity=.5>Hello</text></svg>",
            new HtmlConversionOptions { BaseDirectory = _directory });

        Assert.Contains("0.5 g", Assert.Single(Masks(document)), StringComparison.Ordinal);
        Assert.Equal(2, Count(Content(document), "Tj"));
    }

    [Fact]
    public void AShadow_IsWhatTheElementPaints_ItsStrokeToo_AndAMergedBlurOfSourceAlphaIsOne()
    {
        using var document = Converted(
            "<svg width=100 height=100><filter id=d><feDropShadow stdDeviation=0 /></filter>" +
            "<filter id=c><feGaussianBlur in=SourceAlpha stdDeviation=0 /><feOffset dx=4 dy=4 /><feMerge><feMergeNode /><feMergeNode in=SourceGraphic /></feMerge></filter>" +
            "<filter id=b><feGaussianBlur stdDeviation=3 /></filter>" +
            "<rect width=20 height=20 fill=none stroke=blue filter=url(#d) /><rect y=40 width=9 height=9 fill=lime filter=url(#c) />" +
            "<rect y=70 width=9 height=9 fill=red filter=url(#b) /></svg>");

        var masks = Masks(document);
        Assert.Equal(2, masks.Count);
        var stroke = Assert.Single(masks, mask => mask.Contains("\nS\n", StringComparison.Ordinal));
        Assert.Contains("1 G", stroke, StringComparison.Ordinal);
        Assert.DoesNotContain("\nf\n", stroke, StringComparison.Ordinal); // No fill: no shadow of its area.
        Assert.True(Content(document).IndexOf("0 0 0 rg", StringComparison.Ordinal) is > 0 and var black
            && black < Content(document).IndexOf("0 1 0 rg", StringComparison.Ordinal)); // The merged shadow, black, under the lime square.
        Assert.Equal(9, Count(Content(document), "1 0 0 rg")); // A blur of the element: eight faint copies around it, then it.
    }

    [Theory]
    [InlineData("10")]
    [InlineData(".5em")]
    public void LetterSpacing_SpacesTheGlyphs_ThroughTc(string spacing)
    {
        using var plain = Converted("<svg width=300 height=100><text x=10 y=50 font-size=20>abc</text></svg>");
        using var spaced = Converted($"<svg width=300 height=100><text x=10 y=50 font-size=20 letter-spacing={spacing}>abc</text></svg>");

        double Span(PdfDocument document)
        {
            var glyphs = document.Pages[0].GetText().Glyphs;
            return glyphs.First(g => g.Text == "c").Bounds.Left - glyphs.First(g => g.Text == "a").Bounds.Left;
        }

        Assert.Equal(Span(plain) + 15, Span(spaced), 6); // Two gaps of 10 pixels: 15 points.
        Assert.Contains("0 Tc\nET", Content(spaced), StringComparison.Ordinal);
        Assert.DoesNotContain(" Tc", Content(plain), StringComparison.Ordinal);
    }

    // A 2 by 1 pixel PNG.
    private const string TinyPng = "iVBORw0KGgoAAAANSUhEUgAAAAIAAAABCAIAAAB7QOjdAAAADUlEQVR4nGP4zwAE/wEHAAH/4iOeWQAAAABJRU5ErkJggg==";

    [Fact]
    public void AnImage_IsDrawnInItsBox_KeepingItsProportions()
    {
        using var document = Converted("<style>@page{margin:0}body{margin:0}</style>" +
            $"<svg width='300' height='150' viewBox='0 0 300 150'><image x='10' y='20' width='100' height='100' href='data:image/png;base64,{TinyPng}'/>" +
            $"<image x='150' y='0' xlink:href='data:image/png;base64,{TinyPng}' preserveAspectRatio='none' width='80' height='40'/></svg>");
        var images = document.Pages[0].GetImages();
        Assert.Equal(2, images.Count);
        // 100 by 50 pixels (meet), centred in its 100 by 100 box: 75 by 37.5 points, from y 20 + 25.
        var meet = images[0].Bounds;
        Assert.Equal(7.5, meet.Left, 2);
        Assert.Equal(75, meet.Width, 2);
        Assert.Equal(37.5, meet.Height, 2);
        Assert.Equal(document.Pages[0].MediaBox.Top - ((20 + 25) * 0.75), meet.Top, 2);
        Assert.Equal((60, 30), (Math.Round(images[1].Bounds.Width, 2), Math.Round(images[1].Bounds.Height, 2)));
    }

    [Fact]
    public void StyleSheets_ReachInsideTheDrawing_OverPresentationAttributes()
    {
        using var document = Converted("<style>svg .page { fill: #0000ff }</style>" +
            "<svg width='100' height='100'><style>.own { fill: red } rect.own { stroke: lime }</style>" +
            "<rect class='own' width='10' height='10' fill='black'/><rect class='page' x='20' width='10' height='10' style='stroke: black'/></svg>");
        var content = Content(document);
        Assert.Contains("1 0 0 rg", content, StringComparison.Ordinal);
        Assert.Contains("0 0 1 rg", content, StringComparison.Ordinal);
        Assert.Contains("0 1 0 RG", content, StringComparison.Ordinal);
        Assert.DoesNotContain("0 0 0 rg", content, StringComparison.Ordinal);
    }

    [Fact]
    public void MixBlendMode_PaintsThroughABlendMode()
    {
        using var document = Converted("<svg width='100' height='100'><rect width='50' height='50' fill='red'/>" +
            "<circle cx='50' cy='50' r='30' fill='blue' style='mix-blend-mode: multiply'/></svg>");
        var page = (PdfDictionary)document.GetObject(new PdfReference(document.PageObjectNumbers()[0], 0))!;
        var states = (PdfDictionary)document.Resolve(((PdfDictionary)document.Resolve(page["Resources"])!)["ExtGState"])!;
        Assert.Contains(states, entry => document.Resolve(entry.Value) is PdfDictionary state && state["BM"] is PdfName { Value: "Multiply" });
    }

    [Fact]
    public void WordSpacing_WidensTheSpaces()
    {
        static double Second(PdfDocument document) => document.Pages[0].Search("deux")[0].Rectangles[0].Left;
        using var plain = Converted("<svg width='300' height='50'><text x='0' y='30' font-family='Helvetica'>un deux</text></svg>");
        using var spaced = Converted("<svg width='300' height='50'><text x='0' y='30' font-family='Helvetica' word-spacing='20'>un deux</text></svg>");
        Assert.Equal(Second(plain) + 15, Second(spaced), 1); // 20 pixels, 15 points.
    }
}
