// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using Thor.Pdf.Document;
using Thor.Pdf.Tests.TestSupport;
using static Thor.Pdf.Tests.TestSupport.TestDocuments;

namespace Thor.Pdf.Tests.Parsing;

/// <summary>Pages are found through the /Count entries of the page tree, and the whole tree is walked only when they lie.</summary>
public sealed class PageTreeTests
{
    [Fact]
    public void OnePage_IsReadWithoutLoadingTheRestOfTheTree()
    {
        var builder = new TestPdfBuilder();
        var font = builder.Add(MonoFont());
        var root = builder.Reserve();
        var nodes = Enumerable.Range(0, 3).Select(n => Node(builder, root, Enumerable.Range(0, 100).Select(i => Page(builder, font, n * 100 + i + 1)))).ToList();
        builder.Set(root, Pages(nodes, "/Count 300"));

        using var document = PdfDocument.Open(Finish(builder, root));
        Assert.Equal(300, document.Pages.Count);
        Assert.Equal("Page 101", document.Pages[100].ExtractText());
        Assert.InRange(document.Reader.LoadedObjectCount, 1, 20);
    }

    [Fact]
    public void Pages_AreFoundInTreeOrder_AndAreTheSameObjectsHoweverTheyAreReached()
    {
        var builder = new TestPdfBuilder();
        var font = builder.Add(MonoFont());
        var root = builder.Reserve();
        var first = Node(builder, root, [Page(builder, font, 1), Page(builder, font, 2)]);
        var middle = builder.Reserve();
        var deep = Node(builder, middle, [Page(builder, font, 4)]);
        var empty = builder.Add("<< /Type /Pages /Kids [] /Count 0 >>");
        builder.Set(middle, Pages([deep, empty], "/Count 1"));
        builder.Set(root, Pages([first, Page(builder, font, 3), middle, Page(builder, font, 5)], "/Count 5"));

        using var document = PdfDocument.Open(Finish(builder, root));
        var byIndex = new[] { 4, 2, 0, 3, 1 }.ToDictionary(i => i, i => document.Pages[i]);
        Assert.Equal(5, document.Pages.Count);
        Assert.Equal(["Page 1", "Page 2", "Page 3", "Page 4", "Page 5"], document.Pages.Select(page => page.ExtractText()));
        Assert.All(document.Pages.Select((page, index) => (page, index)), pair =>
        {
            Assert.Same(byIndex[pair.index], pair.page);
            Assert.Equal(pair.index + 1, pair.page.Number);
        });
    }

    /// <summary>The kids of a root of up to 64 kids are counted when the count is first read: a /Count they do not add up to is never given.</summary>
    [Fact]
    public void ACountThatLies_UnderARootOfFewKids_IsNeverGiven()
    {
        var builder = new TestPdfBuilder();
        var font = builder.Add(MonoFont());
        var root = builder.Reserve();
        builder.Set(root, Pages([Page(builder, font, 1), Page(builder, font, 2)], "/Count 4"));

        using var document = PdfDocument.Open(Finish(builder, root));
        Assert.Equal(2, document.Pages.Count);
        Assert.Equal("Page 1\fPage 2", document.ExtractText());
    }

    [Fact]
    public void ACountThatLies_UnderARootOfManyKids_IsReplacedByAWalkOfTheTree()
    {
        var builder = new TestPdfBuilder();
        var font = builder.Add(MonoFont());
        var root = builder.Reserve();
        builder.Set(root, Pages(Enumerable.Range(1, 70).Select(number => Page(builder, font, number)).ToList(), "/Count 72"));
        var bytes = Finish(builder, root);

        using var document = PdfDocument.Open(bytes);
        Assert.Equal(72, document.Pages.Count);
        var firstPage = document.Pages[0];
        Assert.Throws<ArgumentOutOfRangeException>(() => document.Pages[71]);
        Assert.Equal(70, document.Pages.Count);
        Assert.Same(firstPage, document.Pages[0]);

        using var enumerated = PdfDocument.Open(bytes);
        Assert.Equal(Enumerable.Range(1, 70).Select(number => $"Page {number}"), enumerated.ExtractText().Split('\f'));

        // The last page proves the count wrong, so a loop up to Count stops there instead of asking for a page that is not.
        using var looped = PdfDocument.Open(bytes);
        var read = 0;
        for (var i = 0; i < looped.Pages.Count; i++, read++)
        {
            Assert.Equal($"Page {i + 1}", looped.Pages[i].ExtractText());
        }

        Assert.Equal(70, read);

        using var copied = PdfDocument.Open(bytes);
        Assert.Equal(70, copied.Pages.ToArray().Length);
    }

