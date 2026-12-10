// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using System.Text;
using Thor.Pdf.Document;
using Thor.Pdf.Drawing;
using Thor.Pdf.Geometry;
using Thor.Pdf.Model;
using Thor.Pdf.Tests.TestSupport;

namespace Thor.Pdf.Tests.Drawing;

/// <summary>Blank pages are added and drawn on, and the drawing is saved as content streams the reader reads back.</summary>
public sealed class DrawingTests
{
    private static PdfDocument SaveAndOpen(PdfDocument document, PdfSaveOptions? options = null)
    {
        using var output = new MemoryStream();
        document.Save(output, options);
        return PdfDocument.Open(output.ToArray());
    }

    private static PdfDictionary PageObject(PdfDocument document, int index)
    {
        var tree = (PdfDictionary)document.Resolve(document.Catalog["Pages"]);
        return (PdfDictionary)document.Resolve(((PdfArray)document.Resolve(tree["Kids"]))[index]);
    }

    /// <summary>Each content stream of the page, decoded, in order.</summary>
    private static string[] ContentStreams(PdfDocument document, int index)
    {
        var contents = document.Resolve(PageObject(document, index)["Contents"]);
        var items = contents is PdfArray array ? array.ToArray() : [contents];
        return items.Select(item => Encoding.ASCII.GetString(((PdfStream)document.Resolve(item)).GetData())).ToArray();
    }

    private static string Drawn(Action<PdfCanvas> draw, int? decimals = null)
    {
        using var document = PdfDocument.Create();
        document.DrawingDecimals = decimals;
        document.AddBlankPage(200, 100);
        using (var canvas = document.DrawOnPage(0))
        {
            draw(canvas);
        }

        using var reread = SaveAndOpen(document);
        var content = string.Concat(ContentStreams(reread, 0));
        Assert.StartsWith("q\n", content, StringComparison.Ordinal);
        Assert.EndsWith("Q\n", content, StringComparison.Ordinal);
        return content[2..^2]; // Without the q ... Q every drawing is wrapped in.
    }

    [Fact]
    public void DrawingDecimals_RoundTheNumbersDrawn()
    {
        Assert.Equal("10.12 20.01 30.5 0.33 re\nf\n", Drawn(canvas => canvas.Rectangle(10.12345, 20.006, 30.5, 1.0 / 3).Fill(), decimals: 2));
        Assert.Equal("10 20 31 0 re\nf\n", Drawn(canvas => canvas.Rectangle(10.4, 20, 30.5, -0.2).Fill(), decimals: 0));
        Assert.Equal("10.12345 20.006 30.5 0.3333333333333333 re\nf\n", Drawn(canvas => canvas.Rectangle(10.12345, 20.006, 30.5, 1.0 / 3).Fill()));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(16)]
    public void DrawingDecimals_OutOfRange_Throw(int decimals)
    {
        using var document = PdfDocument.Create();
        Assert.Throws<ArgumentOutOfRangeException>(() => document.DrawingDecimals = decimals);
        Assert.Null(document.DrawingDecimals);
    }

    [Fact]
    public void CompressionLevel_ChangesTheBytesNotTheContent()
    {
        (int Raw, string Content, int Saved) Compressed(System.IO.Compression.CompressionLevel level)
        {
            using var document = PdfDocument.Create();
            document.CompressionLevel = level;
            document.AddBlankPage(200, 100);
            using (var canvas = document.DrawOnPage(0))
            {
                for (var i = 0; i < 200; i++)
                {
                    canvas.Rectangle(i % 20, i / 20, 1.5 + (i % 7), 2).Fill();
                }
            }

            using var output = new MemoryStream();
            document.Save(output, new PdfSaveOptions { ObjectStreams = PdfObjectStreams.Always });
            using var reread = PdfDocument.Open(output.ToArray());
            var contents = (PdfArray)reread.Resolve(PageObject(reread, 0)["Contents"]);
            var stream = (PdfStream)reread.Resolve(contents[0]);
            return (stream.RawData.Length, string.Concat(ContentStreams(reread, 0)), (int)output.Length);
        }

        var stored = Compressed(System.IO.Compression.CompressionLevel.NoCompression);
        var optimal = Compressed(System.IO.Compression.CompressionLevel.Optimal);
        Assert.Equal(stored.Content, optimal.Content);
        Assert.True(optimal.Raw < stored.Raw);
        Assert.True(optimal.Saved < stored.Saved);
    }

