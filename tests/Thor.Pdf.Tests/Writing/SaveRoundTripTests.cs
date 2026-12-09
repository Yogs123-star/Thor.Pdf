// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Text;
using Thor.Pdf.Document;
using Thor.Pdf.Tests.TestSupport;

namespace Thor.Pdf.Tests.Writing;

/// <summary>A document saved and read again gives the same pages and the same text, from a clean file.</summary>
public sealed class SaveRoundTripTests
{
    private static string FixturePath(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name);

    private static byte[] Save(PdfDocument document, PdfSaveOptions? options = null)
    {
        using var output = new MemoryStream();
        document.Save(output, options);
        return output.ToArray();
    }

    private static void AssertSameDocument(PdfDocument original, PdfDocument saved)
    {
        Assert.False(saved.WasRepaired);
        Assert.Equal(original.Pages.Count, saved.Pages.Count);
        for (var i = 0; i < original.Pages.Count; i++)
        {
            Assert.Equal(original.Pages[i].MediaBox, saved.Pages[i].MediaBox);
            Assert.Equal(original.Pages[i].ExtractText(), saved.Pages[i].ExtractText());
        }
    }

    [Theory]
    [InlineData("latex-fr.pdf")]
    [InlineData("latex-annotations.pdf")]
    [InlineData("latex-bitmap.pdf")]
    [InlineData("latex-columns.pdf")]
    [InlineData("edge-invoice.pdf")]
    [InlineData("edge-truetype.pdf")]
    public void RealFiles_ReadBackWithTheSamePagesAndText(string name)
    {
        using var original = PdfDocument.Open(FixturePath(name));
        var saved = Save(original);
        using var reread = PdfDocument.Open(saved);
        AssertSameDocument(original, reread);
        Assert.Equal(saved, Save(reread));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ObjectsInObjectStreams_AreWrittenAsPlainObjects_WhenAskedTo(bool packed)
    {
        var style = packed ? XrefStyle.StreamWithObjectStreams : XrefStyle.Classic;
        var data = TestDocuments.Create([TestDocuments.TextAt(72, 700, "Bonjour"), TestDocuments.TextAt(72, 700, "Monde")], style: style, compress: true);
        using var original = PdfDocument.Open(data);
        var saved = Save(original, new PdfSaveOptions { ObjectStreams = packed ? PdfObjectStreams.Never : PdfObjectStreams.AsOpened });
        using var reread = PdfDocument.Open(saved);
        AssertSameDocument(original, reread);
        Assert.Equal("Bonjour\fMonde", reread.ExtractText());
        Assert.DoesNotContain("/ObjStm", Encoding.Latin1.GetString(saved), StringComparison.Ordinal);
    }

    [Fact]
    public void TheHeaderKeepsTheVersionAndTheFileEndsWithItsXref()
    {
        using var original = TestDocuments.Open(TestDocuments.TextAt(72, 700, "x"));
        var text = Encoding.Latin1.GetString(Save(original));
        Assert.StartsWith("%PDF-1.7\n%", text, StringComparison.Ordinal);
        Assert.EndsWith("%%EOF\n", text, StringComparison.Ordinal);
        Assert.Contains("\nxref\n0 ", text, StringComparison.Ordinal);
    }

    [Fact]
    public void ObjectsNoLongerReached_AreLeftOut()
    {
        var builder = new TestPdfBuilder();
        builder.Add("(an orphan nobody points to)");
        var data = TestDocuments.SinglePage(builder, "<< >>", "");
        using var original = PdfDocument.Open(data);
        Assert.DoesNotContain("orphan", Encoding.Latin1.GetString(Save(original)), StringComparison.Ordinal);
    }

    [Fact]
    public void AnIncrementalUpdate_IsSavedAsItsLatestVersionOnly()
    {
        var data = TestDocuments.Create([TestDocuments.TextAt(72, 700, "old")]);
        using var first = PdfDocument.Open(data);

        // Object 3 is the first page's content stream in TestDocuments.Create: replace it.
        var content = TestDocuments.TextAt(72, 700, "new");
        var updated = TestPdfBuilder.AppendUpdate(data, root: 5, size: 6, new Dictionary<int, string>
        {
            [3] = $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
        });
        using var original = PdfDocument.Open(updated);
        Assert.Equal("new", original.ExtractText());
        var saved = Save(original);
        using var reread = PdfDocument.Open(saved);
        Assert.Equal("new", reread.ExtractText());
        Assert.DoesNotContain("(old)", Encoding.Latin1.GetString(saved), StringComparison.Ordinal);
        Assert.DoesNotContain("/Prev", Encoding.Latin1.GetString(saved), StringComparison.Ordinal);
    }

    [Fact]
    public void ARepairedFile_IsSavedAsAnIntactOne()
    {
        var data = TestDocuments.Create([TestDocuments.TextAt(72, 700, "réparé")]);
        var text = Encoding.Latin1.GetString(data);
        var broken = Encoding.Latin1.GetBytes(text[..text.LastIndexOf("startxref", StringComparison.Ordinal)] + "startxref\n999999\n%%EOF\n");
        using var original = PdfDocument.Open(broken);
        Assert.True(original.WasRepaired);
        using var reread = PdfDocument.Open(Save(original));
        AssertSameDocument(original, reread);
    }

    [Fact]
    public void AReferenceToAMissingObject_IsWrittenAsNull()
    {
        var builder = new TestPdfBuilder();
        var data = TestDocuments.SinglePage(builder, "<< /Font << /F1 99 0 R >> >>", TestDocuments.TextAt(72, 700, "x"));
        using var original = PdfDocument.Open(data);
        var saved = Encoding.Latin1.GetString(Save(original));
        Assert.Contains("/F1 null", saved, StringComparison.Ordinal);
    }

    [Fact]
    public void TheInfoDictionaryAndTheIdAreKept()
    {
        var builder = new TestPdfBuilder();
        var data = Encoding.Latin1.GetString(TestDocuments.SinglePage(builder, "<< >>", ""));
        var info = data.Replace("/Root", "/Info << /Title (Titre) >> /ID [<0102> <0304>] /Root", StringComparison.Ordinal);
        using var original = PdfDocument.Open(Encoding.Latin1.GetBytes(info));
        var saved = Encoding.Latin1.GetString(Save(original));
        Assert.Contains("(Titre)", saved, StringComparison.Ordinal);
        Assert.Contains("/ID [<0102> <", saved, StringComparison.Ordinal);
    }

    [Fact]
    public void AnObjectNestedPastTheParserLimit_IsWrittenAsNull()
    {
        var builder = new TestPdfBuilder();
        var deep = builder.Add(new string('[', 300) + new string(']', 300));
        var data = TestDocuments.SinglePage(builder, "<< >>", TestDocuments.TextAt(72, 700, "x"), pageExtra: $"/Deep {deep} 0 R");
        using var original = PdfDocument.Open(data);
        var saved = Save(original);
        Assert.Contains("/Deep null", Encoding.Latin1.GetString(saved), StringComparison.Ordinal);
        using var reread = PdfDocument.Open(saved);
        AssertSameDocument(original, reread);
    }

    [Fact]
    public void AFailedSaveToAPath_LeavesTheTargetAsItWas()
    {
        using var original = TestDocuments.Open("");
        var loop = new Thor.Pdf.Model.PdfArray();
        loop.Add(loop);
        original.Catalog["Loop"] = loop;
        var folder = Path.Combine(Path.GetTempPath(), $"thorpdf-save-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            var target = Path.Combine(folder, "target.pdf");
            File.WriteAllText(target, "before");
            Assert.Throws<InvalidOperationException>(() => original.Save(target));
            Assert.Equal("before", File.ReadAllText(target));
            Assert.Single(Directory.GetFiles(folder));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void SaveToAPath_WritesTheSameBytes()
    {
        using var original = TestDocuments.Open(TestDocuments.TextAt(72, 700, "fichier"));
        var path = Path.Combine(Path.GetTempPath(), $"thorpdf-save-{Guid.NewGuid():N}.pdf");
        try
        {
            original.Save(path);
            Assert.Equal(Save(original), File.ReadAllBytes(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ADisposedDocument_CannotBeSaved()
    {
        var original = TestDocuments.Open("");
        original.Dispose();
        Assert.Throws<ObjectDisposedException>(() => original.Save(new MemoryStream()));
    }
}
