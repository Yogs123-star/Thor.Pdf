// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using System.Text;
using Thor.Pdf.Document;
using Thor.Pdf.Model;
using Thor.Pdf.Tests.TestSupport;

namespace Thor.Pdf.Tests.Writing;

/// <summary>Pages are added from any document, removed, moved and rotated, and the result is saved.</summary>
public sealed class PageOperationsTests
{
    private static byte[] Save(PdfDocument document)
    {
        using var output = new MemoryStream();
        document.Save(output);
        return output.ToArray();
    }

    private static PdfDocument Open(params string[] texts) =>
        PdfDocument.Open(TestDocuments.Create(texts.Select(text => TestDocuments.TextAt(72, 700, text)).ToArray()));

    private static string[] Texts(PdfDocument document) => document.Pages.Select(page => page.ExtractText()).ToArray();

    private static PdfDocument SaveAndOpen(PdfDocument document) => PdfDocument.Open(Save(document));

    [Fact]
    public void ANewDocument_HasNoPagesAndSaves()
    {
        using var document = PdfDocument.Create();
        Assert.Empty(document.Pages);
        using var reread = SaveAndOpen(document);
        Assert.Empty(reread.Pages);
        Assert.Equal(new PdfName("Catalog"), reread.Catalog["Type"]);
    }

    [Fact]
    public void PagesOfSeveralDocuments_AreMergedInOrder()
    {
        using var first = Open("a1", "a2");
        using var second = Open("b1");
        using var merged = PdfDocument.Create();
        foreach (var page in first.Pages.Concat(second.Pages))
        {
            merged.AddPage(page);
        }

        Assert.Equal(["a1", "a2", "b1"], Texts(merged));
        Assert.Equal([1, 2, 3], merged.Pages.Select(page => page.Number));
        using var reread = SaveAndOpen(merged);
        Assert.Equal(["a1", "a2", "b1"], Texts(reread));
    }

    [Fact]
    public void APageOfADocument_IsSplitIntoANewOne()
    {
        using var document = Open("p1", "p2", "p3");
        using var part = PdfDocument.Create();
        part.AddPage(document.Pages[1]);
        var saved = Save(part);
        using var reread = PdfDocument.Open(saved);
        Assert.Equal(["p2"], Texts(reread));
        Assert.DoesNotContain("(p1)", Encoding.Latin1.GetString(saved), StringComparison.Ordinal);
        Assert.DoesNotContain("(p3)", Encoding.Latin1.GetString(saved), StringComparison.Ordinal);
    }

    [Fact]
    public void ARemovedPage_IsGoneFromThePagesAndTheFile()
    {
        using var document = Open("p1", "p2", "p3");
        document.RemovePage(1);
        Assert.Equal(["p1", "p3"], Texts(document));
        var saved = Save(document);
        Assert.DoesNotContain("(p2)", Encoding.Latin1.GetString(saved), StringComparison.Ordinal);
        using var reread = PdfDocument.Open(saved);
        Assert.Equal(["p1", "p3"], Texts(reread));
    }

    [Fact]
    public void AMovedPage_TakesItsNewPlace()
    {
        using var document = Open("p1", "p2", "p3");
        document.MovePage(0, 2);
        Assert.Equal(["p2", "p3", "p1"], Texts(document));
        using var reread = SaveAndOpen(document);
        Assert.Equal(["p2", "p3", "p1"], Texts(reread));
    }

    [Fact]
    public void ARemovedPageAddedBack_IsKept()
    {
        using var document = Open("p1", "p2");
        var second = document.Pages[1];
        document.RemovePage(1);
        _ = Save(document);
        document.InsertPage(0, second);
        using var reread = SaveAndOpen(document);
        Assert.Equal(["p2", "p1"], Texts(reread));
    }