    /// <summary>
    /// A root /Count smaller than the pages of the tree would hide the last pages, which the whole walk used to find. The
    /// tree is walked at once when the root has more kids than declared pages; otherwise when its kids, counted on the
    /// first read of the count or of a page past it, or while reading the last page it declares, prove it too small.
    /// </summary>
    [Theory]
    [InlineData(1, 2, 1)]
    [InlineData(2, 2, 3)]
    [InlineData(1, 70, 69)]
    public void ARootCountTooSmall_HidesNoPage(int pagesPerKid, int kids, int declared)
    {
        var builder = new TestPdfBuilder();
        var font = builder.Add(MonoFont());
        var root = builder.Reserve();
        var number = 0;
        var kidList = Enumerable.Range(0, kids)
            .Select(_ => pagesPerKid == 1 ? Page(builder, font, ++number) : Node(builder, root, Enumerable.Range(0, pagesPerKid).Select(_ => Page(builder, font, ++number)).ToList()))
            .ToList();
        builder.Set(root, Pages(kidList, string.Create(CultureInfo.InvariantCulture, $"/Count {declared}")));
        var bytes = Finish(builder, root);

        using var document = PdfDocument.Open(bytes);
        Assert.Equal(number, document.Pages.Count);
        Assert.Equal($"Page {number}", document.Pages[number - 1].ExtractText());
        Assert.Equal(number, document.ExtractText().Split('\f').Length);

        using var askedDirectly = PdfDocument.Open(bytes);
        Assert.Equal($"Page {number}", askedDirectly.Pages[number - 1].ExtractText());
        Assert.Equal(number, askedDirectly.Pages.Count);

        using var enumerated = PdfDocument.Open(bytes);
        Assert.Equal(number, enumerated.ExtractText().Split('\f').Length);

        // What the documentation of Pages advises before reading pages in parallel.
        using var copied = PdfDocument.Open(bytes);
        var pages = copied.Pages.ToArray();
        Assert.Equal(number, pages.Length);
        Assert.Equal($"Page {number}", pages[^1].ExtractText());
    }

    /// <summary>
    /// An inner /Count too small, which the root agrees with, shows when the last page it counts is read: the kids after it
    /// must hold no page. The count is wrong until then, but reading every page finds them all.
    /// </summary>
    [Fact]
    public void AnInnerCountTooSmall_IsFoundWhenItsLastCountedPageIsRead()
    {
        var builder = new TestPdfBuilder();
        var font = builder.Add(MonoFont());
        var root = builder.Reserve();
        var node = builder.Add(Pages([Page(builder, font, 1), Page(builder, font, 2), Page(builder, font, 3)], "/Count 2"));
        builder.Set(root, Pages([node, Page(builder, font, 4)], "/Count 3"));

        using var document = PdfDocument.Open(Finish(builder, root));
        Assert.Equal(3, document.Pages.Count);
        Assert.Equal("Page 1\fPage 2\fPage 3\fPage 4", document.ExtractText());
        Assert.Equal(4, document.Pages.Count);
    }

    [Theory]
    [InlineData("")]
    [InlineData("/Count 0")]
    [InlineData("/Count -3")]
    [InlineData("/Count (2)")]
    [InlineData("/Count 2000000")]
    public void ARootCountThatCannotBeUsed_IsReplacedByAWalkOfTheTree(string count)
    {
        var builder = new TestPdfBuilder();
        var font = builder.Add(MonoFont());
        var root = builder.Reserve();
        builder.Set(root, Pages([Page(builder, font, 1), Page(builder, font, 2)], count));

        using var document = PdfDocument.Open(Finish(builder, root));
        Assert.Equal(2, document.Pages.Count);
        Assert.Equal("Page 2", document.Pages[1].ExtractText());
    }

    [Fact]
    public void ANodeThatContainsItself_EndsTheDescentAndTheWalkSkipsIt()
    {
        var builder = new TestPdfBuilder();
        var font = builder.Add(MonoFont());
        var root = builder.Reserve();
        builder.Set(root, Pages([Page(builder, font, 1), root, Page(builder, font, 2)], "/Count 3"));

        using var document = PdfDocument.Open(Finish(builder, root));
        Assert.Equal("Page 2", document.Pages[1].ExtractText());
        Assert.Equal(2, document.Pages.Count);
    }

    [Fact]
    public void AKidListedTwice_IsReadOnce()
    {
        var builder = new TestPdfBuilder();
        var font = builder.Add(MonoFont());
        var root = builder.Reserve();
        var page = Page(builder, font, 1);
        builder.Set(root, Pages([page, page], "/Count 2"));

        using var document = PdfDocument.Open(Finish(builder, root));
        Assert.Equal("Page 1", document.ExtractText());
        Assert.Single(document.Pages);
    }

    [Fact]
    public void KidsSharedAtEveryLevel_DoNotMultiplyThePages()
    {
        var builder = new TestPdfBuilder();
        var font = builder.Add(MonoFont());
        var root = builder.Reserve();
        var node = Page(builder, font, 1);
        for (var count = 2; count <= 512; count *= 2)
        {
            node = builder.Add(Pages([node, node], string.Create(CultureInfo.InvariantCulture, $"/Count {count}")));
        }

        builder.Set(root, Pages([node, node], "/Count 1024"));

        using var document = PdfDocument.Open(Finish(builder, root));
        Assert.Equal("Page 1", document.ExtractText());
        Assert.Single(document.Pages);
    }

    private static int Page(TestPdfBuilder builder, int font, int number)
    {
        var content = builder.AddStream(TextAt(72, 700, string.Create(CultureInfo.InvariantCulture, $"Page {number}")));
        return builder.Add(string.Create(CultureInfo.InvariantCulture,
            $"<< /Type /Page /MediaBox [0 0 612 792] /Resources << /Font << /F1 {font} 0 R >> >> /Contents {content} 0 R >>"));
    }

    private static int Node(TestPdfBuilder builder, int parent, IEnumerable<int> kids)
    {
        var list = kids.ToList();
        return builder.Add(Pages(list, string.Create(CultureInfo.InvariantCulture, $"/Parent {parent} 0 R /Count {list.Count}")));
    }

    private static string Pages(IEnumerable<int> kids, string extra) =>
        string.Create(CultureInfo.InvariantCulture, $"<< /Type /Pages /Kids [{string.Join(' ', kids.Select(k => $"{k} 0 R"))}] {extra} >>");

    private static byte[] Finish(TestPdfBuilder builder, int root) =>
        builder.Build(builder.Add(string.Create(CultureInfo.InvariantCulture, $"<< /Type /Catalog /Pages {root} 0 R >>")));
}
