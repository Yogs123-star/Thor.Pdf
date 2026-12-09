// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Text;
using Thor.Pdf.Document;
using Thor.Pdf.Html;
using Thor.Pdf.Model;

namespace Thor.Pdf.Tests.Html;

/// <summary>SVG filters drawn exactly (colour matrices, floods, offsets, blends) and vertical SVG text.</summary>
public sealed class SvgEffectTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("thorpdf-svgfx-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static byte[] Bytes(string html, HtmlConversionOptions? options = null)
    {
        using var document = HtmlConverter.Convert(html, options);
        using var output = new MemoryStream();
        document.Save(output, new PdfSaveOptions { ObjectStreams = PdfObjectStreams.Never });
        return output.ToArray();
    }

    private static PdfDocument Converted(string html, HtmlConversionOptions? options = null) => PdfDocument.Open(Bytes(html, options));

    private static string Content(PdfDocument document)
    {
        var tree = (PdfDictionary)document.Resolve(document.Catalog["Pages"]!);
        var page = (PdfDictionary)document.Resolve(((PdfArray)document.Resolve(tree["Kids"]!))[0]);
        var contents = document.Resolve(page["Contents"]!);
        var items = contents is PdfArray array ? array.ToArray() : [contents];
        return string.Concat(items.Select(item => Encoding.ASCII.GetString(((PdfStream)document.Resolve(item)).GetData())));
    }

    private static string Svg(string filter, string shape = "<rect width=20 height=20 fill=red filter=url(#f) />") =>
        $"<svg width=100 height=100><filter id=f>{filter}</filter>{shape}</svg>";

    [Theory]
    [InlineData("sRGB", "0.213 0.213 0.213 rg")]
    [InlineData("linearRGB", "0.4989 0.4989 0.4989 rg")] // 0.213 in linear light.
    public void Saturate_MapsTheFill_InTheColourSpaceItIsAskedIn(string space, string gray)
    {
        using var document = Converted(Svg($"<feColorMatrix type=saturate values=0 color-interpolation-filters={space} />"));

        Assert.Contains(gray, Content(document), StringComparison.Ordinal);
        Assert.DoesNotContain("1 0 0 rg", Content(document), StringComparison.Ordinal);
    }

    [Fact]
    public void AMatrix_SwapsChannels_AndAHueRotateTurnsTheHue()
    {
        using var swapped = Converted(Svg("<feColorMatrix values='0 0 1 0 0  0 1 0 0 0  1 0 0 0 0  0 0 0 1 0' />"));
        using var turned = Converted(Svg("<feColorMatrix type=hueRotate values=180 color-interpolation-filters=sRGB />"));

        Assert.Contains("0 0 1 rg", Content(swapped), StringComparison.Ordinal);
        Assert.Contains("0 0.426 0.426 rg", Content(turned), StringComparison.Ordinal);
    }

    [Fact]
    public void AFloodInTheElement_RecoloursIt_WithTheFloodsOpacity()
    {
        using var document = Converted(Svg("<feFlood flood-color=lime flood-opacity=.5 result=c /><feComposite in=c in2=SourceGraphic operator=in />"));

        var content = Content(document);
        Assert.Contains("0 1 0 rg", content, StringComparison.Ordinal);
        Assert.DoesNotContain("1 0 0 rg", content, StringComparison.Ordinal);
        Assert.Contains(" gs", content, StringComparison.Ordinal); // Its opacity, 0.5.
    }

    [Fact]
    public void AComponentTransfer_MapsEachChannel()
    {
        using var document = Converted(Svg(
            "<feComponentTransfer color-interpolation-filters=sRGB><feFuncR type=linear slope=.5 intercept=.25 /><feFuncG type=table tableValues='0 .5' />" +
            "<feFuncB type=discrete tableValues='1' /></feComponentTransfer>"));

        Assert.Contains("0.75 0 1 rg", Content(document), StringComparison.Ordinal);
    }

    [Fact]
    public void AnOffset_MovesTheElement_AsATranslationWould()
    {
        static string Moves(PdfDocument document) =>
            string.Join('\n', Content(document).Split('\n').Where(line => line.EndsWith(" cm", StringComparison.Ordinal)));

        using var filtered = Converted(Svg("<feOffset dx=4 dy=8 />"));
        using var translated = Converted("<svg width=100 height=100><rect width=20 height=20 fill=red transform='translate(4 8)' /></svg>");

        Assert.Equal(Moves(translated).Split('\n')[^1], Moves(filtered).Split('\n')[^1]);
    }

    [Fact]
    public void ABlendWithTheBackground_IsTheBlendModeOfTheSameName()
    {
        var pdf = Encoding.Latin1.GetString(Bytes(Svg("<feBlend in=SourceGraphic in2=BackgroundImage mode=multiply />")));

        Assert.Contains("/BM /Multiply", pdf, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<feTurbulence baseFrequency=.05 />")]
    [InlineData("<feFlood flood-color=lime />")]
    [InlineData("<feColorMatrix in=SourceAlpha type=saturate values=0 />")]
    [InlineData("<feColorMatrix type=matrix values='1 2 3' />")]
    public void AFilterWithoutAnExactDrawing_LeavesTheElementAsItIs(string filter)
    {
        using var document = Converted(Svg(filter));

        Assert.Contains("1 0 0 rg", Content(document), StringComparison.Ordinal);
    }

    [Fact]
    public void AGradient_HasItsStopsMapped()
    {
        var pdf = Encoding.Latin1.GetString(Bytes(Svg(
            "<feColorMatrix type=saturate values=0 color-interpolation-filters=sRGB />",
            "<linearGradient id=g><stop stop-color=red /><stop offset=1 stop-color=blue /></linearGradient><rect width=20 height=20 fill=url(#g) filter=url(#f) />")));

        Assert.Contains("[0.213 0.213 0.213]", pdf, StringComparison.Ordinal);
        Assert.Contains("[0.072 0.072 0.072]", pdf, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("tb")]
    [InlineData("vertical-rl")]
    public void VerticalText_RunsDown_FromItsPosition_ItsGlyphsTurned(string mode)
    {
        using var document = Converted($"<svg width=100 height=200><text x=50 y=10 font-size=20 writing-mode={mode}>abc</text></svg>");

        var glyphs = document.Pages[0].GetText().Glyphs.ToDictionary(glyph => glyph.Text, glyph => glyph.Bounds);
        Assert.True(glyphs["c"].Top < glyphs["a"].Bottom); // Down the page.
        Assert.Equal(glyphs["a"].Left + glyphs["a"].Right, glyphs["c"].Left + glyphs["c"].Right, 1); // Centred on x.
        Assert.InRange((glyphs["a"].Left + glyphs["a"].Right) / 2, 36 + 6 + 37.5 - 3, 36 + 6 + 37.5 + 3); // x = 50 pixels.
        Assert.Contains("0 1 1 0 ", Content(document), StringComparison.Ordinal); // A quarter turn.
    }

    [Fact]
    public void VerticalText_SetsCjkUpright_InTheFontsVerticalForm()
    {
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Fonts", "test-vertical.ttf"), Path.Combine(_directory, "v.ttf"));
        var pdf = Encoding.Latin1.GetString(Bytes(
            "<svg width=100 height=200><text x=50 y=10 font-size=20 font-family=ThorTestVertical writing-mode=tb>a中中</text></svg>",
            new HtmlConversionOptions { FontDirectories = [_directory] }));

        Assert.Contains("/Identity-V", pdf, StringComparison.Ordinal);
        Assert.Contains("/W2", pdf, StringComparison.Ordinal);
    }
}