    [Theory]
    [InlineData(90, 90)]
    [InlineData(-90, 270)]
    [InlineData(450, 90)]
    [InlineData(0, 0)]
    public void ARotatedPage_KeepsItsRotation(int rotation, int expected)
    {
        using var document = Open("p1");
        document.SetPageRotation(0, rotation);
        Assert.Equal(expected, document.Pages[0].Rotation);
        Assert.Equal(expected is 90 or 270 ? 792 : 612, document.Pages[0].DisplayWidth);
        using var reread = SaveAndOpen(document);
        Assert.Equal(expected, reread.Pages[0].Rotation);
    }

    [Fact]
    public void ARotationThatIsNoQuarterTurn_IsRefused()
    {
        using var document = Open("p1");
        Assert.Throws<ArgumentOutOfRangeException>(() => document.SetPageRotation(0, 45));
        Assert.Throws<ArgumentOutOfRangeException>(() => document.RemovePage(1));
        Assert.Throws<ArgumentOutOfRangeException>(() => document.InsertPage(3, document.Pages[0]));
    }

    [Fact]
    public void APageAddedTwice_IsTwoPages()
    {
        using var document = Open("p1");
        document.AddPage(document.Pages[0]);
        using var reread = SaveAndOpen(document);
        Assert.Equal(["p1", "p1"], Texts(reread));
        var kids = (PdfArray)((PdfDictionary)reread.Resolve(reread.Catalog["Pages"]))["Kids"]!;
        Assert.NotEqual(kids[0], kids[1]);
    }

    [Fact]
    public void InheritedAttributes_AreCopiedOntoTheImportedPage()
    {
        // MediaBox, Resources and Rotate only on the page tree node.
        var builder = new TestPdfBuilder();
        var font = builder.Add(TestDocuments.MonoFont());
        var content = builder.AddStream(TestDocuments.TextAt(20, 300, "hérité"));
        var pages = builder.Reserve();
        var page = builder.Add(string.Create(CultureInfo.InvariantCulture, $"<< /Type /Page /Parent {pages} 0 R /Contents {content} 0 R >>"));
        builder.Set(pages, string.Create(CultureInfo.InvariantCulture,
            $"<< /Type /Pages /Kids [{page} 0 R] /Count 1 /MediaBox [0 0 300 400] /Rotate 180 /Resources << /Font << /F1 {font} 0 R >> >> >>"));
        var catalog = builder.Add(string.Create(CultureInfo.InvariantCulture, $"<< /Type /Catalog /Pages {pages} 0 R >>"));
        using var source = PdfDocument.Open(builder.Build(catalog));

        using var target = PdfDocument.Create();
        target.AddPage(source.Pages[0]);
        using var reread = SaveAndOpen(target);
        Assert.Equal(new Thor.Pdf.Geometry.PdfRectangle(0, 0, 300, 400), reread.Pages[0].MediaBox);
        Assert.Equal(180, reread.Pages[0].Rotation);
        Assert.Equal("hérité", reread.Pages[0].ExtractText());
    }

