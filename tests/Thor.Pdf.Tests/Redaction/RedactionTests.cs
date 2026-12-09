// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using System.Text;
using Thor.Pdf.Document;
using Thor.Pdf.Drawing;
using Thor.Pdf.Geometry;
using Thor.Pdf.Model;
using Thor.Pdf.Tests.TestSupport;

namespace Thor.Pdf.Tests.Redaction;

/// <summary>Content under redaction areas removed from the file, checked by reading the saved file back.</summary>
public sealed class RedactionTests
{
    private const string Secret = "SECRET";

    private static byte[] Saved(PdfDocument document)
    {
        using var output = new MemoryStream();
        document.Save(output);
        return output.ToArray();
    }

    /// <summary>The file and every stream of it decoded, as one text: what a reader of the file could find.</summary>
    private static string Everything(byte[] file)
    {
        var text = new StringBuilder(Encoding.Latin1.GetString(file));
        using var document = PdfDocument.Open(file);
        for (var number = 1; number <= document.Reader.HighestObjectNumber; number++)
        {
            if (document.GetObject(new PdfReference(number, 0)) is PdfStream stream)
            {
                try
                {
                    text.Append('\n').Append(Encoding.Latin1.GetString(stream.GetData()));
                }
                catch (PdfException)
                {
                }
            }
        }

        return text.ToString();
    }

