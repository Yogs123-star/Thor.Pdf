// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Thor.Pdf.Document;
using Thor.Pdf.Drawing;
using Thor.Pdf.Geometry;
using Thor.Pdf.Model;

namespace Thor.Pdf.Tests.Writing;

/// <summary>Bookmarks, links and highlights added and read back; images listed and written as files.</summary>
public sealed class AnnotationTests
{
    private static string Fixture(params string[] parts) => Path.Combine([AppContext.BaseDirectory, "Fixtures", .. parts]);

    private static PdfDocument Reread(PdfDocument document)
    {
        using var output = new MemoryStream();
        document.Save(output);
        return PdfDocument.Open(output.ToArray());
    }

    private static PdfDocument ThreePages()
    {
        var document = PdfDocument.Create();
        for (var i = 0; i < 3; i++)
        {
            document.AddBlankPage(595, 842);
            using var canvas = document.DrawOnPage(i);
            canvas.DrawText($"Chapitre {i + 1}", PdfStandardFont.Helvetica, 14, 72, 760);
        }

        return document;
    }

    [Fact]
    public void Bookmarks_AreAddedAndReadBack_NestedUnderTheirParent()
    {
        using var document = ThreePages();
        var first = document.AddOutlineItem("Un", 0);
        document.AddOutlineItem("Un, section", 1, first);
        document.AddOutlineItem("Deux", 2);

        using var reread = Reread(document);
        var outline = reread.Outline;
        Assert.Equal(["Un", "Deux"], outline.Select(i => i.Title));
        Assert.Equal(0, outline[0].PageIndex);
        Assert.Equal(2, outline[1].PageIndex);
        var child = Assert.Single(outline[0].Children);
        Assert.Equal(("Un, section", 1), (child.Title, child.PageIndex.GetValueOrDefault()));
        var root = Assert.IsType<PdfDictionary>(reread.Resolve(reread.Catalog["Outlines"]));
        Assert.Equal(3, Assert.IsType<PdfNumber>(root["Count"]).Value);

        reread.AddOutlineItem("Trois", 2, reread.Outline[1]);
        using var again = Reread(reread);
        Assert.Equal("Trois", Assert.Single(again.Outline[1].Children).Title);
    }

    [Fact]
    public void Bookmarks_FollowNamedDestinations_AndGoToActions()
    {
        using var document = ThreePages();
        var pages = document.PageObjectNumbers().Select(n => (PdfObject)new PdfReference(n, 0)).ToList();
        var root = new PdfDictionary { ["Type"] = new PdfName("Outlines") };
        var rootRef = document.AddObject(root);
        var named = document.AddObject(new PdfDictionary { ["Title"] = new PdfString("Nommé"), ["Parent"] = rootRef, ["Dest"] = new PdfString("fin") });
        var action = document.AddObject(new PdfDictionary
        {
            ["Title"] = new PdfString("Action"),
            ["Parent"] = rootRef,
            ["A"] = new PdfDictionary { ["S"] = new PdfName("GoTo"), ["D"] = new PdfArray([pages[1], new PdfName("Fit")]) },
            ["Prev"] = named,
        });
        ((PdfDictionary)document.Resolve(named))["Next"] = action;
        root["First"] = named;
        root["Last"] = action;
        document.Catalog["Outlines"] = rootRef;
        document.Catalog["Names"] = new PdfDictionary { ["Dests"] = new PdfDictionary { ["Names"] = new PdfArray([new PdfString("fin"), new PdfArray([pages[2], new PdfName("Fit")])]) } };

        using var reread = Reread(document);
        Assert.Equal([("Nommé", 2), ("Action", 1)], reread.Outline.Select(i => (i.Title, i.PageIndex.GetValueOrDefault(-1))));
    }