    [Fact]
    public void CompressionLevel_Undefined_Throws()
    {
        using var document = PdfDocument.Create();
        Assert.Equal(System.IO.Compression.CompressionLevel.Optimal, document.CompressionLevel);
        Assert.Throws<ArgumentOutOfRangeException>(() => document.CompressionLevel = (System.IO.Compression.CompressionLevel)42);
        Assert.Equal(System.IO.Compression.CompressionLevel.Optimal, document.CompressionLevel);
    }

    [Fact]
    public void HtmlConversion_PassesItsCompressionLevelOn()
    {
        using var document = Thor.Pdf.Html.HtmlConverter.Convert("<p>x</p>", new() { CompressionLevel = System.IO.Compression.CompressionLevel.Fastest });
        Assert.Equal(System.IO.Compression.CompressionLevel.Fastest, document.CompressionLevel);
    }

    [Fact]
    public void HtmlConversion_PassesItsDrawingDecimalsOn()
    {
        using var document = Thor.Pdf.Html.HtmlConverter.Convert(
            "<p style='margin-left: 10.123456pt; border: 1.3333pt solid'>x</p>", new() { DrawingDecimals = 1 });
        Assert.Equal(1, document.DrawingDecimals);
        using var reread = SaveAndOpen(document);
        var content = string.Concat(ContentStreams(reread, 0));
        Assert.DoesNotMatch(@"\d\.\d\d", content);
        Assert.Contains("52.1 792.6 501.2 1.3 re", content, StringComparison.Ordinal); // The top border.
    }

    [Fact]
    public void ABlankPage_IsSavedWithItsSizeAndNoText()
    {
        using var document = PdfDocument.Create();
        document.AddBlankPage(595, 842);
        Assert.Single(document.Pages);
        Assert.Equal(new PdfRectangle(0, 0, 595, 842), document.Pages[0].MediaBox);

        using var reread = SaveAndOpen(document);
        var page = Assert.Single(reread.Pages);
        Assert.Equal(new PdfRectangle(0, 0, 595, 842), page.MediaBox);
        Assert.Equal(string.Empty, page.ExtractText());
        Assert.IsType<PdfDictionary>(reread.Resolve(PageObject(reread, 0)["Resources"]));
    }

    [Fact]
    public void ABlankPage_GoesAfterTheExistingPages()
    {
        using var document = TestDocuments.Open(TestDocuments.TextAt(72, 700, "First"));
        document.AddBlankPage(300, 400);
        using var reread = SaveAndOpen(document);
        Assert.Equal(["First", ""], reread.Pages.Select(page => page.ExtractText()));
        Assert.Equal(new PdfRectangle(0, 0, 300, 400), reread.Pages[1].MediaBox);
    }

    [Theory]
    [InlineData(2, 100)]
    [InlineData(100, 14401)]
    [InlineData(double.NaN, 100)]
    [InlineData(100, double.PositiveInfinity)]
    public void ABlankPageOutOfTheLimitsOfAnnexC_IsRefused(double width, double height)
    {
        using var document = PdfDocument.Create();
        Assert.Throws<ArgumentOutOfRangeException>(() => document.AddBlankPage(width, height));
        Assert.Empty(document.Pages);
    }

    [Fact]
    public void APathFilledInColour_IsWrittenAsItsOperators()
    {
        var content = Drawn(canvas => canvas
            .SetFillColor(PdfColor.Rgb(1, 0, 0))
            .Rectangle(10, 20, 30.5, 40)
            .Fill());
        Assert.Equal("1 0 0 rg\n10 20 30.5 40 re\nf\n", content);
    }

