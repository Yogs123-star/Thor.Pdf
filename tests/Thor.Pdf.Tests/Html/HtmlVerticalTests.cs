// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Thor.Pdf.Document;
using Thor.Pdf.Drawing;
using Thor.Pdf.Html;
using Thor.Pdf.Model;
using Thor.Pdf.Text;

namespace Thor.Pdf.Tests.Html;

/// <summary>Vertical writing modes in converted HTML, and upright glyphs drawn through Identity-V fonts.</summary>
public sealed class HtmlVerticalTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("thorpdf-vertical-").FullName;

    public HtmlVerticalTests()
    {
        foreach (var name in (string[])["test-glyf.ttf", "test-vertical.ttf"])
        {
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Fonts", name), Path.Combine(_directory, name));
        }
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private PdfDocument Converted(string html)
    {
        using var document = HtmlConverter.Convert(html, new HtmlConversionOptions { FontDirectories = [_directory] });
        using var output = new MemoryStream();
        document.Save(output);
        return PdfDocument.Open(output.ToArray());
    }

    private static List<PdfTextGlyph> Glyphs(PdfDocument document) =>
        [.. document.Pages[0].GetText().Glyphs.Where(glyph => !glyph.IsWhitespace)];

    private static IEnumerable<PdfDictionary> Fonts(PdfDocument document)
    {
        var tree = (PdfDictionary)document.Resolve(document.Catalog["Pages"]!);
        var page = (PdfDictionary)document.Resolve(((PdfArray)document.Resolve(tree["Kids"]!))[0]);
        var resources = (PdfDictionary)document.Resolve(page["Resources"]!);
        var fonts = (PdfDictionary)document.Resolve(resources["Font"]!);
        return fonts.Select(font => (PdfDictionary)document.Resolve(font.Value));
    }

    [Theory]
    [InlineData("vertical-rl")]
    [InlineData("tb-rl")]
    public void VerticalRl_RunsTheTextDown_ItsLinesFromRightToLeft(string mode)
    {
        using var document = Converted($"<div style='writing-mode: {mode}; height: 30pt; font: 10pt monospace'>abc def</div>");

        var glyphs = Glyphs(document);
        Assert.Equal("abcdef", string.Concat(glyphs.Select(glyph => glyph.Text)));
        var (a, c, d) = (glyphs[0].Bounds, glyphs[2].Bounds, glyphs[3].Bounds);
        Assert.Equal(a.Left, c.Left, 3); // One column…
        Assert.True(c.Top < a.Top - 10); // …going down.
        Assert.True(d.Right < a.Left); // The second line on the left of the first.
    }

    [Fact]
    public void VerticalLr_PutsTheSecondLine_RightOfTheFirst()
    {
        using var document = Converted("<div style='writing-mode: vertical-lr; height: 30pt; font: 10pt monospace'>abc def</div>");

        var glyphs = Glyphs(document).ToDictionary(glyph => glyph.Text, glyph => glyph.Bounds);
        Assert.True(glyphs["d"].Left > glyphs["a"].Right, $"{glyphs["d"]} {glyphs["a"]}");
        Assert.True(glyphs["c"].Top < glyphs["a"].Top - 10);
    }

    [Fact]
    public void SidewaysLr_RunsTheTextUp()
    {
        using var document = Converted("<div style='writing-mode: sideways-lr; height: 60pt; font: 10pt monospace'>abc</div>");

        var glyphs = Glyphs(document);
        Assert.True(glyphs[2].Bounds.Bottom > glyphs[0].Bounds.Top);
    }

    [Fact]
    public void AVerticalBox_IsAsHighAsItsLine_AndAsWideAsItsLines_PushingWhatFollowsDown()
    {
        using var document = Converted("<div style='writing-mode: vertical-rl; font: 10pt monospace; line-height: 12pt; background: red'>abcd</div><p style='font: 10pt monospace; margin: 0'>x</p>");

        var glyphs = Glyphs(document);
        var (a, x) = (glyphs[0].Bounds, glyphs[^1].Bounds);
        Assert.True(x.Top < glyphs[3].Bounds.Bottom); // Below the four characters, 24pt of monospace.
        Assert.True(x.Top > glyphs[3].Bounds.Bottom - 12);
        Assert.InRange(a.Left, 36 + 6, 36 + 6 + 12); // The box's width is its one line's 12pt.
    }

    [Fact]
    public void MixedOrientation_DrawsCjkUpright_ThroughAnIdentityVFont_WithItsVmtxAdvances()
    {
        using var document = Converted("<p style='writing-mode: vertical-rl; height: 100pt; font: 10pt ThorTestVertical'>a中中b</p>");

        Assert.Equal("a中中b", string.Concat(Glyphs(document).Select(glyph => glyph.Text)));
        var fonts = Fonts(document).ToList();
        var vertical = Assert.Single(fonts, font => font["Encoding"] is PdfName { Value: "Identity-V" });
        Assert.Single(fonts, font => font["Encoding"] is PdfName { Value: "Identity-H" });
        var descendant = (PdfDictionary)document.Resolve(((PdfArray)vertical["DescendantFonts"]!)[0])!;
        var metrics = (PdfArray)document.Resolve(descendant["W2"]!)!;
        Assert.Equal(-900, ((PdfNumber)((PdfArray)metrics[1])[0]).Value); // 中's vmtx height.

        // The two upright characters, one under the other 9pt apart, centred on the line.
        var cjk = Glyphs(document).Where(glyph => glyph.Text == "中").Select(glyph => glyph.Bounds).ToList();
        Assert.Equal(9, cjk[0].Top - cjk[1].Top, 2);
        Assert.Equal(cjk[0].Left, cjk[1].Left, 3);
    }

    [Fact]
    public void UprightOrientation_SetsLatinUpright_AndSidewaysSetsCjkSideways()
    {
        using var upright = Converted("<p style='writing-mode: vertical-rl; text-orientation: upright; font: 10pt ThorTestGlyf'>ab</p>");
        using var sideways = Converted("<p style='writing-mode: vertical-rl; text-orientation: sideways; font: 10pt ThorTestGlyf'>中</p>");

        Assert.Contains(Fonts(upright), font => font["Encoding"] is PdfName { Value: "Identity-V" });
        Assert.DoesNotContain(Fonts(sideways), font => font["Encoding"] is PdfName { Value: "Identity-V" });
        var (a, b) = (Glyphs(upright)[0].Bounds, Glyphs(upright)[1].Bounds);
        Assert.Equal(10, a.Top - b.Top, 2); // A font without vmtx advances one em.
    }

    [Theory]
    [InlineData('中', true)]
    [InlineData('あ', true)]
    [InlineData('한', true)]
    [InlineData('Ａ', true)]
    [InlineData('a', false)]
    [InlineData('「', false)]
    [InlineData('ー', false)]
    public void StandsUpright_FollowsTheVerticalOrientationOfUnicode(char c, bool upright) =>
        Assert.Equal(upright, HtmlLayout.StandsUpright(c));

    [Fact]
    public void AnEmbeddedFontWithoutVmtx_AdvancesOneEm_Vertically()
    {
        var font = PdfEmbeddedFont.FromFile(Path.Combine(_directory, "test-vertical.ttf"));

        Assert.Equal(9, font.Vertical.MeasureText("中", 10), 6);
        Assert.Equal(10, PdfEmbeddedFont.FromFile(Path.Combine(_directory, "test-glyf.ttf")).Vertical.MeasureText("中", 10), 6);
    }
}
