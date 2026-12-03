// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Text;
using Thor.Pdf.Document;
using Thor.Pdf.Tests.TestSupport;

namespace Thor.Pdf.Tests.Parsing;

public sealed class PdfFileReaderTests
{
    private static readonly string HelloPage = TestDocuments.TextAt(72, 700, "Hello Thor.Pdf");

    [Fact]
    public void Open_ReadsClassicXrefTable()
    {
        using var document = PdfDocument.Open(TestDocuments.Create([HelloPage, TestDocuments.TextAt(72, 700, "Second page")]));
        Assert.Equal("1.7", document.Version);
        Assert.Equal(2, document.Pages.Count);
        Assert.False(document.WasRepaired);
        Assert.Equal("Second page", document.Pages[1].ExtractText());
    }

    [Fact]
    public void Open_ReadsXrefStreamWithObjectStreamsAndPredictor()
    {
        using var document = PdfDocument.Open(TestDocuments.Create([HelloPage], style: XrefStyle.StreamWithObjectStreams, compress: true));
        Assert.False(document.WasRepaired);
        Assert.Equal("Hello Thor.Pdf", document.Pages[0].ExtractText());
    }

    [Fact]
    public void Open_FollowsIncrementalUpdates()
    {
        var builder = new TestPdfBuilder();
        var font = builder.Add(TestDocuments.MonoFont());
        var content = builder.AddStream(TestDocuments.TextAt(72, 700, "Original"));
        var page = builder.Add($"<< /Type /Page /Parent 4 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 {font} 0 R >> >> /Contents {content} 0 R >>");
        var pages = builder.Add($"<< /Type /Pages /Kids [{page} 0 R] /Count 1 >>");
        var catalog = builder.Add($"<< /Type /Catalog /Pages {pages} 0 R >>");
        var original = builder.Build(catalog);
        var updatedText = TestDocuments.TextAt(72, 700, "Updated");
        var updated = TestPdfBuilder.AppendUpdate(original, catalog, 6, new Dictionary<int, string>
        {
            [content] = $"<< /Length {updatedText.Length} >>\nstream\n{updatedText}\nendstream",
        });

        using var document = PdfDocument.Open(updated);
        Assert.Equal("Updated", document.Pages[0].ExtractText());
    }

    [Fact]
    public void Open_ReadsPrevZeroAsTheEndOfTheChain()
    {
        // Seen in 90 files of one producer: a single xref table whose trailer says /Prev 0, where the header is.
        var text = Encoding.Latin1.GetString(TestDocuments.Create([HelloPage]));
        var withPrevZero = Encoding.Latin1.GetBytes(text.Replace("trailer\n<< ", "trailer\n<< /Prev 0 ", StringComparison.Ordinal));

        using var document = PdfDocument.Open(withPrevZero);
        Assert.False(document.WasRepaired);
        Assert.Equal("Hello Thor.Pdf", document.Pages[0].ExtractText());
    }

    [Fact]
    public void Open_RepairsDocumentWithBrokenXrefOffsets()
    {
        var bytes = TestDocuments.Create([HelloPage]);
        var text = Encoding.Latin1.GetString(bytes);
        var start = text.LastIndexOf("startxref", StringComparison.Ordinal);
        var broken = Encoding.Latin1.GetBytes(text[..start] + "startxref\n999999\n%%EOF\n");

        using var document = PdfDocument.Open(broken);
        Assert.True(document.WasRepaired);
        Assert.Equal("Hello Thor.Pdf", document.Pages[0].ExtractText());
    }

    [Fact]
    public void Open_RepairsDocumentWithoutAnyXref()
    {
        var text = Encoding.Latin1.GetString(TestDocuments.Create([HelloPage]));
        var truncated = Encoding.Latin1.GetBytes(text[..text.IndexOf("xref", StringComparison.Ordinal)]);

        using var document = PdfDocument.Open(truncated);
        Assert.True(document.WasRepaired);
        Assert.Equal("Hello Thor.Pdf", document.Pages[0].ExtractText());
    }

    [Fact]
    public void Open_ToleratesBytesBeforeTheHeader()
    {
        var bytes = TestDocuments.Create([HelloPage]);
        byte[] withJunk = [.. "JUNK-JUNK\n"u8.ToArray(), .. bytes];
        using var document = PdfDocument.Open(withJunk);
        Assert.Equal("Hello Thor.Pdf", document.Pages[0].ExtractText());
    }

    [Fact]
    public void Open_RejectsDataWithoutPdfHeader()
    {
        Assert.Throws<PdfParseException>(() => PdfDocument.Open("not a pdf"u8.ToArray()));
    }

    [Fact]
    public async Task OpenAsync_ReadsFilesAndStreams()
    {
        var path = Path.Combine(Path.GetTempPath(), $"thorpdf-{Guid.NewGuid():N}.pdf");
        await File.WriteAllBytesAsync(path, TestDocuments.Create([HelloPage]));
        try
        {
            using var fromFile = await PdfDocument.OpenAsync(path);
            Assert.Equal("Hello Thor.Pdf", fromFile.Pages[0].ExtractText());
            await using var stream = File.OpenRead(path);
            using var fromStream = await PdfDocument.OpenAsync(stream);
            Assert.Single(fromStream.Pages);
            using var synchronous = PdfDocument.Open(path);
            Assert.Single(synchronous.Pages);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Dispose_PreventsFurtherReads()
    {
        var document = TestDocuments.Open(HelloPage);
        var page = document.Pages[0];
        document.Dispose();
        Assert.Throws<ObjectDisposedException>(() => document.Pages);
        Assert.Throws<ObjectDisposedException>(() => page.GetText());
    }

    [Fact]
    public void Pages_InheritAttributesFromThePageTree()
    {
        var builder = new TestPdfBuilder();
        var font = builder.Add(TestDocuments.MonoFont());
        var content = builder.AddStream(TestDocuments.TextAt(10, 10, "Inherited"));
        var page = builder.Add($"<< /Type /Page /Parent 5 0 R /Contents {content} 0 R >>");
        var middle = builder.Add($"<< /Type /Pages /Parent 5 0 R /Kids [{page} 0 R] /Count 1 /Rotate 90 >>");
        var root = builder.Add($"<< /Type /Pages /Kids [{middle} 0 R] /Count 1 /MediaBox [0 0 300 400] /Resources << /Font << /F1 {font} 0 R >> >> >>");
        var catalog = builder.Add($"<< /Type /Catalog /Pages {root} 0 R >>");

        using var document = PdfDocument.Open(builder.Build(catalog));
        var only = Assert.Single(document.Pages);
        Assert.Equal(300, only.MediaBox.Width);
        Assert.Equal(90, only.Rotation);
        Assert.Equal(400, only.DisplayWidth);
        Assert.Equal("Inherited", only.ExtractText());
    }
}
