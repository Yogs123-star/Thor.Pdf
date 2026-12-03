// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Text.RegularExpressions;
using Thor.Pdf.Document;
using Thor.Pdf.Geometry;
using Thor.Pdf.Search;
using Thor.Pdf.Tests.TestSupport;
using static Thor.Pdf.Tests.TestSupport.TestDocuments;

namespace Thor.Pdf.Tests.Search;

public sealed class SearchTests
{
    private static List<PdfSearchHit> Find(string content, string query, PdfSearchOptions? options = null)
    {
        using var document = TestDocuments.Open(content);
        return [.. document.Search(query, options)];
    }

    [Fact]
    public void Search_IsCaseInsensitiveByDefault()
    {
        var hit = Assert.Single(Find(TextAt(72, 700, "Hello PDF file"), "pdf"));
        Assert.Equal("PDF", hit.Text);
        Assert.Equal(1, hit.PageNumber);
        Assert.Equal(6, hit.StartIndex);
        Assert.Equal(3, hit.Length);
    }

    [Fact]
    public void Search_ReturnsTheRectangleOfTheMatchedGlyphs()
    {
        var hit = Assert.Single(Find(TextAt(72, 700, "Hello PDF file"), "PDF"));
        Assert.Equal(new PdfRectangle(102, 698, 117, 708), Assert.Single(hit.Rectangles));
        var quad = Assert.Single(hit.Quads);
        Assert.Equal(new PdfPoint(102, 698), quad.BottomLeft);
        Assert.Equal(new PdfPoint(117, 708), quad.TopRight);
    }

    [Fact]
    public void Search_HonoursCaseSensitivity()
    {
        Assert.Empty(Find(TextAt(72, 700, "Hello"), "hello", new PdfSearchOptions { CaseSensitive = true }));
        Assert.Single(Find(TextAt(72, 700, "Hello"), "Hello", new PdfSearchOptions { CaseSensitive = true }));
    }

    [Fact]
    public void Search_CanIgnoreDiacritics()
    {
        var content = TextAt(72, 700, "Une école française");
        Assert.Empty(Find(content, "ecole"));
        Assert.Single(Find(content, "école"));
        var hit = Assert.Single(Find(content, "ECOLE FRANCAISE", new PdfSearchOptions { IgnoreDiacritics = true }));
        Assert.Equal("école française", hit.Text);
    }

    [Fact]
    public void Search_TreatsTypographicApostrophesAsPlainOnes()
    {
        var font = MonoFont(encoding: "/StandardEncoding");
        using var document = PdfDocument.Open(Create([TextAt(72, 700, "l'ecole")], new Dictionary<string, string> { ["F1"] = font }));
        Assert.Equal("l’ecole", document.Pages[0].ExtractText());
        Assert.Single(document.Search("l'ecole"));
    }

    [Fact]
    public void Search_MatchesWholeWordsOnlyWhenAsked()
    {
        var content = TextAt(72, 700, "party art smart art.");
        Assert.Equal(4, Find(content, "art").Count);
        var words = Find(content, "art", new PdfSearchOptions { WholeWord = true });
        Assert.Equal([6, 16], words.Select(h => h.StartIndex));
    }

    [Fact]
    public void Search_SupportsRegularExpressions()
    {
        var hits = Find(TextAt(72, 700, "Call 555-1234 or 555-9876"), @"\d{3}-\d{4}", new PdfSearchOptions { UseRegex = true });
        Assert.Equal(["555-1234", "555-9876"], hits.Select(h => h.Text));
    }

    [Fact]
    public void Search_RegularExpressionsAreCaseInsensitiveByDefault()
    {
        Assert.Single(Find(TextAt(72, 700, "Total: 42 EUR"), "total: \\d+", new PdfSearchOptions { UseRegex = true }));
        Assert.Empty(Find(TextAt(72, 700, "Total: 42 EUR"), "total: \\d+", new PdfSearchOptions { UseRegex = true, CaseSensitive = true }));
    }

    [Fact]
    public void Search_StopsRunawayRegularExpressions()
    {
        var content = TextAt(72, 700, new string('a', 40) + "!");
        var options = new PdfSearchOptions { UseRegex = true, RegexTimeout = TimeSpan.FromMilliseconds(5) };
        Assert.Throws<RegexMatchTimeoutException>(() => Find(content, "(a+)+$", options));
    }

    [Fact]
    public void Search_FindsWordsSplitByAHyphenAcrossLines()
    {
        var content = TextAt(72, 700, "the infor-") + TextAt(72, 688, "mation age");
        var hit = Assert.Single(Find(content, "information"));
        Assert.Equal("infor-\nmation", hit.Text);
        Assert.Equal(2, hit.Rectangles.Count);
        Assert.Equal(new PdfRectangle(92, 698, 122, 708), hit.Rectangles[0]);
        Assert.Equal(new PdfRectangle(72, 686, 102, 696), hit.Rectangles[1]);
        Assert.Empty(Find(content, "information", new PdfSearchOptions { JoinHyphenatedWords = false }));
    }

    [Fact]
    public void Search_KeepsRealHyphensWhenTheNextLineStartsWithACapital()
    {
        var content = TextAt(72, 700, "Jean-") + TextAt(72, 688, "Pierre");
        Assert.Single(Find(content, "jean- pierre"));
        Assert.Empty(Find(content, "jeanpierre"));
    }

    [Fact]
    public void Search_MatchesPhrasesAcrossLineBreaksUnlessDisabled()
    {
        var content = TextAt(72, 700, "end of the first") + TextAt(72, 688, "line here");
        var hit = Assert.Single(Find(content, "first   line"));
        Assert.Equal("first\nline", hit.Text);
        Assert.Empty(Find(content, "first line", new PdfSearchOptions { MatchAcrossLines = false }));
    }