    [Fact]
    public void Links_ToAnAddressAndToAPage_AreReadBack()
    {
        using var document = ThreePages();
        document.AddLink(0, new PdfRectangle(72, 750, 200, 775), "https://example.org/aide");
        document.AddLink(0, new PdfRectangle(72, 700, 200, 725), 2);
        Assert.Equal(2, document.Pages[0].Links.Count);

        using var reread = Reread(document);
        var links = reread.Pages[0].Links;
        Assert.Equal("https://example.org/aide", links[0].Uri);
        Assert.Equal(new PdfRectangle(72, 750, 200, 775), links[0].Rectangle);
        Assert.Null(links[0].PageIndex);
        Assert.Equal(2, links[1].PageIndex);
        Assert.Empty(reread.Pages[1].Links);
        Assert.Throws<ArgumentOutOfRangeException>(() => reread.AddLink(0, new PdfRectangle(0, 0, 10, 10), 3));
        Assert.Throws<ArgumentException>(() => reread.AddLink(0, new PdfRectangle(0, 0, 0, 10), "x"));
    }

    [Fact]
    public void AHighlight_CoversWhatASearchFound_WithAnAppearance()
    {
        using var document = PdfDocument.Open(Fixture("edge-invoice.pdf"));
        var hit = document.Search("Facture").First();
        document.AddHighlight(hit.PageNumber - 1, hit.Quads, note: "À vérifier");

        using var reread = Reread(document);
        var page = Assert.IsType<PdfDictionary>(reread.GetObject(new PdfReference(reread.PageObjectNumbers()[0], 0)));
        var highlight = Assert.IsType<PdfArray>(reread.Resolve(page["Annots"])).Select(reread.Resolve).OfType<PdfDictionary>()
            .Single(a => a["Subtype"] is PdfName { Value: "Highlight" });
        Assert.Equal(8, Assert.IsType<PdfArray>(highlight["QuadPoints"]).Count);
        Assert.Equal("À vérifier", Assert.IsType<PdfString>(highlight["Contents"]).Text);
        var appearance = Assert.IsType<PdfStream>(reread.Resolve(Assert.IsType<PdfDictionary>(highlight["AP"])["N"]));
        Assert.Contains(" rg", System.Text.Encoding.ASCII.GetString(appearance.GetData()), StringComparison.Ordinal);
        Assert.Contains("Facture", reread.ExtractText(), StringComparison.Ordinal);
    }

    [Fact]
    public void MarkupNotesAndInk_AreAddedWithTheirAppearances()
    {
        using var document = PdfDocument.Open(Fixture("edge-invoice.pdf"));
        var quads = document.Search("Facture").First().Quads;
        document.AddUnderline(0, quads);
        document.AddStrikeOut(0, quads, PdfColor.Gray(0.2), "barré");
        document.AddSquiggly(0, quads, PdfColor.Cmyk(0, 1, 0, 0));
        document.AddNote(0, new PdfPoint(500, 800), "Relire ce total");
        document.AddInk(0, [[new PdfPoint(100, 100), new PdfPoint(150, 120), new PdfPoint(200, 100)], [new PdfPoint(120, 90)]], width: 2);
        Assert.Throws<ArgumentException>(() => document.AddUnderline(0, []));
        Assert.Throws<ArgumentException>(() => document.AddInk(0, [[]]));
        Assert.Throws<ArgumentOutOfRangeException>(() => document.AddInk(0, [[new PdfPoint(1, 1)]], width: 0));
        Assert.Throws<ArgumentException>(() => document.AddNote(0, new PdfPoint(double.NaN, 0), "x"));

        using var reread = Reread(document);
        var page = Assert.IsType<PdfDictionary>(reread.GetObject(new PdfReference(reread.PageObjectNumbers()[0], 0)));
        var annotations = Assert.IsType<PdfArray>(reread.Resolve(page["Annots"])).Select(reread.Resolve).OfType<PdfDictionary>()
            .ToDictionary(a => ((PdfName)a["Subtype"]!).Value, a => a);
        string Appearance(string subtype) =>
            System.Text.Encoding.ASCII.GetString(Assert.IsType<PdfStream>(reread.Resolve(Assert.IsType<PdfDictionary>(annotations[subtype]["AP"])["N"])).GetData());

        Assert.Contains(" RG", Appearance("Underline"), StringComparison.Ordinal);
        Assert.Contains(" G", Appearance("StrikeOut"), StringComparison.Ordinal);
        Assert.Equal("barré", Assert.IsType<PdfString>(annotations["StrikeOut"]["Contents"]).Text);
        Assert.Contains(" K", Appearance("Squiggly"), StringComparison.Ordinal);
        Assert.Equal(8, Assert.IsType<PdfArray>(annotations["Squiggly"]["QuadPoints"]).Count);
        Assert.Equal("Relire ce total", Assert.IsType<PdfString>(annotations["Text"]["Contents"]).Text);
        Assert.Equal("Comment", Assert.IsType<PdfName>(annotations["Text"]["Name"]).Value);
        Assert.Equal(new[] { 500.0, 780, 520, 800 }, Assert.IsType<PdfArray>(annotations["Text"]["Rect"]).Cast<PdfNumber>().Select(n => n.Value));
        var ink = Assert.IsType<PdfArray>(annotations["Ink"]["InkList"]);
        Assert.Equal([6, 2], ink.Cast<PdfArray>().Select(stroke => stroke.Count));
        Assert.Contains("2 w 1 J 1 j", Appearance("Ink"), StringComparison.Ordinal);
        Assert.Equal(new[] { 98.0, 88, 202, 122 }, Assert.IsType<PdfArray>(annotations["Ink"]["Rect"]).Cast<PdfNumber>().Select(n => n.Value));
    }