    [Fact]
    public void EveryPathOperator_IsWritten()
    {
        var content = Drawn(canvas => canvas
            .MoveTo(1, 2).LineTo(3, 4).CurveTo(5, 6, 7, 8, 9, 10).ClosePath().Stroke()
            .MoveTo(0, 0).LineTo(10, 0).LineTo(0, 10).Fill(evenOdd: true)
            .Rectangle(0, 0, 5, 5).FillAndStroke()
            .Rectangle(0, 0, 5, 5).FillAndStroke(evenOdd: true)
            .Rectangle(0, 0, 50, 50).Clip()
            .Rectangle(0, 0, 50, 50).Clip(evenOdd: true));
        Assert.Equal(
            "1 2 m\n3 4 l\n5 6 7 8 9 10 c\nh\nS\n0 0 m\n10 0 l\n0 10 l\nf*\n0 0 5 5 re\nB\n0 0 5 5 re\nB*\n0 0 50 50 re\nW n\n0 0 50 50 re\nW* n\n",
            content);
    }

    [Fact]
    public void ColoursOfEachSpaceAndTheLineState_AreWritten()
    {
        var content = Drawn(canvas => canvas
            .SetFillColor(PdfColor.Gray(0.25)).SetStrokeColor(PdfColor.Gray(1))
            .SetStrokeColor(PdfColor.Rgb(0, 0.5, 1))
            .SetFillColor(PdfColor.Cmyk(0.1, 0.2, 0.3, 0.4)).SetStrokeColor(PdfColor.Cmyk(0, 0, 0, 1))
            .SetLineWidth(2.5).SetLineCap(PdfLineCap.Round).SetLineJoin(PdfLineJoin.Bevel).SetMiterLimit(4)
            .SetDash([3, 1.5], 2).SetDash([]));
        Assert.Equal(
            "0.25 g\n1 G\n0 0.5 1 RG\n0.1 0.2 0.3 0.4 k\n0 0 0 1 K\n2.5 w\n1 J\n2 j\n4 M\n[3 1.5] 2 d\n[] 0 d\n",
            content);
    }

    [Fact]
    public void Transformations_AreWrittenAsMatricesAndQuarterTurnsExactly()
    {
        var content = Drawn(canvas => canvas
            .SaveState().Translate(10, 20).Scale(2, 3).Rotate(90).Rotate(-180).Transform(1, 0, 0.5, 1, 0, 0).RestoreState());
        Assert.Equal("q\n1 0 0 1 10 20 cm\n2 0 0 3 0 0 cm\n0 1 -1 0 0 0 cm\n-1 0 0 -1 0 0 cm\n1 0 0.5 1 0 0 cm\nQ\n", content);
    }

    [Fact]
    public void AnyRotation_WritesItsCosineAndSine()
    {
        var content = Drawn(canvas => canvas.Rotate(30));
        var (sin, cos) = double.SinCosPi(1.0 / 6);
        var (s, c) = (sin.ToString("R", CultureInfo.InvariantCulture), cos.ToString("R", CultureInfo.InvariantCulture));
        Assert.Equal($"{c} {s} -{s} {c} 0 0 cm\n", content);
    }

    [Fact]
    public void Opacity_GoesThroughAnExtGStateUnderAFreeName()
    {
        using var document = PdfDocument.Create();
        document.AddBlankPage(200, 100);
        using (var canvas = document.DrawOnPage(0))
        {
            canvas.SetFillOpacity(0.5).SetStrokeOpacity(0.25).SetFillOpacity(0.5).Rectangle(0, 0, 10, 10).Fill();
        }

        using (var canvas = document.DrawOnPage(0))
        {
            canvas.SetFillOpacity(0.5);
        }

        using var reread = SaveAndOpen(document);
        // The second canvas draws over the first as over any content: wrapped in q ... Q.
        Assert.Equal("q\nq\n/GS1 gs\n/GS2 gs\n/GS1 gs\n0 0 10 10 re\nf\nQ\n\nQ\nq\n/GS3 gs\nQ\n", string.Concat(ContentStreams(reread, 0)));
        var states = (PdfDictionary)reread.Resolve(((PdfDictionary)reread.Resolve(PageObject(reread, 0)["Resources"]))["ExtGState"]);
        Assert.Equal(new PdfNumber(0.5), ((PdfDictionary)reread.Resolve(states["GS1"]))["ca"]);
        Assert.Equal(new PdfNumber(0.25), ((PdfDictionary)reread.Resolve(states["GS2"]))["CA"]);
        Assert.Equal(new PdfName("ExtGState"), ((PdfDictionary)reread.Resolve(states["GS3"]))["Type"]);
    }