    [Fact]
    public void Search_FindsLigaturesFromTheirLetters()
    {
        var builder = new TestPdfBuilder();
        var font = AddCidFont(builder, "3 beginbfchar\n<0001> <0063>\n<0002> <FB01>\n<0003> <006C>\nendbfchar");
        var bytes = SinglePage(builder, $"<< /Font << /F2 {font} 0 R >> >>", "BT /F2 10 Tf 72 700 Td <0001000200030003> Tj ET");
        using var document = PdfDocument.Open(bytes);
        var hit = Assert.Single(document.Search("cfill"));
        Assert.Equal("cﬁll", hit.Text);
    }

    [Fact]
    public void Search_ReportsOneHitPerHighlightInsideALigature()
    {
        var builder = new TestPdfBuilder();
        var font = AddCidFont(builder, "2 beginbfchar\n<0001> <0061>\n<0002> <006C006C>\nendbfchar");
        var bytes = SinglePage(builder, $"<< /Font << /F2 {font} 0 R >> >>", "BT /F2 10 Tf 72 700 Td <00010002> Tj ET");
        using var document = PdfDocument.Open(bytes);
        Assert.Equal("all", document.Pages[0].ExtractText());
        var hit = Assert.Single(document.Search("l"));
        Assert.Equal("l", hit.Text);
        Assert.Equal(1, hit.StartIndex);
    }

    [Fact]
    public void Search_RunsOverEveryPageOrTheRequestedOnes()
    {
        using var document = TestDocuments.Open(TextAt(72, 700, "apple"), TextAt(72, 700, "pear"), TextAt(72, 700, "apple pie"));
        Assert.Equal([1, 3], document.Search("apple").Select(h => h.PageNumber));
        Assert.Equal([3], document.Search("apple", new PdfSearchOptions { PageNumbers = [3, 2] }).Select(h => h.PageNumber));
        Assert.Single(document.Search("apple", new PdfSearchOptions { MaxHits = 1 }));
        Assert.Single(document.Pages[2].Search("PIE"));
    }

    [Fact]
    public void Search_GivesContextAroundTheHit()
    {
        var hit = Assert.Single(Find(TextAt(72, 700, "alpha beta gamma delta") + TextAt(72, 688, "next"), "gamma", new PdfSearchOptions { ContextLength = 6 }));
        Assert.Equal("…beta gamma delta…", hit.Context);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Search_RejectsEmptyQueries(string query)
    {
        using var document = TestDocuments.Open(TextAt(72, 700, "text"));
        Assert.Throws<ArgumentException>(() => document.Search(query));
    }

    [Fact]
    public void Search_ValidatesArgumentsBeforeReadingPages()
    {
        using var document = TestDocuments.Open(TextAt(72, 700, "text"));
        Assert.Throws<ArgumentNullException>(() => document.Search(null!));
        Assert.Throws<ArgumentException>(() => document.Search("(", new PdfSearchOptions { UseRegex = true }));
        Assert.Throws<ArgumentException>(() => document.Search(new string('x', PdfSearchOptions.MaxQueryLength + 1)));
        Assert.Throws<ArgumentException>(() => document.Search("x", new PdfSearchOptions { PageNumbers = [2] }));
        Assert.Throws<ArgumentException>(() => document.Search("x", new PdfSearchOptions { MaxHits = 0 }));
        Assert.Throws<ArgumentException>(() => document.Search("x", new PdfSearchOptions { RegexTimeout = TimeSpan.Zero }));
        Assert.Throws<ArgumentException>(() => document.Search("x", new PdfSearchOptions { ContextLength = -1 }));
    }

    [Fact]
    public async Task SearchAsync_StreamsHitsAndHonoursCancellation()
    {
        using var document = TestDocuments.Open(TextAt(72, 700, "apple"), TextAt(72, 700, "apple"));
        var pages = new List<int>();
        await foreach (var hit in document.SearchAsync("apple"))
        {
            pages.Add(hit.PageNumber);
        }

        Assert.Equal([1, 2], pages);
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var _ in document.SearchAsync("apple", cancellationToken: cancellation.Token))
            {
            }
        });
    }

    [Fact]
    public void Search_ReportsUnreadablePagesThroughTheErrorHandler()
    {
        var bomb = new string(' ', 5000);
        var bytes = Create([TextAt(72, 700, "apple") + bomb, TextAt(72, 700, "apple")], compress: true);
        using var document = PdfDocument.Open(bytes, new PdfOpenOptions { MaxDecodedStreamBytes = 1000 });
        Assert.Throws<PdfLimitExceededException>(() => document.Search("apple").ToList());

        var errors = new List<PdfPageError>();
        var hits = document.Search("apple", new PdfSearchOptions { OnPageError = errors.Add }).ToList();
        Assert.Equal(1, Assert.Single(errors).PageNumber);
        Assert.IsType<PdfLimitExceededException>(errors[0].Exception);
        Assert.Equal(2, Assert.Single(hits).PageNumber);
    }

    [Theory]
    [InlineData(0, 102, 84, 117, 94)]
    [InlineData(90, 698, 102, 708, 117)]
    [InlineData(180, 495, 698, 510, 708)]
    [InlineData(270, 84, 495, 94, 510)]
    public void ToDisplayRectangle_AppliesCropBoxAndRotation(int rotation, double left, double bottom, double right, double top)
    {
        using var document = PdfDocument.Open(Create([TextAt(72, 700, "Hello PDF file")], pageExtra: $"/Rotate {rotation}"));
        var page = document.Pages[0];
        var hit = Assert.Single(page.Search("PDF"));
        Assert.Equal(new PdfRectangle(left, bottom, right, top), page.ToDisplayRectangle(hit.Rectangles[0]));
    }
}
