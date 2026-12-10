// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Thor.Pdf.Document;
using Thor.Pdf.Drawing;
using Thor.Pdf.Geometry;
using Thor.Pdf.Model;

namespace Thor.Pdf.Tests.Redaction;

/// <summary>A baseline JPEG under part of an area loses only the pixels covered; the rest stays, stored again with Flate.</summary>
public sealed class JpegRedactionTests
{
    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "Images", name);

    private static PdfDocument Reread(PdfDocument document)
    {
        using var output = new MemoryStream();
        document.Save(output);
        return PdfDocument.Open(output.ToArray());
    }

    [Theory]
    [InlineData("pil-rgb-baseline.jpg", 3)]
    [InlineData("pil-gray.jpg", 1)]
    public void ABaselineJpeg_IsCut_NotDropped(string name, int components)
    {
        using var document = PdfDocument.Create();
        document.AddBlankPage(595, 842);
        using (var canvas = document.DrawOnPage(0))
        {
            canvas.DrawImage(PdfImage.FromFile(Fixture(name)), 100, 400, 64, 48); // One point per pixel.
        }

        using var saved = Reread(document);
        saved.Redact(0, [new PdfRectangle(100, 424, 164, 448)]); // The top half.
        using var reread = Reread(saved);

        var image = Assert.Single(reread.Pages[0].GetImages());
        Assert.Equal("FlateDecode", image.Filter);
        var samples = image.GetSamples();
        var row = 64 * components;
        Assert.All(samples[..(24 * row)], b => Assert.Equal(0, b));
        Assert.Contains(samples[(24 * row)..], b => b != 0);
    }

    [Fact]
    public void AProgressiveJpeg_UnderAnArea_StillGoesWhole()
    {
        using var document = PdfDocument.Create();
        document.AddBlankPage(595, 842);
        using (var canvas = document.DrawOnPage(0))
        {
            canvas.DrawImage(PdfImage.FromFile(Fixture("pil-rgb-progressive.jpg")), 100, 400, 64, 48);
        }

        using var saved = Reread(document);
        saved.Redact(0, [new PdfRectangle(100, 424, 164, 448)]);
        using var reread = Reread(saved);
        Assert.Empty(reread.Pages[0].GetImages());
    }
}
