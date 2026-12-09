// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Text;
using Thor.Pdf.Document;
using Thor.Pdf.Html;
using Thor.Pdf.Model;

namespace Thor.Pdf.Tests.Html;

/// <summary>A tagged conversion: structure tree, marked content and language.</summary>
public sealed class HtmlTaggingTests
{
    private static PdfDocument Converted(string html, bool tagged)
    {
        using var document = HtmlConverter.Convert(html, new HtmlConversionOptions { Tagged = tagged });
        using var output = new MemoryStream();
        document.Save(output);
        return PdfDocument.Open(output.ToArray());
    }

    [Fact]
    public void ATaggedConversion_HasAStructureTree_OverItsMarkedLines()
    {
        using var document = Converted("<html lang=fr><h1>Titre</h1><p>Un paragraphe.</p><ul><li>Point</li></ul></html>", tagged: true);
        var catalog = document.Catalog;
        Assert.True(((PdfBoolean)((PdfDictionary)document.Resolve(catalog["MarkInfo"]))["Marked"]!).Value);
        Assert.Equal("fr", ((PdfString)catalog["Lang"]!).Text);
        var root = (PdfDictionary)document.Resolve(catalog["StructTreeRoot"]);
        var top = (PdfDictionary)document.Resolve(root["K"]);
        Assert.Equal("Document", ((PdfName)top["S"]!).Value);
        var roles = ((PdfArray)top["K"]!).Select(k => ((PdfName)((PdfDictionary)document.Resolve(k))["S"]!).Value).ToList();
        Assert.Equal(["H1", "P", "LI"], roles);

        var page = (PdfDictionary)document.GetObject(new PdfReference(document.PageObjectNumbers()[0], 0));
        Assert.Equal(0, ((PdfNumber)page["StructParents"]!).Value);
        var contents = document.Resolve(page["Contents"]);
        var parts = contents is PdfArray array ? array.Select(document.Resolve).ToList() : [contents];
        var content = string.Concat(parts.Select(part => Encoding.Latin1.GetString(((PdfStream)part).GetData())));
        Assert.Contains("/H1 <</MCID 0>> BDC", content, StringComparison.Ordinal);
        Assert.Contains("/Artifact BMC", content, StringComparison.Ordinal);
        Assert.Contains("Titre", document.ExtractText(), StringComparison.Ordinal);
    }

    [Fact]
    public void AnUntaggedConversion_HasNoStructure()
    {
        using var document = Converted("<p>Texte</p>", tagged: false);
        Assert.Null(document.Catalog["StructTreeRoot"]);
    }
}
