// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using Thor.Pdf.Document;
using Thor.Pdf.Drawing;
using Thor.Pdf.Model;

namespace Thor.Pdf.Tests.Drawing;

/// <summary>Gradients, soft masks and letter spacing drawn with the public canvas.</summary>
public sealed class GradientTests
{
    private static readonly PdfGradientStop[] RedToBlue = [new(0, PdfColor.Rgb(1, 0, 0)), new(1, PdfColor.Rgb(0, 0, 1))];

    private static PdfDocument Drawn(Action<PdfCanvas> draw, PdfDocument? document = null)
    {
        using var created = document ?? PdfDocument.Create();
        created.AddBlankPage(400, 400);
        using (var canvas = created.DrawOnPage(0))
        {
            draw(canvas);
        }

        using var output = new MemoryStream();
        created.Save(output);
        return PdfDocument.Open(output.ToArray());
    }

    private static PdfDictionary Page(PdfDocument document)
    {
        var tree = (PdfDictionary)document.Resolve(document.Catalog["Pages"]!);
        return (PdfDictionary)document.Resolve(((PdfArray)document.Resolve(tree["Kids"]!))[0]);
    }

    private static PdfDictionary Resources(PdfDocument document) => (PdfDictionary)document.Resolve(Page(document)["Resources"]!);

    private static PdfDictionary Only(PdfDocument document, string category)
    {
        var entries = (PdfDictionary)document.Resolve(Resources(document)[category]!);
        return (PdfDictionary)document.Resolve(Assert.Single(entries).Value);
    }

    private static string Numbers(PdfDocument document, PdfObject? array) =>
        string.Join(' ', ((PdfArray)document.Resolve(array!)).Select(item => ((PdfNumber)document.Resolve(item)).Value.ToString(CultureInfo.InvariantCulture)));

    private static string Content(PdfDocument document)
    {
        var contents = document.Resolve(Page(document)["Contents"]!);
        var items = contents is PdfArray array ? array.ToArray() : [contents];
        return string.Concat(items.Select(item => System.Text.Encoding.ASCII.GetString(((PdfStream)document.Resolve(item)).GetData())));
    }

    [Fact]
    public void ALinearGradient_IsAnAxialShading_PaintedInsideTheClip()
    {
        using var reread = Drawn(canvas => canvas.SaveState().Rectangle(10, 10, 100, 50).Clip()
            .PaintLinearGradient(10, 0, 110, 0, RedToBlue).RestoreState());

        var shading = Only(reread, "Shading");
        Assert.Equal(2, ((PdfNumber)shading["ShadingType"]!).Value);
        Assert.Equal("DeviceRGB", ((PdfName)shading["ColorSpace"]!).Value);
        Assert.Equal("10 0 110 0", Numbers(reread, shading["Coords"]));
        var function = (PdfDictionary)reread.Resolve(shading["Function"]!);
        Assert.Equal("1 0 0", Numbers(reread, function["C0"]));
        Assert.Equal("0 0 1", Numbers(reread, function["C1"]));
        Assert.Contains("W n\n/Sh1 sh\nQ", Content(reread), StringComparison.Ordinal);
    }

    [Fact]
    public void ARadialGradient_OfThreeStops_StitchesTwoFunctions_FromOffset0To1()
    {
        using var reread = Drawn(canvas => canvas.PaintRadialGradient(50, 50, 0, 50, 50, 40,
            [new(0.25, PdfColor.Gray(1)), new(0.5, PdfColor.Gray(0.5)), new(0.75, PdfColor.Gray(0))]));

        var shading = Only(reread, "Shading");
        Assert.Equal(3, ((PdfNumber)shading["ShadingType"]!).Value);
        Assert.Equal("DeviceGray", ((PdfName)shading["ColorSpace"]!).Value);
        Assert.Equal("50 50 0 50 50 40", Numbers(reread, shading["Coords"]));
        var function = (PdfDictionary)reread.Resolve(shading["Function"]!);
        Assert.Equal(3, ((PdfNumber)function["FunctionType"]!).Value);
        Assert.Equal("0.25 0.5 0.75", Numbers(reread, function["Bounds"])); // Padded with the end colours to 0 and 1.
    }

