// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Text;
using Thor.Pdf.Document;
using Thor.Pdf.Drawing;
using Thor.Pdf.Model;

namespace Thor.Pdf.Tests.Writing;

/// <summary>
/// Embedded files: added and read back, kept by saves, and PDF/A-3b with an associated file (Factur-X).
/// Set THORPDF_PDFA_DIR to also write the PDF/A-3b sample there, for veraPDF.
/// </summary>
public sealed class AttachmentTests
{
    private static readonly byte[] Xml = Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?><Invoice><ID>F-2026-117</ID></Invoice>");

    private static string Fixture(params string[] parts) => Path.Combine([AppContext.BaseDirectory, "Fixtures", .. parts]);

    private static PdfDocument Reread(PdfDocument document, PdfSaveOptions? options = null)
    {
        using var output = new MemoryStream();
        document.Save(output, options);
        return PdfDocument.Open(output.ToArray());
    }

    [Fact]
    public void AnAttachment_IsReadBackWithItsDataAndProperties()
    {
        using var document = PdfDocument.Create();
        document.AddBlankPage(595, 842);
        var added = document.AddAttachment("factur-x.xml", Xml, "text/xml", "Factur-X invoice", PdfAttachmentRelationship.Alternative);
        Assert.Equal("factur-x.xml", added.Name);

        using var reread = Reread(document);
        var attachment = Assert.Single(reread.Attachments);
        Assert.Equal("factur-x.xml", attachment.Name);
        Assert.Equal("text/xml", attachment.MimeType);
        Assert.Equal("Factur-X invoice", attachment.Description);
        Assert.Equal(PdfAttachmentRelationship.Alternative, attachment.Relationship);
        Assert.Equal(Xml, attachment.GetData());
    }

    [Fact]
    public void Attachments_AreListedInNameOrder_AndAddedToAnOpenedFile()
    {
        using var opened = PdfDocument.Open(Fixture("edge-invoice.pdf"));
        Assert.Empty(opened.Attachments);
        opened.AddAttachment("b.txt", "second"u8.ToArray());
        opened.AddAttachment("a.txt", "first"u8.ToArray());

        using var reread = Reread(opened);
        Assert.Equal(["a.txt", "b.txt"], reread.Attachments.Select(a => a.Name));
        Assert.Equal("first"u8.ToArray(), reread.Attachments[0].GetData());
        Assert.Null(reread.Attachments[0].MimeType);
        Assert.Equal(PdfAttachmentRelationship.Unspecified, reread.Attachments[0].Relationship);
        Assert.Contains("Facture", reread.ExtractText(), StringComparison.Ordinal);
    }

    [Fact]
    public void AnAttachment_SurvivesAnIncrementalSaveAndASecondAddition()
    {
        using var document = PdfDocument.Create();
        document.AddBlankPage(595, 842);
        document.AddAttachment("one.txt", "1"u8.ToArray());
        using var first = Reread(document);
        first.AddAttachment("two.txt", "2"u8.ToArray());

        using var reread = Reread(first, new PdfSaveOptions { Incremental = true });
        Assert.Equal(["one.txt", "two.txt"], reread.Attachments.Select(a => a.Name));
        Assert.Equal("2"u8.ToArray(), reread.Attachments[1].GetData());
    }

    [Fact]
    public void AnAttachment_WithTheNameOfAnother_ReplacesIt()
    {
        using var document = PdfDocument.Create();
        document.AddBlankPage(595, 842);
        document.AddAttachment("data.txt", "old"u8.ToArray());
        document.AddAttachment("data.txt", "new"u8.ToArray());

        using var reread = Reread(document);
        Assert.Equal("new"u8.ToArray(), Assert.Single(reread.Attachments).GetData());
    }