    [Fact]
    public void SharedResources_AreCopiedOnce()
    {
        using var source = Open("p1", "p2", "p3");
        using var target = PdfDocument.Create();
        foreach (var page in source.Pages)
        {
            target.AddPage(page);
        }

        var saved = Encoding.Latin1.GetString(Save(target));
        Assert.Equal(1, CountOf(saved, "/BaseFont /TestMono"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ALinkToAnotherPage_FollowsItWhenItIsCopiedToo(bool both)
    {
        var builder = new TestPdfBuilder();
        var font = builder.Add(TestDocuments.MonoFont());
        var pages = builder.Reserve();
        var first = builder.Reserve();
        var second = builder.Reserve();
        var firstContent = builder.AddStream(TestDocuments.TextAt(72, 700, "un"));
        var secondContent = builder.AddStream(TestDocuments.TextAt(72, 700, "deux"));
        var resources = $"/Resources << /Font << /F1 {font} 0 R >> >> /MediaBox [0 0 612 792]";
        builder.Set(first, $"<< /Type /Page /Parent {pages} 0 R {resources} /Contents {firstContent} 0 R /Annots [<< /Type /Annot /Subtype /Link /Rect [0 0 10 10] /Dest [{second} 0 R /Fit] >>] >>");
        builder.Set(second, $"<< /Type /Page /Parent {pages} 0 R {resources} /Contents {secondContent} 0 R >>");
        builder.Set(pages, $"<< /Type /Pages /Kids [{first} 0 R {second} 0 R] /Count 2 >>");
        var catalog = builder.Add($"<< /Type /Catalog /Pages {pages} 0 R >>");
        using var source = PdfDocument.Open(builder.Build(catalog));

        using var target = PdfDocument.Create();
        target.AddPage(source.Pages[0]);
        if (both)
        {
            target.AddPage(source.Pages[1]);
        }

        var saved = Save(target);
        using var reread = PdfDocument.Open(saved);
        var kids = (PdfArray)((PdfDictionary)reread.Resolve(reread.Catalog["Pages"]))["Kids"]!;
        var annotation = (PdfDictionary)((PdfArray)((PdfDictionary)reread.Resolve(kids[0]))["Annots"]!)[0];
        var destination = (PdfArray)annotation["Dest"]!;
        if (both)
        {
            Assert.Equal(kids[1], destination[0]);
        }
        else
        {
            Assert.Same(PdfNull.Instance, destination[0]);
            Assert.DoesNotContain("(deux)", Encoding.Latin1.GetString(saved), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void PagesOfAnEncryptedDocument_AreImportedInClear()
    {
        using var source = PdfDocument.Open(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Encrypted", "aes-128.pdf"));
        using var target = PdfDocument.Create();
        target.AddPage(source.Pages[0]);
        var saved = Save(target);
        Assert.DoesNotContain("/Encrypt", Encoding.Latin1.GetString(saved), StringComparison.Ordinal);
        using var reread = PdfDocument.Open(saved);
        Assert.Equal(source.Pages[0].ExtractText(), reread.Pages[0].ExtractText());
    }

    [Fact]
    public void AnEncryptedDocumentWithAPageRemoved_StaysEncrypted()
    {
        using var source = PdfDocument.Open(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Encrypted", "rc4-128.pdf"));
        source.AddPage(source.Pages[0]);
        source.RemovePage(0);
        var saved = Save(source);
        Assert.Contains("/Encrypt", Encoding.Latin1.GetString(saved), StringComparison.Ordinal);
        using var reread = PdfDocument.Open(saved);
        Assert.Equal(source.Pages[0].ExtractText(), reread.Pages[0].ExtractText());
    }

    [Fact]
    public void PageEdits_ShowInTheCatalogPageTree()
    {
        using var document = Open("p1", "p2");
        document.RemovePage(0);
        using var reread = SaveAndOpen(document);
        var tree = (PdfDictionary)reread.Resolve(reread.Catalog["Pages"]);
        Assert.Equal(new PdfNumber(1), tree["Count"]);
    }

    [Fact]
    public void PagesOfADocumentThatWasItselfEdited_AreCopiedAsShown()
    {
        using var first = Open("c1", "c2");
        using var middle = Open("b1", "b2");
        middle.AddPage(first.Pages[1]);
        middle.RemovePage(0);
        using var target = PdfDocument.Create();
        foreach (var page in middle.Pages)
        {
            target.AddPage(page);
        }

        var saved = Save(target);
        using var reread = PdfDocument.Open(saved);
        Assert.Equal(["b2", "c2"], Texts(reread));
        var text = Encoding.Latin1.GetString(saved);
        Assert.DoesNotContain("(b1)", text, StringComparison.Ordinal);
        Assert.DoesNotContain("(c1)", text, StringComparison.Ordinal);
    }

    [Fact]
    public void ACopiedPageRemovedAgain_IsWrittenAsNullWhereItIsLinked()
    {
        var builder = new TestPdfBuilder();
        var font = builder.Add(TestDocuments.MonoFont());
        var pages = builder.Reserve();
        var first = builder.Reserve();
        var second = builder.Reserve();
        var content = builder.AddStream(TestDocuments.TextAt(72, 700, "lien"));
        var other = builder.AddStream(TestDocuments.TextAt(72, 700, "cible"));
        var resources = $"/Resources << /Font << /F1 {font} 0 R >> >> /MediaBox [0 0 612 792]";
        builder.Set(first, $"<< /Type /Page /Parent {pages} 0 R {resources} /Contents {content} 0 R /Annots [<< /Type /Annot /Subtype /Link /Rect [0 0 1 1] /Dest [{second} 0 R /Fit] >>] >>");
        builder.Set(second, $"<< /Type /Page /Parent {pages} 0 R {resources} /Contents {other} 0 R >>");
        builder.Set(pages, $"<< /Type /Pages /Kids [{first} 0 R {second} 0 R] /Count 2 >>");
        using var source = PdfDocument.Open(builder.Build(builder.Add($"<< /Type /Catalog /Pages {pages} 0 R >>")));

        using var target = PdfDocument.Create();
        target.AddPage(source.Pages[0]);
        target.AddPage(source.Pages[1]);
        target.RemovePage(1);
        var saved = Save(target);
        Assert.DoesNotContain("(cible)", Encoding.Latin1.GetString(saved), StringComparison.Ordinal);
        using var reread = PdfDocument.Open(saved);
        Assert.Equal(["lien"], Texts(reread));
    }

    [Fact]
    public void SavingTwiceWithAnEditBetween_KeepsBoth()
    {
        using var document = Open("p1", "p2", "p3");
        document.RemovePage(0);
        using (var once = SaveAndOpen(document))
        {
            Assert.Equal(["p2", "p3"], Texts(once));
        }

        document.MovePage(1, 0);
        document.SetPageRotation(0, 90);
        using var twice = SaveAndOpen(document);
        Assert.Equal(["p3", "p2"], Texts(twice));
        Assert.Equal(90, twice.Pages[0].Rotation);
    }

    [Fact]
    public void ASearchByPageNumber_FollowsThePageEdits()
    {
        using var document = Open("alpha", "beta");
        document.MovePage(1, 0);
        var hits = document.Search("alpha", new Thor.Pdf.Search.PdfSearchOptions { PageNumbers = [2] }).ToList();
        Assert.Single(hits);
        Assert.Equal(2, hits[0].PageNumber);
    }

    [Fact]
    public void AnEncryptedDocument_TakesPagesOfAnotherAndStaysEncrypted()
    {
        using var target = PdfDocument.Open(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Encrypted", "aes-256-r6.pdf"));
        using var other = Open("ajout");
        target.AddPage(other.Pages[0]);
        var saved = Save(target);
        Assert.DoesNotContain("(ajout)", Encoding.Latin1.GetString(saved), StringComparison.Ordinal);
        using var reread = PdfDocument.Open(saved);
        Assert.Equal("ajout", reread.Pages[^1].ExtractText());
    }

    [Fact]
    public void AMergeOfManyPages_StaysFast()
    {
        using var source = PdfDocument.Open(TestDocuments.Create(Enumerable.Range(0, 2000).Select(i => TestDocuments.TextAt(72, 700, $"p{i}")).ToArray()));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        using var target = PdfDocument.Create();
        foreach (var page in source.Pages)
        {
            target.AddPage(page);
            Assert.Equal(page.Number, target.Pages.Count);
        }

        using var reread = SaveAndOpen(target);
        Assert.Equal(2000, reread.Pages.Count);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20), $"Took {clock.Elapsed}.");
    }

    private static int CountOf(string text, string part)
    {
        var count = 0;
        for (var at = text.IndexOf(part, StringComparison.Ordinal); at >= 0; at = text.IndexOf(part, at + 1, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }
}