    [Fact]
    public void Stops_AreChecked()
    {
        using var document = PdfDocument.Create();
        document.AddBlankPage(100, 100);
        using var canvas = document.DrawOnPage(0);

        Assert.Throws<ArgumentException>(() => canvas.PaintLinearGradient(0, 0, 1, 0, [new(0, PdfColor.Gray(0))]));
        Assert.Throws<ArgumentException>(() => canvas.PaintLinearGradient(0, 0, 1, 0, [new(0, PdfColor.Gray(0)), new(1, PdfColor.Rgb(1, 0, 0))]));
        Assert.Throws<ArgumentOutOfRangeException>(() => canvas.PaintLinearGradient(0, 0, 1, 0, [new(0.5, PdfColor.Gray(0)), new(0.2, PdfColor.Gray(1))]));
        Assert.Throws<ArgumentOutOfRangeException>(() => canvas.PaintRadialGradient(0, 0, -1, 0, 0, 1, RedToBlue));
        Assert.Throws<InvalidOperationException>(() => canvas.MoveTo(0, 0).PaintLinearGradient(0, 0, 1, 0, RedToBlue));
    }

    [Fact]
    public void ACmykGradient_IsRefused_UnderPdfA()
    {
        using var document = PdfDocument.Create(PdfConformance.PdfA2b);
        document.AddBlankPage(100, 100);
        using var canvas = document.DrawOnPage(0);

        Assert.Throws<ArgumentException>(() => canvas.PaintLinearGradient(0, 0, 1, 0,
            [new(0, PdfColor.Cmyk(0, 0, 0, 0)), new(1, PdfColor.Cmyk(0, 0, 0, 1))]));
    }

    [Fact]
    public void ASoftMask_IsTheLuminosityOfAGroup_DrawnByItsCallback()
    {
        using var reread = Drawn(canvas => canvas.SaveState()
            .SetSoftMask(0, 0, 100, 100, mask => mask.PaintLinearGradient(0, 0, 100, 0, [new(0, PdfColor.Gray(1)), new(1, PdfColor.Gray(0))]))
            .SetFillColor(PdfColor.Rgb(1, 0, 0)).Rectangle(0, 0, 100, 100).Fill().RestoreState());

        var state = Only(reread, "ExtGState");
        var mask = (PdfDictionary)reread.Resolve(state["SMask"]!);
        Assert.Equal("Luminosity", ((PdfName)mask["S"]!).Value);
        var group = (PdfStream)reread.Resolve(mask["G"]!);
        Assert.Equal("0 0 100 100", Numbers(reread, group.Dictionary["BBox"]));
        Assert.Contains("sh", System.Text.Encoding.ASCII.GetString(group.GetData()), StringComparison.Ordinal);
        Assert.Throws<ArgumentNullException>(() => Drawn(canvas => canvas.SetSoftMask(0, 0, 1, 1, null!)));
    }

    [Fact]
    public void LetterSpacing_OfARun_IsItsTc_AndWidensItsWords()
    {
        // Courier at size 10: 6 a character, 8 with 2 of spacing; "aa bb" with spacing is 8 + 8 + 6 + 8 + 8 = 38 > 30.
        using var reread = Drawn(canvas => canvas.DrawParagraph(
            [new("aa ", PdfStandardFont.Courier, 10) { LetterSpacing = 2 }, new("bb", PdfStandardFont.Courier, 10) { LetterSpacing = 2 }], 20, 300, 30));

        Assert.Equal("aa\nbb", reread.Pages[0].ExtractText());
        var glyphs = reread.Pages[0].GetText().Glyphs;
        Assert.Equal(8, glyphs[1].Bounds.Left - glyphs[0].Bounds.Left, 6);
        Assert.Contains("2 Tc\n", Content(reread), StringComparison.Ordinal);
    }
}
