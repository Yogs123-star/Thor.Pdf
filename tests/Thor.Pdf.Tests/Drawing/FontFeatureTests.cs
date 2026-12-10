// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Text;
using Thor.Pdf.Document;
using Thor.Pdf.Drawing;
using Thor.Pdf.Model;

namespace Thor.Pdf.Tests.Drawing;

/// <summary>
/// Standard ligatures and pair kerning of embedded fonts (Fixtures/Fonts/test-features.ttf and test-kern-table.ttf,
/// made by Fixtures/src/fonts.py): measured, drawn, and read back as the characters they stand for.
/// </summary>
public sealed class FontFeatureTests
{
    private static readonly PdfEmbeddedFont Features = PdfEmbeddedFont.FromFile(FixturePath("test-features.ttf"));
    private static readonly PdfEmbeddedFont Plain = PdfEmbeddedFont.FromFile(FixturePath("test-glyf.ttf"));

    private static string FixturePath(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "Fonts", name);

    // The fixtures' advance widths: 300 + (code × 37) mod 500.
    private static int Width(char c) => 300 + (c * 37 % 500);

    private static (PdfDocument Document, string Content) Drawn(Action<PdfCanvas> draw)
    {
        using var document = PdfDocument.Create();
        document.AddBlankPage(400, 300);
        using (var canvas = document.DrawOnPage(0))
        {
            draw(canvas);
        }

        using var output = new MemoryStream();
        document.Save(output);
        var reread = PdfDocument.Open(output.ToArray());
        var page = (PdfDictionary)reread.GetObject(new PdfReference(reread.PageObjectNumbers()[0], 0))!;
        var contents = reread.Resolve(page["Contents"]);
        var streams = contents is PdfArray parts ? parts.Select(reread.Resolve).Cast<PdfStream>() : [(PdfStream)contents!];
        return (reread, string.Concat(streams.Select(stream => Encoding.ASCII.GetString(stream.GetData()))));
    }

    [Fact]
    public void AStandardLigature_IsDrawnAsOneGlyph_AndReadAsItsCharacters()
    {
        Assert.Equal(520 + Width('t'), Features.MeasureText("fit", 1000), 6);
        Assert.Equal(Width('f') + Width('i') + Width('t'), Plain.MeasureText("fit", 1000), 6);

        var (document, content) = Drawn(canvas => canvas.DrawText("fit fi", Features, 12, 10, 100));
        using (document)
        {
            Assert.Equal("fit fi", document.Pages[0].ExtractText().Trim());
            Assert.Single(document.Pages[0].Search("fit"));
            Assert.Contains(" Tj", content, StringComparison.Ordinal); // No kerning pair: plain Tj.
        }
    }

    [Theory]
    [InlineData("AV", -80)] // A single pair (GPOS format 1).
    [InlineData("To", -60)] // A class pair (GPOS format 2).
    [InlineData("Wa", -60)]
    [InlineData("VA", 0)]
    public void KerningPairs_AreMeasured_AndDrawnWithTJ(string pair, int kerning)
    {
        Assert.Equal(Width(pair[0]) + Width(pair[1]) + kerning, Features.MeasureText(pair, 1000), 6);
        var (document, content) = Drawn(canvas => canvas.DrawText(pair, Features, 10, 10, 100));
        using (document)
        {
            Assert.Equal(pair, document.Pages[0].ExtractText().Trim());
            Assert.Contains(kerning == 0 ? "> Tj" : $"> {-kerning} <", content, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ALegacyKernTable_IsReadWhenThereIsNoGpos()
    {
        var font = PdfEmbeddedFont.FromFile(FixturePath("test-kern-table.ttf"));
        Assert.Equal(Width('A') + Width('V') - 80, font.MeasureText("AV", 1000), 6);
    }

    [Fact]
    public void AJustifiedParagraph_KeepsItsKerning_AndWidensItsSpaces()
    {
        var text = string.Join(' ', Enumerable.Repeat("AVA fit", 12));
        var (document, content) = Drawn(canvas => canvas.DrawParagraph(text, Features, 10, 10, 280, 300, PdfTextAlignment.Justify));
        using (document)
        {
            Assert.Contains("] TJ", content, StringComparison.Ordinal);
            Assert.Contains("> 80 <", content, StringComparison.Ordinal);
            Assert.Equal(text, string.Join(' ', document.Pages[0].ExtractText().Split((char[])[' ', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries)));
        }
    }

    [Fact]
    public void WithoutFeatures_AsForVerticalText_EachCharacterKeepsItsGlyph()
    {
        Assert.Single(Features.Shape("fi", features: true));
        Assert.Equal(2, Features.Shape("fi", features: false).Count);
        Assert.All(Features.Shape("AV", features: false), glyph => Assert.Equal(0, glyph.Kern));
    }
}