    [Fact]
    public void Images_AreListedWithTheirPlacement_AndWrittenAsFiles()
    {
        using var document = PdfDocument.Create();
        document.AddBlankPage(595, 842);
        using (var canvas = document.DrawOnPage(0))
        {
            canvas.DrawImage(PdfImage.FromFile(Fixture("Images", "pil-rgb-progressive.jpg")), 72, 600, 120, 80);
            canvas.DrawImage(PdfImage.FromFile(Fixture("Images", "pil-rgb8.png")), 250, 600, 100, 100);
            canvas.DrawImage(PdfImage.FromFile(Fixture("Images", "pil-gray16.png")), 400, 600, 50, 50);
            canvas.DrawImage(PdfImage.FromFile(Fixture("Images", "pil-p8-trns.png")), 72, 400, 50, 50);
        }

        using var reread = Reread(document);
        var images = reread.Pages[0].GetImages();
        Assert.Equal(4, images.Count);
        Assert.Equal("jpg", images[0].FileExtension);
        Assert.Equal(new PdfRectangle(72, 600, 192, 680), Round(images[0].Bounds));
        Assert.Equal([0xFF, 0xD8], images[0].ToFile()[..2]);
        foreach (var image in images.Skip(1))
        {
            Assert.Equal("png", image.FileExtension);
            var png = image.ToFile();
            var decoded = PdfImage.FromBytes(png); // Read back by the library's own PNG reader.
            Assert.Equal((image.Width, image.Height), (decoded.Width, decoded.Height));
        }

        Assert.Equal(new PdfRectangle(250, 600, 350, 700), Round(images[1].Bounds));
    }

