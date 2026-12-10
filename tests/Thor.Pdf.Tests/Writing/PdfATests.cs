// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Buffers.Binary;
using System.Text;
using Thor.Pdf.Document;
using Thor.Pdf.Drawing;
using Thor.Pdf.Geometry;
using Thor.Pdf.Model;

namespace Thor.Pdf.Tests.Writing;

/// <summary>
/// Documents created for PDF/A-2b carry their identification, an sRGB output intent, and refuse what is not embedded.
/// Set THORPDF_PDFA_DIR to also write the sample files there, for veraPDF.
/// </summary>
public sealed class PdfATests
{
    private static readonly PdfEmbeddedFont Glyf = PdfEmbeddedFont.FromFile(Fixture("Fonts", "test-glyf.ttf"));
    private static readonly PdfEmbeddedFont Cff = PdfEmbeddedFont.FromFile(Fixture("Fonts", "test-cff.otf"));

    private static string Fixture(string folder, string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", folder, name);

    private static byte[] Save(PdfDocument document, string name, PdfSaveOptions? options = null)
    {
        using var output = new MemoryStream();
        document.Save(output, options);
        var bytes = output.ToArray();
        if (Environment.GetEnvironmentVariable("THORPDF_PDFA_DIR") is { Length: > 0 } folder)
        {
            File.WriteAllBytes(Path.Combine(folder, name + ".pdf"), bytes);
        }

        return bytes;
    }

    /// <summary>Text in both kinds of embedded font, an RGB image with alpha, a JPEG, colours, opacity and form fields.</summary>
    private static PdfDocument Sample()
    {
        var document = PdfDocument.Create(PdfConformance.PdfA2b);
        document.Info.Title = "Échantillon PDF/A";
        document.Info.Author = "Thor.Pdf";
        document.Info.CreationDate = new DateTimeOffset(2026, 11, 28, 15, 0, 0, TimeSpan.FromHours(1));
        document.AddBlankPage(595, 842);
        using (var canvas = document.DrawOnPage(0))
        {
            canvas.DrawText("Hello é € Ω 中", Glyf, 18, 72, 760);
            canvas.DrawParagraph("Hello é € Ω 中 Hello é € Ω 中 Hello é € Ω 中 Hello é € Ω 中", Cff, 12, 72, 730, 300);
            canvas.SetFillColor(PdfColor.Rgb(0.8, 0.1, 0.1)).SetFillOpacity(0.5).Rectangle(72, 600, 200, 60).Fill();
            canvas.SetStrokeColor(PdfColor.Gray(0.2)).SetLineWidth(2).Rectangle(300, 600, 200, 60).Stroke();
            canvas.DrawImage(PdfImage.FromFile(Fixture("Images", "pil-rgba8.png")), 72, 450, 120, 120);
            canvas.DrawImage(PdfImage.FromFile(Fixture("Images", "pil-rgb-progressive.jpg")), 220, 450, 120, 120);
        }

        document.Form.AddTextField(0, "nom", new PdfRectangle(72, 380, 272, 400), "Dupont", font: Glyf);
        document.Form.AddCheckBox(0, "accord", new PdfRectangle(72, 340, 86, 354), isChecked: true);
        return document;
    }

    [Fact]
    public void APdfADocument_CarriesItsIdentificationAndOutputIntent()
    {
        using var reread = PdfDocument.Open(Save(Sample(), "pdfa-sample"));

        Assert.Equal(PdfConformance.PdfA2b, reread.Conformance); // Read back from the XMP packet.
        var xmp = Encoding.UTF8.GetString(reread.GetXmpMetadata()!);
        Assert.Contains("<pdfaid:part>2</pdfaid:part>", xmp, StringComparison.Ordinal);
        Assert.Contains("<pdfaid:conformance>B</pdfaid:conformance>", xmp, StringComparison.Ordinal);
        Assert.Contains("Échantillon PDF/A", xmp, StringComparison.Ordinal);
        Assert.StartsWith("<?xpacket begin=\"\uFEFF\"", xmp, StringComparison.Ordinal);

        var intents = Assert.IsType<PdfArray>(reread.Resolve(reread.Catalog["OutputIntents"]));
        var intent = Assert.IsType<PdfDictionary>(reread.Resolve(Assert.Single(intents)));
        Assert.Equal("GTS_PDFA1", Assert.IsType<PdfName>(intent["S"]).Value);
        var profile = Assert.IsType<PdfStream>(reread.Resolve(intent["DestOutputProfile"]));
        Assert.Equal(3, Assert.IsType<PdfNumber>(profile.Dictionary["N"]).Value);
        Assert.Equal(SrgbProfile.Bytes, profile.GetData());
    }

    [Fact]
    public void TheSrgbProfile_HasAValidHeaderAndTagTable()
    {
        var profile = SrgbProfile.Bytes;
        Assert.Equal((uint)profile.Length, BinaryPrimitives.ReadUInt32BigEndian(profile));
        Assert.Equal("mntr RGB  XYZ ", Encoding.ASCII.GetString(profile, 12, 4) + ' ' + Encoding.ASCII.GetString(profile, 16, 4) + ' ' + Encoding.ASCII.GetString(profile, 20, 4));
        Assert.Equal("acsp", Encoding.ASCII.GetString(profile, 36, 4));

        var count = (int)BinaryPrimitives.ReadUInt32BigEndian(profile.AsSpan(128));
        var tags = new Dictionary<string, (int Offset, int Size)>();
        for (var i = 0; i < count; i++)
        {
            var entry = profile.AsSpan(132 + (12 * i));
            tags[Encoding.ASCII.GetString(entry[..4])] = ((int)BinaryPrimitives.ReadUInt32BigEndian(entry[4..]), (int)BinaryPrimitives.ReadUInt32BigEndian(entry[8..]));
        }

        Assert.Equal(["bTRC", "bXYZ", "cprt", "desc", "gTRC", "gXYZ", "rTRC", "rXYZ", "wtpt"], tags.Keys.Order());
        foreach (var (offset, size) in tags.Values)
        {
            Assert.True(offset % 4 == 0 && offset + size <= profile.Length);
        }

        // The colorants add up to the D50 white point, and the curve runs from 0 to 1, through sRGB's 0.5 → 0.214.
        var white = Xyz(profile, tags["wtpt"].Offset);
        var sum = new[] { "rXYZ", "gXYZ", "bXYZ" }.Select(t => Xyz(profile, tags[t].Offset)).Aggregate((a, b) => (a.X + b.X, a.Y + b.Y, a.Z + b.Z));
        Assert.Equal(white.X, sum.X, 3);
        Assert.Equal(white.Y, sum.Y, 3);
        Assert.Equal(white.Z, sum.Z, 3);
        var curve = profile.AsSpan(tags["rTRC"].Offset);
        Assert.Equal("curv", Encoding.ASCII.GetString(curve[..4]));
        var points = (int)BinaryPrimitives.ReadUInt32BigEndian(curve[8..]);
        Assert.Equal(0, BinaryPrimitives.ReadUInt16BigEndian(curve[12..]));
        Assert.Equal(65535, BinaryPrimitives.ReadUInt16BigEndian(curve[(12 + (2 * (points - 1)))..]));
        Assert.Equal(0.214, BinaryPrimitives.ReadUInt16BigEndian(curve[(12 + (2 * (points / 2)))..]) / 65535.0, 2);
    }

    private static (double X, double Y, double Z) Xyz(byte[] profile, int offset) =>
        (Fixed(profile, offset + 8), Fixed(profile, offset + 12), Fixed(profile, offset + 16));

    private static double Fixed(byte[] profile, int offset) => BinaryPrimitives.ReadInt32BigEndian(profile.AsSpan(offset)) / 65536.0;

    [Fact]
    public void APdfADocument_RefusesStandardFontsCmykAndHelveticaFields()
    {
        var document = PdfDocument.Create(PdfConformance.PdfA2b);
        document.AddBlankPage(200, 200);
        using (var canvas = document.DrawOnPage(0))
        {
            Assert.Contains("PDF/A-2b", Assert.Throws<ArgumentException>(() => canvas.DrawText("x", PdfStandardFont.Helvetica, 12, 10, 10)).Message, StringComparison.Ordinal);
            Assert.Throws<ArgumentException>(() => canvas.SetFillColor(PdfColor.Cmyk(0, 0, 0, 1)));
            Assert.Throws<ArgumentException>(() => canvas.DrawImage(PdfImage.FromFile(Fixture("Images", "pil-cmyk.jpg")), 0, 0, 10, 10));
            canvas.DrawText("x", Glyf, 12, 10, 10);
        }

        Assert.Throws<ArgumentException>(() => document.Redact(0, [new PdfRectangle(0, 0, 5, 5)], PdfColor.Cmyk(0, 0, 0, 1)));
        Assert.Throws<ArgumentException>(() => document.Form.AddTextField(0, "nom", new PdfRectangle(10, 50, 100, 70), "Dupont"));
        Assert.Empty(document.Form.Fields);
        var field = document.Form.AddTextField(0, "nom", new PdfRectangle(10, 50, 100, 70)); // Empty: no text drawn.
        Assert.Throws<ArgumentException>(() => field.SetValue("Dupont"));
        field.SetValue("Dupont", Glyf);

        var plain = PdfDocument.Create(PdfConformance.None);
        plain.AddBlankPage(200, 200);
        using (var canvas = plain.DrawOnPage(0))
        {
            canvas.DrawText("x", PdfStandardFont.Helvetica, 12, 10, 10).SetFillColor(PdfColor.Cmyk(0, 0, 0, 1));
        }

        Assert.Null(plain.GetXmpMetadata());
    }

    [Fact]
    public void APdfADocument_KeepsItsIdentificationWhenItsPacketIsReplaced()
    {
        var document = PdfDocument.Create(PdfConformance.PdfA2b);
        Assert.Throws<InvalidOperationException>(() => document.SetXmpMetadata(null));
        Assert.Throws<ArgumentException>(() => document.SetXmpMetadata("<x/>"u8.ToArray()));

        document.SetXmpMetadata("""<x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#"/></x:xmpmeta>"""u8.ToArray());
        var xmp = Encoding.UTF8.GetString(document.GetXmpMetadata()!);
        Assert.Contains("<pdfaid:part>2</pdfaid:part>", xmp, StringComparison.Ordinal);
        Assert.Contains("<pdfaid:conformance>B</pdfaid:conformance>", xmp, StringComparison.Ordinal);
        Assert.Throws<ArgumentOutOfRangeException>(() => PdfDocument.Create((PdfConformance)7));
    }

    [Fact]
    public void APdfADocument_SavedWithObjectStreams_KeepsItsMetadataOutsideThem()
    {
        var bytes = Save(Sample(), "pdfa-objstm", new PdfSaveOptions { ObjectStreams = PdfObjectStreams.Always });
        using var reread = PdfDocument.Open(bytes);
        Assert.Contains("pdfaid:part", Encoding.UTF8.GetString(reread.GetXmpMetadata()!), StringComparison.Ordinal);
        Assert.Contains("/Type /Metadata /Subtype /XML", Encoding.Latin1.GetString(bytes), StringComparison.Ordinal);
    }

    [Fact]
    public void APdfADocument_FlattenedRedactedAndDated_StaysIdentified()
    {
        var document = Sample();
        document.Info.Producer = "Thor.Pdf";
        document.Info.ModificationDate = new DateTimeOffset(2026, 11, 28, 16, 0, 0, TimeSpan.Zero);
        document.Form.Flatten();
        document.Redact(0, [new PdfRectangle(70, 755, 120, 780)]);
        using var reread = PdfDocument.Open(Save(document, "pdfa-flattened-redacted"));
        Assert.Null(reread.Resolve(reread.Catalog["AcroForm"]) as PdfDictionary);
        Assert.Equal("Thor.Pdf", reread.Info.Producer);
        Assert.Contains("pdfaid:part", Encoding.UTF8.GetString(reread.GetXmpMetadata()!), StringComparison.Ordinal);
        Assert.Contains("Thor.Pdf</pdf:Producer>", Encoding.UTF8.GetString(reread.GetXmpMetadata()!), StringComparison.Ordinal);
    }

    [Fact]
    public void AnEmptyPdfADocument_HasItsIdentification()
    {
        var document = PdfDocument.Create(PdfConformance.PdfA2b);
        document.AddBlankPage(595, 842);
        using var reread = PdfDocument.Open(Save(document, "pdfa-empty"));
        Assert.Contains("<pdfaid:conformance>B</pdfaid:conformance>", Encoding.UTF8.GetString(reread.GetXmpMetadata()!), StringComparison.Ordinal);
    }

    private static byte[] FakeProfile(string space)
    {
        var profile = new byte[128];
        System.Text.Encoding.ASCII.GetBytes(space).CopyTo(profile, 16);
        "acsp"u8.CopyTo(profile.AsSpan(36));
        return profile;
    }

    [Fact]
    public void ACmykOutputIntent_TakesCmyk_AndRefusesRgb()
    {
        using var document = PdfDocument.Create(PdfConformance.PdfA2b, FakeProfile("CMYK"), "FOGRA39");
        document.AddBlankPage(595, 842);
        using (var canvas = document.DrawOnPage(0))
        {
            canvas.SetFillColor(PdfColor.Cmyk(0, 1, 1, 0)).Rectangle(72, 600, 100, 100).Fill();
            canvas.SetFillColor(PdfColor.Gray(0.5)).Rectangle(200, 600, 100, 100).Fill();
            canvas.DrawImage(PdfImage.FromFile(Fixture("Images", "pil-cmyk.jpg")), 72, 400, 100, 100);
            var error = Assert.Throws<ArgumentException>(() => canvas.SetFillColor(PdfColor.Rgb(1, 0, 0)));
            Assert.Contains("CMYK output intent", error.Message, StringComparison.Ordinal);
            Assert.Throws<ArgumentException>(() => canvas.DrawImage(PdfImage.FromFile(Fixture("Images", "pil-rgb8.png")), 72, 200, 100, 100));
        }

        using var reread = PdfDocument.Open(Save(document, "pdfa-cmyk-intent"));
        var intent = Assert.IsType<PdfDictionary>(reread.Resolve(Assert.Single(Assert.IsType<PdfArray>(reread.Resolve(reread.Catalog["OutputIntents"])))));
        Assert.Equal("FOGRA39", Assert.IsType<PdfString>(intent["OutputConditionIdentifier"]).Text);
        Assert.Equal(4, Assert.IsType<PdfNumber>(Assert.IsType<PdfStream>(reread.Resolve(intent["DestOutputProfile"])).Dictionary["N"]).Value);
    }

    [Fact]
    public void AnOutputIntent_NeedsAnIccProfileOfACmykRgbOrGrayDevice()
    {
        Assert.Throws<ArgumentException>(() => PdfDocument.Create(PdfConformance.PdfA2b, new byte[10], "x"));
        Assert.Throws<ArgumentException>(() => PdfDocument.Create(PdfConformance.PdfA2b, FakeProfile("Lab "), "x"));
        Assert.Throws<ArgumentException>(() => PdfDocument.Create(PdfConformance.PdfA2b, FakeProfile("CMYK"), ""));
        using var gray = PdfDocument.Create(PdfConformance.PdfA3b, FakeProfile("GRAY"), "Dot Gain 20%");
        gray.AddBlankPage(100, 100);
        using var canvas = gray.DrawOnPage(0);
        Assert.Throws<ArgumentException>(() => canvas.SetFillColor(PdfColor.Rgb(1, 0, 0)));
        Assert.Throws<ArgumentException>(() => canvas.SetFillColor(PdfColor.Cmyk(1, 0, 0, 0)));
        canvas.SetFillColor(PdfColor.Gray(0));
    }

    [Fact]
    public void AnOpenedPdfAFile_KeepsItsLevelAndIntent_AndChecksWhatIsDrawn()
    {
        using var cmyk = PdfDocument.Create(PdfConformance.PdfA3u, FakeProfile("CMYK"), "FOGRA39");
        cmyk.AddBlankPage(100, 100);
        using var reread = PdfDocument.Open(Save(cmyk, "pdfa3u-cmyk"));

        Assert.Equal(PdfConformance.PdfA3u, reread.Conformance);
        using (var canvas = reread.DrawOnPage(0))
        {
            canvas.SetFillColor(PdfColor.Cmyk(0, 1, 1, 0));
            Assert.Throws<ArgumentException>(() => canvas.SetFillColor(PdfColor.Rgb(1, 0, 0)));
            Assert.Throws<ArgumentException>(() => canvas.DrawText("x", PdfStandardFont.Helvetica, 12, 10, 10));
        }

        Assert.Throws<InvalidOperationException>(() => reread.Save(new MemoryStream(), new PdfSaveOptions { Encryption = new PdfEncryption("u", "o") }));
        using var again = PdfDocument.Open(Save(reread, "pdfa3u-cmyk-again"));
        var xmp = Encoding.UTF8.GetString(again.GetXmpMetadata()!);
        Assert.Contains("<pdfaid:part>3</pdfaid:part>", xmp, StringComparison.Ordinal);
        Assert.Contains("<pdfaid:conformance>U</pdfaid:conformance>", xmp, StringComparison.Ordinal);
    }

    [Fact]
    public void LevelU_IsWrittenInTheIdentification()
    {
        using var document = PdfDocument.Create(PdfConformance.PdfA2u);
        document.AddBlankPage(595, 842);
        using (var canvas = document.DrawOnPage(0))
        {
            canvas.DrawText("Hello é € Ω 中", Glyf, 18, 72, 760);
        }

        using var reread = PdfDocument.Open(Save(document, "pdfa2u"));
        Assert.Equal(PdfConformance.PdfA2u, reread.Conformance);
        Assert.Throws<InvalidOperationException>(() => reread.AddAttachment("a.txt", [1], "text/plain"));
        using var plain = PdfDocument.Open(Save(PlainPage(), "plain"));
        Assert.Equal(PdfConformance.None, plain.Conformance);
    }

    private static PdfDocument PlainPage()
    {
        var document = PdfDocument.Create();
        document.AddBlankPage(100, 100);
        return document;
    }
}
