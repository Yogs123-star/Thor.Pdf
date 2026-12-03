// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Diagnostics;
using System.Text;
using Thor.Pdf.Document;
using Thor.Pdf.Objects;
using Thor.Pdf.Parsing;
using Thor.Pdf.Tests.TestSupport;
using static Thor.Pdf.Tests.TestSupport.TestDocuments;

namespace Thor.Pdf.Tests.Parsing;

/// <summary>Files whose cross-reference data is lost are rebuilt from a scan, which parses only the objects it needs.</summary>
public sealed class RecoveryTests
{
    [Fact]
    public void ObjectStreams_AreFoundWithoutTheirXrefStream()
    {
        var bytes = Create([TextAt(72, 700, "One"), TextAt(72, 700, "Two"), TextAt(72, 700, "Three")], style: XrefStyle.StreamWithObjectStreams, compress: true);

        using var document = PdfDocument.Open(WithoutXref(bytes));
        Assert.True(document.WasRepaired);
        Assert.Equal(3, document.Pages.Count);
        Assert.Equal("Two", document.Pages[1].ExtractText());
    }

    [Fact]
    public void AnXrefStreamAtAWrongOffset_StillGivesTheTrailer()
    {
        var text = Encoding.Latin1.GetString(Create([TextAt(72, 700, "Found")], style: XrefStyle.StreamWithObjectStreams, compress: true));
        var broken = text[..text.LastIndexOf("startxref", StringComparison.Ordinal)] + "startxref\n999999\n%%EOF\n";

        using var document = PdfDocument.Open(Encoding.Latin1.GetBytes(broken));
        Assert.True(document.WasRepaired);
        Assert.Equal("Found", document.Pages[0].ExtractText());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WithoutATrailer_TheFirstCatalogOfTheFileIsUsed(bool objectStreams)
    {
        var style = Style(objectStreams);
        var builder = new TestPdfBuilder();
        var font = $"<< /F1 {builder.Add(MonoFont())} 0 R >>";
        CreatePages(builder, font, [TextAt(72, 700, "First tree")], style);
        var bytes = CreatePages(builder, font, [TextAt(72, 700, "Second tree")], style);

        using var document = PdfDocument.Open(WithoutXref(bytes));
        Assert.Equal("First tree", document.ExtractText());
    }

    [Fact]
    public void TextThatNamesACatalogOrAnObjectStream_IsNotTakenForOne()
    {
        var builder = new TestPdfBuilder();
        var font = $"<< /F1 {builder.Add(MonoFont())} 0 R >>";
        builder.Add("<< /Type /Annot /Subtype /Text /Contents (/Type /Catalog) >>");
        var bytes = CreatePages(builder, font, [TextAt(72, 700, "/Catalog /ObjStm /XRef")], XrefStyle.StreamWithObjectStreams);

        using var document = PdfDocument.Open(WithoutXref(bytes));
        Assert.True(document.WasRepaired);
        Assert.Equal("/Catalog /ObjStm /XRef", document.Pages[0].ExtractText());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACatalogTypeWrittenWithEscapes_IsStillFound(bool objectStreams)
    {
        var builder = new TestPdfBuilder();
        var font = builder.Add(MonoFont());
        var content = builder.AddStream(TextAt(72, 700, "Escaped"));
        var pages = builder.Reserve();
        var page = builder.Add($"<< /Type /Page /Parent {pages} 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 {font} 0 R >> >> /Contents {content} 0 R >>");
        builder.Set(pages, $"<< /Type /Pages /Kids [{page} 0 R] /Count 1 >>");
        var catalog = builder.Add($"<< /Type /Cat#61log /Pages {pages} 0 R >>");

        using var document = PdfDocument.Open(WithoutXref(builder.Build(catalog, Style(objectStreams))));
        Assert.Equal("Escaped", document.Pages[0].ExtractText());
    }

    [Fact]
    public void AnObjectStreamTypeWrittenWithEscapes_IsStillRead()
    {
        var text = Encoding.Latin1.GetString(WithoutXref(Create([TextAt(72, 700, "Escaped stream")], style: XrefStyle.StreamWithObjectStreams, compress: true)));

        using var document = PdfDocument.Open(Encoding.Latin1.GetBytes(text.Replace("/Type /ObjStm", "/Type /Obj#53tm", StringComparison.Ordinal)));
        Assert.Equal("Escaped stream", document.Pages[0].ExtractText());
    }

    [Fact]
    public void PagesInAnObjectStreamWrittenWithEscapes_AreFoundWhenFirstAskedFor()
    {
        var builder = new TestPdfBuilder();
        var font = builder.Add(MonoFont());
        var content = builder.AddStream(TextAt(72, 700, "Found late"));
        var pages = builder.Reserve();
        var page = builder.Add($"<< /Type /Page /Parent {pages} 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 {font} 0 R >> >> /Contents {content} 0 R >>");
        builder.Set(pages, $"<< /Type /Pages /Kids [{page} 0 R] /Count 1 >>");
        var catalog = builder.Add($"<< /Type /Catalog /Pages {pages} 0 R >>");
        var text = Encoding.Latin1.GetString(WithoutXref(builder.Build(catalog, XrefStyle.StreamWithObjectStreams)));

        // A plain copy of the catalog, as an update writes it: recovery finds it, but not the pages it points to.
        var damaged = text.Replace("/Type /ObjStm", "/Type /Obj#53tm", StringComparison.Ordinal) + $"{catalog} 0 obj\n<< /Type /Catalog /Pages {pages} 0 R >>\nendobj\n";

        using var document = PdfDocument.Open(Encoding.Latin1.GetBytes(damaged));
        Assert.Equal("Found late", document.Pages[0].ExtractText());
    }

    [Fact]
    public void AMissingObject_HasEveryObjectCheckedOnce_AndAnUnreadableOneDoesNotFailTheLookup()
    {
        var builder = new TestPdfBuilder();
        var font = $"<< /F1 {builder.Add(MonoFont())} 0 R >>";
        builder.AddStream("x", "/Type /Obj#53tm /N 1 /First 0 /Filter /NoSuchDecode");
        var bytes = CreatePages(builder, font, [TextAt(72, 700, "Readable")]);

        using var document = PdfDocument.Open(WithoutXref(bytes));
        Assert.Equal("Readable", document.Pages[0].ExtractText());
        var beforeCheck = document.Reader.LoadedObjectCount;
        Assert.Same(PdfNull.Instance, document.Reader.GetObject(999));
        var afterCheck = document.Reader.LoadedObjectCount;
        Assert.Same(PdfNull.Instance, document.Reader.GetObject(998));
        Assert.True(afterCheck > beforeCheck + 1, "The first missing object should have every object checked.");
        Assert.Equal(afterCheck + 1, document.Reader.LoadedObjectCount); // only 998 itself, kept as null

    }

    [Fact]
    public void OpeningARepairedFile_ParsesOnlyTheObjectsTheFirstPageNeeds()
    {
        var pages = Enumerable.Range(1, 300).Select(i => TextAt(72, 700, $"Page {i}")).ToList();
        var bytes = Create(pages, style: XrefStyle.StreamWithObjectStreams, compress: true);

        using var document = PdfDocument.Open(WithoutXref(bytes));
        Assert.True(document.WasRepaired);
        Assert.Equal("Page 1", document.Pages[0].ExtractText());
        Assert.InRange(document.Reader.LoadedObjectCount, 1, 20);
    }

    [Fact]
    public void AKeyword_BelongsToEveryObjectThatStartsLastAtOrBeforeIt()
    {
        var data = "/A    /A    /B      /C"u8;
        var objects = new ObjectStarts([12, 4, 12, 18], [3, 1, 2, 4]);

        Assert.Equal([1], objects.Holding(data, "/A"u8.ToArray()).Order());
        Assert.Equal([2, 3], objects.Holding(data, "/B"u8.ToArray()).Order());
        Assert.Equal([1, 4], objects.Holding(data, "/A"u8.ToArray(), "/C"u8.ToArray()).Order());
        Assert.Empty(objects.Holding(data, "/D"u8.ToArray()));
    }

    [Fact]
    public void ManyKeywordsInObjectsThatAllStartTogether_AreReadQuickly()
    {
        const int Count = 50_000;
        var data = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("/K ", Count)));
        var objects = new ObjectStarts(new long[Count], [.. Enumerable.Range(1, Count)]);

        var watch = Stopwatch.StartNew();
        Assert.Equal(Count, objects.Holding(data, "/K"u8.ToArray()).Count);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"Finding the owners took {watch.Elapsed}.");
    }

    private static XrefStyle Style(bool objectStreams) => objectStreams ? XrefStyle.StreamWithObjectStreams : XrefStyle.Classic;

    /// <summary>Cuts the file where its xref table or xref stream starts, as a truncated download does.</summary>
    private static byte[] WithoutXref(byte[] bytes)
    {
        var text = Encoding.Latin1.GetString(bytes);
        var xrefStream = text.LastIndexOf("<< /Type /XRef", StringComparison.Ordinal);
        var cut = xrefStream >= 0
            ? text.LastIndexOf('\n', text.LastIndexOf(" 0 obj", xrefStream, StringComparison.Ordinal)) + 1
            : text.LastIndexOf("\nxref\n", StringComparison.Ordinal) + 1;
        return Encoding.Latin1.GetBytes(text[..cut]);
    }
}