    /// <summary>Checks that <see cref="Secret"/> is nowhere in the file: as text, as single- or double-byte hex codes.</summary>
    private static void AssertGone(byte[] file, string secret = Secret)
    {
        var everything = Everything(file);
        var hex = Convert.ToHexString(Encoding.ASCII.GetBytes(secret));
        var wide = string.Concat(secret.Select(c => "00" + ((int)c).ToString("X2", CultureInfo.InvariantCulture)));
        Assert.DoesNotContain(secret, everything, StringComparison.Ordinal);
        Assert.DoesNotContain(hex, everything, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(wide, everything, StringComparison.OrdinalIgnoreCase);
        using var document = PdfDocument.Open(file);
        Assert.DoesNotContain(secret, document.ExtractText(), StringComparison.Ordinal);
    }

    private static List<(string Text, PdfRectangle Bounds)> Glyphs(PdfDocument document, int page = 0) =>
        [.. document.Pages[page].GetText().Glyphs.Where(glyph => !glyph.IsWhitespace).Select(glyph => (glyph.Text, glyph.Bounds))];

    /// <summary>Redacts every hit of <see cref="Secret"/> on the first page; checks the other glyphs kept their places.</summary>
    private static byte[] RedactSecretAndCheckRest(byte[] original)
    {
        using var document = PdfDocument.Open(original);
        var hits = document.Pages[0].Search(Secret);
        Assert.NotEmpty(hits);
        var areas = hits.SelectMany(hit => hit.Rectangles).ToList();
        var expected = Glyphs(document).Where(glyph => !areas.Any(area => Overlaps(area, glyph.Bounds))).ToList();
        document.Redact(0, areas);
        var saved = Saved(document);

        using var reread = PdfDocument.Open(saved);
        var actual = Glyphs(reread);
        Assert.Equal(expected.Select(glyph => glyph.Text), actual.Select(glyph => glyph.Text));
        foreach (var (before, after) in expected.Zip(actual))
        {
            Assert.Equal(before.Bounds.Left, after.Bounds.Left, 6);
            Assert.Equal(before.Bounds.Bottom, after.Bounds.Bottom, 6);
            Assert.Equal(before.Bounds.Right, after.Bounds.Right, 6);
            Assert.Equal(before.Bounds.Top, after.Bounds.Top, 6);
        }

        AssertGone(saved);
        return saved;
    }

    private static bool Overlaps(PdfRectangle a, PdfRectangle b) => a.Left < b.Right && b.Left < a.Right && a.Bottom < b.Top && b.Bottom < a.Top;

    private static PdfDictionary Page(PdfDocument document, int index = 0) =>
        (PdfDictionary)document.GetObject(new PdfReference(document.PageObjectNumbers()[index], 0));

    private static string Content(PdfDocument document, int index = 0)
    {
        var contents = document.Resolve(Page(document, index)["Contents"]);
        var streams = contents is PdfArray array ? array.Select(document.Resolve).OfType<PdfStream>() : [(PdfStream)contents];
        var text = string.Join('\n', streams.Select(stream => Encoding.Latin1.GetString(stream.GetData())));
        return string.Join(' ', text.Split((char[])[' ', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries)); // Operators one space apart.
    }

    private static PdfDictionary XObjects(PdfDocument document, int index = 0) =>
        (PdfDictionary)document.Resolve(((PdfDictionary)document.Resolve(Page(document, index)["Resources"]))["XObject"]);

    [Fact]
    public void Text_UnderTheArea_IsRemoved_AndTheRestOfTheLineStays()
    {
        var saved = RedactSecretAndCheckRest(TestDocuments.Create([TestDocuments.TextAt(72, 700, "Name: SECRET end") + TestDocuments.TextAt(72, 600, "Other line")]));

        using var reread = PdfDocument.Open(saved);
        Assert.Contains("Name:", reread.ExtractText(), StringComparison.Ordinal);
        Assert.Contains("end", reread.ExtractText(), StringComparison.Ordinal);
        Assert.Contains("Other line", reread.ExtractText(), StringComparison.Ordinal);
        Assert.Contains("re f Q", Content(reread), StringComparison.Ordinal); // The black box.
    }

    [Fact]
    public void TextShownWithKerningSpacingAndLineOperators_KeepsItsPlaces()
    {
        RedactSecretAndCheckRest(TestDocuments.Create([
            "BT /F1 10 Tf 14 TL 1.5 Tc 4 Tw 120 Tz 72 700 Td [(AB) -250 (C SECRET D) 300 (EF)] TJ (G SECRET H) ' 6 0.5 (I SECRET J) \" ET\n"
            + "BT /F1 12 Tf 0.8 0.6 -0.6 0.8 300 300 Tm 3 Ts (rotated SECRET text) Tj ET\n",
        ]));
    }

    [Theory]
    [InlineData("/Identity-H")]
    [InlineData("/Identity-V")]
    public void TwoByteCodes_AreRemovedOneGlyphAtATime(string encoding)
    {
        var builder = new TestPdfBuilder();
        var font = TestDocuments.AddCidFont(builder, "1 beginbfrange\n<0020> <007E> <0020>\nendbfrange", encoding, "/DW 500");
        var codes = string.Concat("ab SECRET cd".Select(c => ((int)c).ToString("X4", CultureInfo.InvariantCulture)));
        var original = TestDocuments.SinglePage(builder, $"<< /Font << /F1 {font} 0 R >> >>", $"BT /F1 10 Tf 200 700 Td <{codes}> Tj ET\n");

        RedactSecretAndCheckRest(original);
    }

    [Fact]
    public void Image_LosesThePixelsUnderTheArea_AndTheOriginalLeavesTheFile()
    {
        var builder = new TestPdfBuilder();
        var image = builder.AddStream(Enumerable.Repeat((byte)0xFF, 64).ToArray(), "/Type /XObject /Subtype /Image /Width 8 /Height 8 /ColorSpace /DeviceGray /BitsPerComponent 8", compress: true);
        var original = TestDocuments.SinglePage(builder, $"<< /XObject << /Im1 {image} 0 R >> >>", "q 80 0 0 80 100 100 cm /Im1 Do Q\n");
        using var document = PdfDocument.Open(original);

        // The bottom left quarter of the image, and a little more than the edge of the next pixel column: 4.5 pixels.
        document.Redact(0, [new PdfRectangle(90, 90, 145, 140)]);
        using var reread = PdfDocument.Open(Saved(document));

        var xObjects = XObjects(reread);
        var redacted = (PdfStream)reread.Resolve(xObjects.Single().Value);
        var pixels = redacted.GetData();
        for (var row = 0; row < 8; row++)
        {
            for (var column = 0; column < 8; column++)
            {
                Assert.Equal(row >= 4 && column <= 4 ? 0 : 0xFF, pixels[(row * 8) + column]);
            }
        }

        Assert.Single(
            Enumerable.Range(1, reread.Reader.HighestObjectNumber).Select(n => reread.GetObject(new PdfReference(n, 0))).OfType<PdfStream>(),
            stream => stream.Dictionary["Subtype"] is PdfName { Value: "Image" });
    }

    [Fact]
    public void ImageThatCannotBeDecoded_GoesWhole_AndAnImageElsewhereStays()
    {
        var builder = new TestPdfBuilder();
        var jpeg = builder.AddStream("not really a JPEG", "/Type /XObject /Subtype /Image /Width 8 /Height 8 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode");
        var other = builder.AddStream("also not a JPEG", "/Type /XObject /Subtype /Image /Width 8 /Height 8 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode");
        var original = TestDocuments.SinglePage(builder, $"<< /XObject << /Im1 {jpeg} 0 R /Im2 {other} 0 R >> >>",
            "q 80 0 0 80 100 100 cm /Im1 Do Q q 80 0 0 80 400 400 cm /Im2 Do Q BI /W 2 /H 2 /CS /G /BPC 8 ID \x01\x02\x03\x04 EI\n");
        using var document = PdfDocument.Open(original);

        document.Redact(0, [new PdfRectangle(0, 0, 200, 200)]);
        var saved = Saved(document);
        using var reread = PdfDocument.Open(saved);

        Assert.Equal(["Im2"], XObjects(reread).Keys);
        Assert.DoesNotContain("Im1", Content(reread), StringComparison.Ordinal);
        Assert.DoesNotContain("BI", Content(reread), StringComparison.Ordinal);
        Assert.DoesNotContain("not really", Everything(saved), StringComparison.Ordinal);
        Assert.Contains("also not a JPEG", Everything(saved), StringComparison.Ordinal);
    }

    [Fact]
    public void Paths_UnderTheArea_Go_AFilledRectangleIsCut_AndClippingStays()
    {
        using var document = TestDocuments.Open(
            "0 0 612 792 re W n\n"
            + "0 0 1 rg 50 50 500 500 re f\n"
            + "1 w 0 150 m 600 150 l S\n"
            + "0 700 m 600 700 l S\n"
            + "300 300 m 310 310 l 320 300 l h f\n");

        document.Redact(0, [new PdfRectangle(100, 100, 200, 200)]);
        using var reread = PdfDocument.Open(Saved(document));
        var content = Content(reread);

        Assert.Contains("0 0 612 792 re W n", content, StringComparison.Ordinal);
        Assert.DoesNotContain("50 50 500 500 re", content, StringComparison.Ordinal);
        Assert.Contains("50 50 500 50 re", content, StringComparison.Ordinal); // Below the area.
        Assert.Contains("50 200 500 350 re", content, StringComparison.Ordinal); // Above.
        Assert.Contains("50 100 50 100 re", content, StringComparison.Ordinal); // Left.
        Assert.Contains("200 100 350 100 re", content, StringComparison.Ordinal); // Right.
        Assert.DoesNotContain("600 150 l", content, StringComparison.Ordinal);
        Assert.Contains("0 700 m 600 700 l S", content, StringComparison.Ordinal);
        Assert.Contains("320 300 l", content, StringComparison.Ordinal);
    }

    [Fact]
    public void FormXObject_IsRewrittenOnThePage_AndAnotherPageDrawingItKeepsIt()
    {
        var builder = new TestPdfBuilder();
        var fontNumber = builder.Add(TestDocuments.MonoFont());
        var form = builder.AddStream(TestDocuments.TextAt(0, 0, "in form SECRET here"),
            $"/Type /XObject /Subtype /Form /BBox [0 -10 300 20] /Matrix [1 0 0 1 72 500] /Resources << /Font << /F1 {fontNumber} 0 R >> >>");
        var fonts = $"<< /F1 {fontNumber} 0 R >>";
        var original = TestDocuments.CreatePages(builder, fonts, ["/Fm1 Do\n", "/Fm1 Do\n"], extraResources: $"/XObject << /Fm1 {form} 0 R >>");

        using var document = PdfDocument.Open(original);
        document.Redact(0, [.. document.Pages[0].Search(Secret).SelectMany(hit => hit.Rectangles)]);
        using var reread = PdfDocument.Open(Saved(document));

        var first = reread.Pages[0].ExtractText();
        Assert.DoesNotContain(Secret, first, StringComparison.Ordinal);
        Assert.Contains("in form", first, StringComparison.Ordinal);
        Assert.Contains("here", first, StringComparison.Ordinal);
        Assert.Equal(["Rd1"], XObjects(reread, 0).Keys); // The copy only: the original is drawn by page 2 alone.
        Assert.Contains("in form SECRET here", reread.Pages[1].ExtractText(), StringComparison.Ordinal);
    }

    [Fact]
    public void FormXObject_DrawnOnlyOnTheRedactedPage_LeavesTheFile()
    {
        var builder = new TestPdfBuilder();
        var fontNumber = builder.Add(TestDocuments.MonoFont());
        var form = builder.AddStream(TestDocuments.TextAt(0, 0, "in form SECRET here"),
            $"/Type /XObject /Subtype /Form /BBox [0 -10 300 20] /Matrix [1 0 0 1 72 500] /Resources << /Font << /F1 {fontNumber} 0 R >> >>");

        // Both pages share the resources, which list the form; only the first draws it.
        var original = TestDocuments.CreatePages(builder, $"<< /F1 {fontNumber} 0 R >>", ["/Fm1 Do\n", TestDocuments.TextAt(72, 700, "page two")], extraResources: $"/XObject << /Fm1 {form} 0 R >>");

        var saved = RedactSecretAndCheckRest(original);
        using var reread = PdfDocument.Open(saved);
        Assert.Equal("page two", reread.Pages[1].ExtractText());
    }

    [Fact]
    public void AnnotationsOverTheArea_Go_AWidgetWithItsField()
    {
        using var created = PdfDocument.Create();
        created.AddBlankPage(595, 842);
        created.Form.AddTextField(0, "ssn", new PdfRectangle(100, 700, 300, 720), "SECRET");
        created.Form.AddTextField(0, "name", new PdfRectangle(100, 600, 300, 620), "Dupont");
        var note = created.AddObject(new PdfDictionary
        {
            ["Type"] = new PdfName("Annot"),
            ["Subtype"] = new PdfName("Text"),
            ["Rect"] = new PdfArray([new PdfNumber(150), new PdfNumber(705), new PdfNumber(170), new PdfNumber(725)]),
            ["Contents"] = new PdfString("SECRET"),
        });
        ((PdfArray)created.Resolve(Page(created)["Annots"])).Add(note);
        using var document = PdfDocument.Open(Saved(created));

        document.Redact(0, [new PdfRectangle(90, 690, 310, 730)]);
        var saved = Saved(document);

        AssertGone(saved);
        using var reread = PdfDocument.Open(saved);
        Assert.Equal(["name"], reread.Form.Fields.Select(field => field.Name));
        Assert.Single((PdfArray)reread.Resolve(Page(reread)["Annots"]));
    }

    [Fact]
    public void ReplacementTextOfRedactedMarkedContent_Goes_ItsMcidStays()
    {
        var saved = RedactSecretAndCheckRest(TestDocuments.Create([
            "/Span << /ActualText (SECRET) /MCID 0 >> BDC " + TestDocuments.TextAt(72, 700, "SECRET") + "EMC\n"
            + "/Span << /ActualText (kept) /MCID 1 >> BDC " + TestDocuments.TextAt(72, 600, "kept") + "EMC\n",
        ]));

        using var reread = PdfDocument.Open(saved);
        var content = Content(reread);
        Assert.Contains("/MCID 0", content, StringComparison.Ordinal);
        Assert.Contains("/ActualText (kept)", content, StringComparison.Ordinal);
    }

    [Fact]
    public void ReplacementTextGivenByName_GoesFromTheResourcesToo()
    {
        var saved = RedactSecretAndCheckRest(TestDocuments.Create(
            ["/Span /MC0 BDC " + TestDocuments.TextAt(72, 700, "SECRET") + "EMC\n"],
            extraResources: "/Properties << /MC0 << /ActualText (SECRET) /MCID 0 >> >>"));

        using var reread = PdfDocument.Open(saved);
        var properties = (PdfDictionary)reread.Resolve(((PdfDictionary)reread.Resolve(Page(reread)["Resources"]))["Properties"]);
        var (name, value) = Assert.Single(properties);
        Assert.Contains("/Span /" + name + " BDC", Content(reread), StringComparison.Ordinal);
        Assert.Equal(["MCID"], ((PdfDictionary)reread.Resolve(value)).Keys);
    }

    [Fact]
    public void ImageWhoseMaskIsItself_IsRedactedWithoutLooping()
    {
        var builder = new TestPdfBuilder();
        var image = builder.Reserve();
        builder.Set(image, $"<< /Type /XObject /Subtype /Image /Width 2 /Height 2 /ColorSpace /DeviceGray /BitsPerComponent 8 /SMask {image} 0 R /Length 4 >>\nstream\nABCD\nendstream");
        var original = TestDocuments.SinglePage(builder, $"<< /XObject << /Im1 {image} 0 R >> >>", "q 80 0 0 80 100 100 cm /Im1 Do Q\n");
        using var document = PdfDocument.Open(original);

        document.Redact(0, [new PdfRectangle(0, 0, 612, 792)]);
        AssertGone(Saved(document), "ABCD");
    }

    [Fact]
    public void PopupOfARemovedAnnotation_GoesWithIt()
    {
        using var created = PdfDocument.Create();
        created.AddBlankPage(595, 842);
        var note = created.AddObject(new PdfDictionary
        {
            ["Type"] = new PdfName("Annot"),
            ["Subtype"] = new PdfName("Text"),
            ["Rect"] = new PdfArray([new PdfNumber(150), new PdfNumber(705), new PdfNumber(170), new PdfNumber(725)]),
            ["Contents"] = new PdfString("SECRET"),
        });
        var popup = created.AddObject(new PdfDictionary
        {
            ["Type"] = new PdfName("Annot"),
            ["Subtype"] = new PdfName("Popup"),
            ["Rect"] = new PdfArray([new PdfNumber(400), new PdfNumber(400), new PdfNumber(500), new PdfNumber(500)]),
            ["Parent"] = note,
        });
        Page(created)["Annots"] = new PdfArray([note, popup]);
        using var document = PdfDocument.Open(Saved(created));

        document.Redact(0, [new PdfRectangle(140, 700, 180, 730)]);
        var saved = Saved(document);

        AssertGone(saved);
        using var reread = PdfDocument.Open(saved);
        Assert.Null(Page(reread)["Annots"]);
    }

    [Fact]
    public void RedactedDocument_CannotBeSavedAsAnUpdate()
    {
        using var document = PdfDocument.Open(TestDocuments.Create([TestDocuments.TextAt(72, 700, "SECRET")]));
        document.Redact(0, [new PdfRectangle(0, 0, 612, 792)], fill: null);

        using var output = new MemoryStream();
        Assert.Throws<InvalidOperationException>(() => document.Save(output, new PdfSaveOptions { Incremental = true }));
        AssertGone(Saved(document));
    }

    [Fact]
    public void Areas_AreChecked()
    {
        using var document = PdfDocument.Open(TestDocuments.Create([TestDocuments.TextAt(72, 700, "text")]));

        Assert.Throws<ArgumentException>(() => document.Redact(0, []));
        Assert.Throws<ArgumentException>(() => document.Redact(0, [new PdfRectangle(10, 10, 10, 20)]));
        Assert.Throws<ArgumentException>(() => document.Redact(0, [new PdfRectangle(0, 0, double.PositiveInfinity, 20)]));
        Assert.Throws<ArgumentOutOfRangeException>(() => document.Redact(1, [new PdfRectangle(0, 0, 10, 10)]));
    }
}