    [Fact]
    public void FlatteningAnnotations_DrawsThemOnTheirPage_AndKeepsLinksAndFields()
    {
        using var built = ThreePages();
        built.AddLink(0, new PdfRectangle(72, 700, 200, 725), "https://example.org/aide");
        built.AddInk(0, [[new PdfPoint(100, 100), new PdfPoint(200, 150)]], note: "Signé");
        built.AddHighlight(1, [new PdfQuad(new PdfPoint(72, 760), new PdfPoint(200, 760), new PdfPoint(200, 775), new PdfPoint(72, 775))], note: "À revoir");
        built.Form.AddTextField(0, "nom", new PdfRectangle(300, 600, 450, 620), "Durand");
        using var document = Reread(built);

        // A free text whose appearance, typed by no /Subtype, is turned a quarter by its /Matrix.
        var appearance = new PdfStream();
        appearance.SetData("BT /F1 12 Tf 2 2 Td (Bonjour) Tj ET"u8, compress: false);
        appearance.Dictionary["BBox"] = new PdfArray([new PdfNumber(0), new PdfNumber(0), new PdfNumber(80), new PdfNumber(20)]);
        appearance.Dictionary["Matrix"] = new PdfArray([new PdfNumber(0), new PdfNumber(1), new PdfNumber(-1), new PdfNumber(0), new PdfNumber(0), new PdfNumber(0)]);
        var font = new PdfDictionary { ["Type"] = new PdfName("Font"), ["Subtype"] = new PdfName("Type1"), ["BaseFont"] = new PdfName("Helvetica") };
        appearance.Dictionary["Resources"] = new PdfDictionary { ["Font"] = new PdfDictionary { ["F1"] = font } };
        var form = document.AddObject(appearance);
        var freeText = new PdfDictionary
        {
            ["Type"] = new PdfName("Annot"),
            ["Subtype"] = new PdfName("FreeText"),
            ["Rect"] = new PdfArray([new PdfNumber(400), new PdfNumber(300), new PdfNumber(420), new PdfNumber(380)]),
            ["DA"] = new PdfString("/Helv 12 Tf 0 g"),
            ["AP"] = new PdfDictionary { ["N"] = form },
        };
        var page = Page(document, 0);
        page["Annots"] = new PdfArray([.. (PdfArray)document.Resolve(page["Annots"]), document.AddObject(freeText)]);

        document.FlattenAnnotations();
        Assert.Equal(new PdfName("Form"), appearance.Dictionary["Subtype"]);
        Assert.Equal(new PdfName("XObject"), appearance.Dictionary["Type"]);

        using var reread = Reread(document);
        string[] Subtypes(int index) => reread.Resolve(Page(reread, index)["Annots"]) is PdfArray annots
            ? [.. annots.Select(a => ((PdfName)((PdfDictionary)reread.Resolve(a))["Subtype"]!).Value).Order()]
            : [];
        Assert.Equal(["Link", "Widget"], Subtypes(0));
        Assert.Empty(Subtypes(1));
        Assert.Equal("Durand", Assert.Single(reread.Form.Fields).Value);
        Assert.Contains("Bonjour", reread.Pages[0].ExtractText(), StringComparison.Ordinal);

        // The turned box spans x -20..0, y 0..80: moved, unscaled, onto the 20 x 80 rectangle.
        Assert.Contains("1 0 0 1 420 300 cm", Content(reread, 0), StringComparison.Ordinal);
        Assert.Contains(" Do", Content(reread, 1), StringComparison.Ordinal);
    }

    private static string Content(PdfDocument document, int index) => document.Resolve(Page(document, index)["Contents"]) switch
    {
        PdfArray parts => string.Concat(parts.Select(part => System.Text.Encoding.ASCII.GetString(((PdfStream)document.Resolve(part)).GetData()))),
        PdfStream stream => System.Text.Encoding.ASCII.GetString(stream.GetData()),
        _ => string.Empty,
    };

    private static PdfDictionary Page(PdfDocument document, int index) =>
        (PdfDictionary)document.Resolve(((PdfArray)document.Resolve(((PdfDictionary)document.Resolve(document.Catalog["Pages"]))["Kids"]))[index]);

    private static PdfRectangle Round(PdfRectangle r) => new(Math.Round(r.Left, 3), Math.Round(r.Bottom, 3), Math.Round(r.Right, 3), Math.Round(r.Top, 3));

    [Fact]
    public void ALongTable_GoesOnToNewPages_ItsHeaderRepeated()
    {
        using var document = PdfDocument.Create();
        document.AddBlankPage(595, 842);
        document.AddBlankPage(595, 842); // A page after: the table's pages go before it.
        var rows = new List<IReadOnlyList<string>> { new[] { "Référence", "Libellé" } };
        rows.AddRange(Enumerable.Range(1, 120).Select(i => (IReadOnlyList<string>)[$"REF-{i:D3}", $"Ligne {i}"]));

        var end = document.DrawTable(0, rows, [150, 300], PdfStandardFont.Helvetica, 10, 72, 770, bottom: 72);

        Assert.True(end.PageIndex >= 2, $"ended on page {end.PageIndex}");
        Assert.Equal(end.PageIndex + 2, document.Pages.Count);
        using var reread = Reread(document);
        for (var page = 0; page <= end.PageIndex; page++)
        {
            var text = reread.Pages[page].ExtractText();
            Assert.StartsWith("Référence", text.TrimStart(), StringComparison.Ordinal);
        }

        Assert.Contains("REF-120", reread.Pages[end.PageIndex].ExtractText(), StringComparison.Ordinal);
        Assert.Empty(reread.Pages[end.PageIndex + 1].ExtractText().Trim());
        Assert.True(end.Bottom > 72);
    }
}