    [Fact]
    public void ResourcesSharedWithAnotherPage_AreCopiedBeforeAStateIsAdded()
    {
        var builder = new TestPdfBuilder();
        var resources = builder.Add("<< /ExtGState << /GS1 << /ca 1 >> >> >>");
        var content = builder.AddStream("0 0 1 1 re f");
        var pages = builder.Reserve();
        var first = builder.Add($"<< /Type /Page /Parent {pages} 0 R /MediaBox [0 0 100 100] /Resources {resources} 0 R /Contents {content} 0 R >>");
        var second = builder.Add($"<< /Type /Page /Parent {pages} 0 R /MediaBox [0 0 100 100] /Resources {resources} 0 R /Contents {content} 0 R >>");
        builder.Set(pages, $"<< /Type /Pages /Kids [{first} 0 R {second} 0 R] /Count 2 >>");
        var catalog = builder.Add($"<< /Type /Catalog /Pages {pages} 0 R >>");
        using var document = PdfDocument.Open(builder.Build(catalog));
        using (var canvas = document.DrawOnPage(0))
        {
            canvas.SetFillOpacity(0.5);
        }

        using var reread = SaveAndOpen(document);
        PdfDictionary States(int index) =>
            (PdfDictionary)reread.Resolve(((PdfDictionary)reread.Resolve(PageObject(reread, index)["Resources"]))["ExtGState"]);
        Assert.Equal(["GS1", "GS2"], States(0).Keys);
        Assert.Equal(["GS1"], States(1).Keys);
        Assert.EndsWith("/GS2 gs\nQ\n", ContentStreams(reread, 0)[^1], StringComparison.Ordinal);
    }

    [Fact]
    public void DrawingOverAPage_KeepsItsTextAndWrapsItsContentInASavedState()
    {
        using var document = TestDocuments.Open(TestDocuments.TextAt(72, 700, "Kept text"));
        using (var canvas = document.DrawOnPage(0))
        {
            canvas.Rectangle(0, 0, 10, 10).Fill();
        }

        using var reread = SaveAndOpen(document);
        Assert.Equal("Kept text", reread.Pages[0].ExtractText());
        var streams = ContentStreams(reread, 0);
        Assert.Equal(3, streams.Length);
        Assert.Equal("q\n", streams[0]);
        Assert.Equal("\nQ\nq\n0 0 10 10 re\nf\nQ\n", streams[2]);
    }

    [Fact]
    public void ManyCanvasesOnAPage_WrapItsContentOnce()
    {
        using var document = TestDocuments.Open(TestDocuments.TextAt(72, 700, "Once"));
        for (var i = 0; i < 40; i++)
        {
            using var canvas = document.DrawOnPage(0);
            canvas.Translate(i, 0).Rectangle(0, 0, 1, 1).Fill();
        }

        using var reread = SaveAndOpen(document);
        Assert.Equal("Once", reread.Pages[0].ExtractText());
        var streams = ContentStreams(reread, 0);
        Assert.Equal(42, streams.Length);
        Assert.Equal("q\n", streams[0]);
        Assert.StartsWith("\nQ\nq\n", streams[2], StringComparison.Ordinal);
        Assert.All(streams[3..], stream => Assert.Equal("\nq\n", stream[..3]));
        Assert.Equal("\nq\n1 0 0 1 39 0 cm\n0 0 1 1 re\nf\nQ\n", streams[^1]);
    }

    [Fact]
    public void ABlankPageIndex_IsReturnedToDrawOnIt()
    {
        using var document = TestDocuments.Open(TestDocuments.TextAt(72, 700, "One"), TestDocuments.TextAt(72, 700, "Two"));
        Assert.Equal(2, document.AddBlankPage(100, 100));
        Assert.Equal(3, document.Pages.Count);
    }