    [Fact]
    public void AnAttachment_IsReadFromATreeWithKids()
    {
        using var document = PdfDocument.Create();
        document.AddBlankPage(595, 842);
        PdfReference Spec(string name, string text)
        {
            var file = new PdfStream();
            file.Dictionary["Type"] = new PdfName("EmbeddedFile");
            file.SetData(Encoding.ASCII.GetBytes(text));
            return document.AddObject(new PdfDictionary
            {
                ["Type"] = new PdfName("Filespec"),
                ["F"] = new PdfString(name),
                ["EF"] = new PdfDictionary { ["F"] = document.AddObject(file) },
            });
        }

        var kid = document.AddObject(new PdfDictionary
        {
            ["Limits"] = new PdfArray([new PdfString("x.txt"), new PdfString("y.txt")]),
            ["Names"] = new PdfArray([new PdfString("x.txt"), Spec("x.txt", "X"), new PdfString("y.txt"), Spec("y.txt", "Y")]),
        });
        document.Catalog["Names"] = new PdfDictionary { ["EmbeddedFiles"] = new PdfDictionary { ["Kids"] = new PdfArray([kid]) } };
        document.AddAttachment("z.txt", "Z"u8.ToArray());

        using var reread = Reread(document);
        Assert.Equal(["x.txt", "y.txt", "z.txt"], reread.Attachments.Select(a => a.Name));
        Assert.Equal("Y"u8.ToArray(), reread.Attachments[1].GetData());
    }

    [Fact]
    public void AnAttachment_NeedsAName()
    {
        using var document = PdfDocument.Create();
        Assert.Throws<ArgumentException>(() => document.AddAttachment("", Xml));
    }

    [Fact]
    public void APdfA2bDocument_RefusesAttachments()
    {
        using var document = PdfDocument.Create(PdfConformance.PdfA2b);
        var error = Assert.Throws<InvalidOperationException>(() => document.AddAttachment("factur-x.xml", Xml));
        Assert.Contains("PdfA3b", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void APdfA3bDocument_CarriesItsIdentification_AndItsAssociatedFile()
    {
        using var document = PdfDocument.Create(PdfConformance.PdfA3b);
        document.Info.Title = "Facture F-2026-117";
        document.AddBlankPage(595, 842);
        using (var canvas = document.DrawOnPage(0))
        {
            canvas.DrawText("Facture F-2026-117", PdfEmbeddedFont.FromFile(Fixture("Fonts", "test-glyf.ttf")), 18, 72, 760);
        }

        document.AddAttachment("factur-x.xml", Xml, "text/xml", "Factur-X", PdfAttachmentRelationship.Alternative);
        using var output = new MemoryStream();
        document.Save(output);
        if (Environment.GetEnvironmentVariable("THORPDF_PDFA_DIR") is { Length: > 0 } folder)
        {
            File.WriteAllBytes(Path.Combine(folder, "pdfa3-facturx.pdf"), output.ToArray());
        }

        using var reread = PdfDocument.Open(output.ToArray());
        var xmp = Encoding.UTF8.GetString(reread.GetXmpMetadata()!);
        Assert.Contains("<pdfaid:part>3</pdfaid:part>", xmp, StringComparison.Ordinal);
        Assert.Contains("<pdfaid:conformance>B</pdfaid:conformance>", xmp, StringComparison.Ordinal);

        // ISO 19005-3, 6.8: each embedded file is associated (/AF) and says how (/AFRelationship), with its MIME type and date.
        var associated = Assert.IsType<PdfArray>(reread.Resolve(reread.Catalog["AF"]));
        var spec = Assert.IsType<PdfDictionary>(reread.Resolve(Assert.Single(associated)));
        Assert.Equal("Alternative", Assert.IsType<PdfName>(spec["AFRelationship"]).Value);
        Assert.Equal("factur-x.xml", Assert.IsType<PdfString>(reread.Resolve(spec["UF"])).Text);
        var file = Assert.IsType<PdfStream>(reread.Resolve(Assert.IsType<PdfDictionary>(reread.Resolve(spec["EF"]))["F"]));
        Assert.Equal("text/xml", Assert.IsType<PdfName>(file.Dictionary["Subtype"]).Value);
        Assert.IsType<PdfString>(reread.Resolve(Assert.IsType<PdfDictionary>(reread.Resolve(file.Dictionary["Params"]))["ModDate"]));
    }

    [Fact]
    public void APdfA3bDocument_RefusesWhatPdfA2bRefuses()
    {
        using var document = PdfDocument.Create(PdfConformance.PdfA3b);
        document.AddBlankPage(595, 842);
        using var canvas = document.DrawOnPage(0);
        Assert.Throws<ArgumentException>(() => canvas.DrawText("x", PdfStandardFont.Helvetica, 12, 72, 760));
        Assert.Throws<ArgumentException>(() => canvas.SetFillColor(PdfColor.Cmyk(0, 0, 0, 1)));
    }
}