    [Fact]
    public void ADrawingOnAnEncryptedFile_IsSavedEncrypted()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Encrypted", "aes-256-r6.pdf");
        using var document = PdfDocument.Open(path, new PdfOpenOptions { Password = "owner" });
        var text = document.Pages[0].ExtractText();
        using (var canvas = document.DrawOnPage(0))
        {
            canvas.SetFillOpacity(0.5).Rectangle(0, 0, 10, 10).Fill();
        }

        foreach (var options in new[] { PdfSaveOptions.Default, new PdfSaveOptions { Incremental = true } })
        {
            using var reread = SaveAndOpen(document, options);
            Assert.Equal(-1, Saved(document, options).AsSpan().IndexOf("/GS1 gs"u8)); // Encrypted, though stored compressed anyway.
            Assert.Equal(text, reread.Pages[0].ExtractText());
            Assert.Equal("\nQ\nq\n/GS1 gs\n0 0 10 10 re\nf\nQ\n", ContentStreams(reread, 0)[^1]);
        }
    }

    private static byte[] Saved(PdfDocument document, PdfSaveOptions options)
    {
        using var output = new MemoryStream();
        document.Save(output, options);
        return output.ToArray();
    }

    [Fact]
    public void AnEmptyCanvas_ChangesNothing()
    {
        using var document = TestDocuments.Open(TestDocuments.TextAt(72, 700, "Text"));
        var before = document.Resolve(PageObject(document, 0)["Contents"]);
        using (document.DrawOnPage(0))
        {
        }

        Assert.IsType<PdfReference>(PageObject(document, 0)["Contents"]);
        Assert.Same(before, document.Resolve(PageObject(document, 0)["Contents"]));
    }

    [Fact]
    public void Disposing_ClosesOpenStatesAndEndsAPathLeftOpen()
    {
        var content = Drawn(canvas => canvas.SaveState().SaveState().MoveTo(1, 1).LineTo(2, 2));
        Assert.Equal("q\nq\n1 1 m\n2 2 l\nn\nQ\nQ\n", content);
    }

    [Fact]
    public void OperatorsOutOfPlace_AreRefused()
    {
        using var document = PdfDocument.Create();
        document.AddBlankPage(100, 100);
        using var canvas = document.DrawOnPage(0);
        Assert.Throws<InvalidOperationException>(() => canvas.LineTo(1, 1));
        Assert.Throws<InvalidOperationException>(() => canvas.CurveTo(1, 1, 2, 2, 3, 3));
        Assert.Throws<InvalidOperationException>(() => canvas.ClosePath());
        Assert.Throws<InvalidOperationException>(() => canvas.Fill());
        Assert.Throws<InvalidOperationException>(() => canvas.Stroke());
        Assert.Throws<InvalidOperationException>(() => canvas.Clip());
        Assert.Throws<InvalidOperationException>(() => canvas.RestoreState());
        canvas.MoveTo(0, 0);
        Assert.Throws<InvalidOperationException>(() => canvas.SetFillColor(PdfColor.Gray(0)));
        Assert.Throws<InvalidOperationException>(() => canvas.SetLineWidth(1));
        Assert.Throws<InvalidOperationException>(() => canvas.SaveState());
        Assert.Throws<InvalidOperationException>(() => canvas.Translate(1, 1));
        Assert.Throws<InvalidOperationException>(() => canvas.SetFillOpacity(1));
    }

    [Fact]
    public void ValuesOutOfRange_AreRefused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => PdfColor.Rgb(1.1, 0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => PdfColor.Gray(-0.1));
        Assert.Throws<ArgumentOutOfRangeException>(() => PdfColor.Cmyk(0, 0, 0, double.NaN));
        using var document = PdfDocument.Create();
        document.AddBlankPage(100, 100);
        using var canvas = document.DrawOnPage(0);
        Assert.Throws<ArgumentOutOfRangeException>(() => canvas.MoveTo(double.NaN, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => canvas.MoveTo(0, -1e39)); // Past the largest real of Annex C.
        Assert.Throws<ArgumentOutOfRangeException>(() => canvas.Translate(0, double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => canvas.SetLineWidth(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => canvas.SetMiterLimit(0.5));
        Assert.Throws<ArgumentOutOfRangeException>(() => canvas.SetFillOpacity(1.5));
        Assert.Throws<ArgumentOutOfRangeException>(() => canvas.SetLineCap((PdfLineCap)3));
        Assert.Throws<ArgumentOutOfRangeException>(() => canvas.SetDash([1, -1]));
        Assert.Throws<ArgumentOutOfRangeException>(() => canvas.SetDash([0, 0]));
        Assert.Throws<ArgumentOutOfRangeException>(() => document.DrawOnPage(1));
    }

    [Fact]
    public void ADisposedCanvas_RefusesToDrawAndCanBeDisposedAgain()
    {
        using var document = PdfDocument.Create();
        document.AddBlankPage(100, 100);
        var canvas = document.DrawOnPage(0);
        canvas.Rectangle(0, 0, 1, 1).Fill();
        canvas.Dispose();
        canvas.Dispose();
        Assert.Throws<ObjectDisposedException>(() => canvas.MoveTo(0, 0));
        using var reread = SaveAndOpen(document);
        Assert.Equal("q\n0 0 1 1 re\nf\nQ\n", string.Concat(ContentStreams(reread, 0)));
    }

    [Fact]
    public void ADrawingOnACopiedBlankPage_IsSavedInTheOtherDocument()
    {
        using var source = PdfDocument.Create();
        source.AddBlankPage(150, 250);
        using (var canvas = source.DrawOnPage(0))
        {
            canvas.Rectangle(1, 2, 3, 4).Stroke();
        }

        using var target = PdfDocument.Create();
        target.AddPage(source.Pages[0]);
        using var reread = SaveAndOpen(target);
        Assert.Equal(new PdfRectangle(0, 0, 150, 250), reread.Pages[0].MediaBox);
        Assert.Equal("q\n1 2 3 4 re\nS\nQ\n", string.Concat(ContentStreams(reread, 0)));
    }

    [Fact]
    public void ADrawingOnAnOpenedFile_IsSavedAsAnIncrementalUpdate()
    {
        var original = TestDocuments.Create([TestDocuments.TextAt(72, 700, "Updated")]);
        using var document = PdfDocument.Open(original);
        using (var canvas = document.DrawOnPage(0))
        {
            canvas.SetStrokeOpacity(0.5).MoveTo(0, 0).LineTo(100, 100).Stroke();
        }

        using var output = new MemoryStream();
        document.Save(output, new PdfSaveOptions { Incremental = true });
        var bytes = output.ToArray();
        Assert.Equal(original, bytes[..original.Length]);
        using var reread = PdfDocument.Open(bytes);
        Assert.False(reread.WasRepaired);
        Assert.Equal("Updated", reread.Pages[0].ExtractText());
        Assert.Equal("\nQ\nq\n/GS1 gs\n0 0 m\n100 100 l\nS\nQ\n", ContentStreams(reread, 0)[^1]);
    }

    [Fact]
    public void ABlendMode_IsSetThroughAGraphicsState()
    {
        using var document = PdfDocument.Create();
        document.AddBlankPage(100, 100);
        using (var canvas = document.DrawOnPage(0))
        {
            canvas.SaveState().SetBlendMode(PdfBlendMode.Multiply).SetFillColor(PdfColor.Rgb(1, 0, 0)).Rectangle(10, 10, 50, 50).Fill();
            canvas.SetBlendMode(PdfBlendMode.Multiply).RestoreState();
            Assert.Throws<ArgumentOutOfRangeException>(() => canvas.SetBlendMode((PdfBlendMode)99));
        }

        var page = (Thor.Pdf.Model.PdfDictionary)document.GetObject(new Thor.Pdf.Model.PdfReference(document.PageObjectNumbers()[0], 0))!;
        var states = (Thor.Pdf.Model.PdfDictionary)document.Resolve(((Thor.Pdf.Model.PdfDictionary)document.Resolve(page["Resources"])!)["ExtGState"])!;
        var state = (Thor.Pdf.Model.PdfDictionary)document.Resolve(Assert.Single(states).Value)!; // One state, used twice.
        Assert.Equal("Multiply", ((Thor.Pdf.Model.PdfName)state["BM"]!).Value);
    }
}
