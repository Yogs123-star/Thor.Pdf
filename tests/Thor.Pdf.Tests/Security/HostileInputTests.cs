// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Diagnostics;
using System.Globalization;
using System.Text;
using Thor.Pdf.Document;
using Thor.Pdf.Filters;
using Thor.Pdf.Objects;
using Thor.Pdf.Parsing;
using Thor.Pdf.Tests.TestSupport;
using static Thor.Pdf.Tests.TestSupport.TestDocuments;

namespace Thor.Pdf.Tests.Security;

/// <summary>Regression tests for the findings of the code review: files built to crash, hang or mislead the reader.</summary>
public sealed class HostileInputTests
{
    private static readonly string Replacement = char.ConvertFromUtf32(0xFFFD);

    private static byte[] OnePage(TestPdfBuilder builder, int font, string contents)
    {
        var pages = builder.Reserve();
        var page = builder.Add(string.Create(CultureInfo.InvariantCulture,
            $"<< /Type /Page /Parent {pages} 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 {font} 0 R >> >> /Contents {contents} >>"));
        builder.Set(pages, string.Create(CultureInfo.InvariantCulture, $"<< /Type /Pages /Kids [{page} 0 R] /Count 1 >>"));
        return builder.Build(builder.Add(string.Create(CultureInfo.InvariantCulture, $"<< /Type /Catalog /Pages {pages} 0 R >>")));
    }

    [Fact]
    public void LongChainsOfIndirectLengths_DoNotOverflowTheStack()
    {
        const int Depth = 3000;
        var builder = new TestPdfBuilder();
        var font = builder.Add(MonoFont());
        var first = builder.Count + 1;
        for (var i = 0; i < Depth; i++)
        {
            var content = i == 0 ? TextAt(72, 700, "Deep") : "%";
            var length = i < Depth - 1 ? $"{first + i + 1} 0 R" : content.Length.ToString(CultureInfo.InvariantCulture);
            builder.Add($"<< /Length {length} >>\nstream\n{content}\nendstream");
        }

        using var document = PdfDocument.Open(OnePage(builder, font, $"{first} 0 R"));
        Assert.Equal("Deep", document.Pages[0].ExtractText());
    }

    [Fact]
    public void XrefStreamsWithEmptyRows_AreRejectedAndRepairedQuickly()
    {
        var original = Encoding.Latin1.GetString(Create([TextAt(72, 700, "Still readable")]));
        var offset = original.Length;
        var hostile = original + $"99 0 obj\n<< /Type /XRef /Size 100 /W [0 0 0] /Index [0 2000000000 0 2000000000] /Length 0 >>\nstream\n\nendstream\nendobj\nstartxref\n{offset}\n%%EOF\n";

        var watch = Stopwatch.StartNew();
        using var document = PdfDocument.Open(Encoding.Latin1.GetBytes(hostile));
        Assert.True(document.WasRepaired);
        Assert.Equal("Still readable", document.Pages[0].ExtractText());
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"Opening took {watch.Elapsed}.");
    }

    [Fact]
    public void Predictors_WithHugeColumnCounts_DoNotOverflow()
    {
        var parameters = Assert.IsType<PdfDictionary>(new PdfObjectParser(new PdfLexer("<< /Predictor 12 /Columns 1000000000 /Colors 4 >>"u8.ToArray())).ReadObject());
        var decoded = PredictorDecoder.Apply([2, 1, 2, 3], parameters, DirectObjectResolver.Instance);
        Assert.True(decoded.Length <= 3);
    }

    [Fact]
    public void LoneSurrogatesInToUnicode_BecomeReplacementCharacters()
    {
        var builder = new TestPdfBuilder();
        var font = AddCidFont(builder, "2 beginbfchar\n<0001> <D800>\n<0002> <0041>\nendbfchar");
        var bytes = SinglePage(builder, $"<< /Font << /F2 {font} 0 R >> >>", "BT /F2 10 Tf 72 700 Td <00010002> Tj ET");

        using var document = PdfDocument.Open(bytes);
        Assert.Equal(Replacement + "A", document.Pages[0].ExtractText());
        Assert.Single(document.Search("a"));
    }

    [Fact]
    public void MatchesEndingWithAnAstralCharacter_KeepTheWholeSurrogatePair()
    {
        var emoji = char.ConvertFromUtf32(0x1F600);
        var builder = new TestPdfBuilder();
        var font = AddCidFont(builder, "2 beginbfchar\n<0001> <0041>\n<0002> <D83DDE00>\nendbfchar");
        var bytes = SinglePage(builder, $"<< /Font << /F2 {font} 0 R >> >>", "BT /F2 10 Tf 72 700 Td <000100020001> Tj ET");

        using var document = PdfDocument.Open(bytes);
        var hit = Assert.Single(document.Search("a" + emoji));
        Assert.Equal("A" + emoji, hit.Text);
        Assert.Equal("A" + emoji + "A", hit.Context);
    }

    [Fact]
    public void ObjectsFreedByAnUpdate_StayDeleted()
    {
        var original = Create([TextAt(72, 700, "Deleted text")]);
        var text = Encoding.Latin1.GetString(original);
        var previous = text[(text.LastIndexOf("startxref", StringComparison.Ordinal) + 9)..].Trim().Split('\n')[0].Trim();
        var root = text[(text.IndexOf("/Root ", StringComparison.Ordinal) + 6)..].Split(' ')[0];
        var contentNumber = 3;
        var xref = text.Length;
        var update = text + $"xref\n{contentNumber} 1\n0000000000 00001 f \ntrailer\n<< /Size 10 /Root {root} 0 R /Prev {previous} >>\nstartxref\n{xref}\n%%EOF\n";

        using var document = PdfDocument.Open(Encoding.Latin1.GetBytes(update));
        Assert.False(document.WasRepaired);
        Assert.Equal(string.Empty, document.Pages[0].ExtractText());
    }

    [Fact]
    public void EmptyPageTreeNodes_AreNotCountedAsPages()
    {
        var builder = new TestPdfBuilder();
        var font = builder.Add(MonoFont());
        var content = builder.AddStream(TextAt(72, 700, "Only page"));
        var root = builder.Reserve();
        var empty = builder.Add($"<< /Type /Pages /Parent {root} 0 R /Count 0 >>");
        var page = builder.Add($"<< /Type /Page /Parent {root} 0 R /Resources << /Font << /F1 {font} 0 R >> >> /Contents {content} 0 R >>");
        builder.Set(root, $"<< /Type /Pages /Kids [{empty} 0 R {page} 0 R] /Count 1 >>");
        var catalog = builder.Add($"<< /Type /Catalog /Pages {root} 0 R >>");

        using var document = PdfDocument.Open(builder.Build(catalog));
        Assert.Equal("Only page", Assert.Single(document.Pages).ExtractText());
    }

    [Fact]
    public void SavesBeyondTheStateStackLimit_DoNotUnbalanceRestores()
    {
        var content = "q 2 0 0 2 0 0 cm " + string.Concat(Enumerable.Repeat("q ", 1030)) + string.Concat(Enumerable.Repeat("Q ", 1030))
            + TextAt(10, 10, "x") + " Q";
        using var document = TestDocuments.Open(content);
        Assert.Equal(20, Assert.Single(document.Pages[0].GetText().Glyphs).Bounds.Left, 3);
    }

    [Fact]
    public void GlyphsAtInfiniteCoordinates_AreSkippedWithAWarning()
    {
        var huge = "1" + new string('0', 200);
        using var document = TestDocuments.Open($"{huge} 0 0 {huge} 0 0 cm {huge} 0 0 {huge} 0 0 cm " + TextAt(1, 1, "x"));
        var text = document.Pages[0].GetText();
        Assert.Empty(text.Glyphs);
        Assert.Contains(text.Warnings, w => w.Contains("non-finite", StringComparison.Ordinal));
    }

    [Fact]
    public void PageBudgets_StopRunawayPages()
    {
        var bytes = Create([TextAt(72, 700, "0123456789")]);
        using var glyphs = PdfDocument.Open(bytes, new PdfOpenOptions { MaxGlyphsPerPage = 5 });
        Assert.Throws<PdfLimitExceededException>(() => glyphs.Pages[0].GetText());
        using var operations = PdfDocument.Open(bytes, new PdfOpenOptions { MaxOperationsPerPage = 3 });
        Assert.Throws<PdfLimitExceededException>(() => operations.Pages[0].GetText());
        using var content = PdfDocument.Open(bytes, new PdfOpenOptions { MaxPageContentBytes = 10 });
        Assert.Throws<PdfLimitExceededException>(() => content.Pages[0].GetText());
    }

    [Fact]
    public void FormFanOut_IsBoundedByTheOperationBudget()
    {
        var builder = new TestPdfBuilder();
        var font = builder.Add(MonoFont());
        var leaf = builder.AddStream(TextAt(0, 0, "x"), "/Type /XObject /Subtype /Form /BBox [0 0 10 10]");
        var calls = string.Concat(Enumerable.Repeat("/L Do ", 200));
        var fan = builder.AddStream(calls, $"/Type /XObject /Subtype /Form /BBox [0 0 10 10] /Resources << /Font << /F1 {font} 0 R >> /XObject << /L {leaf} 0 R >> >>");
        var bytes = SinglePage(builder, $"<< /XObject << /F {fan} 0 R >> >>", string.Concat(Enumerable.Repeat("/F Do ", 200)));

        using var document = PdfDocument.Open(bytes, new PdfOpenOptions { MaxOperationsPerPage = 100_000 });
        Assert.Throws<PdfLimitExceededException>(() => document.Pages[0].GetText());
    }

    [Fact]
    public void Cancellation_StopsALongPage()
    {
        using var document = TestDocuments.Open(string.Concat(Enumerable.Repeat("q Q ", 5000)));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => document.Pages[0].GetText(cancellation.Token));
    }

    [Fact]
    public void PageTextCache_CanBeDisabled()
    {
        var bytes = Create([TextAt(72, 700, "cached")]);
        using var cached = PdfDocument.Open(bytes);
        Assert.Same(cached.Pages[0].GetText(), cached.Pages[0].GetText());
        using var uncached = PdfDocument.Open(bytes, new PdfOpenOptions { CachePageText = false });
        Assert.NotSame(uncached.Pages[0].GetText(), uncached.Pages[0].GetText());
    }

    [Fact]
    public void SlightlySkewedWords_StayOnOneLine()
    {
        static string Word(double degrees, double x, double y, string text)
        {
            var radians = degrees * Math.PI / 180;
            return string.Create(CultureInfo.InvariantCulture,
                $"BT /F1 10 Tf {Math.Cos(radians):F8} {Math.Sin(radians):F8} {-Math.Sin(radians):F8} {Math.Cos(radians):F8} {x} {y} Tm ({text}) Tj ET\n");
        }

        Assert.Equal("hello world", TestDocuments.Open(Word(0.49, 72, 700, "hello") + Word(0.51, 102, 700.27, "world")).Pages[0].ExtractText());
    }

    [Fact]
    public void KeywordIndex_FindsTheNextOccurrence()
    {
        var index = new KeywordIndex("a endstream b endstream"u8, "endstream"u8);
        Assert.Equal(2, index.NextAtOrAfter(0));
        Assert.Equal(14, index.NextAtOrAfter(3));
        Assert.Equal(-1, index.NextAtOrAfter(15));
    }

    [Fact]
    public void UnknownGlyphNames_GiveReplacementCharactersRatherThanGuesses()
    {
        var font = MonoFont(encoding: "<< /BaseEncoding /WinAnsiEncoding /Differences [68 /g99] >>");
        using var document = PdfDocument.Open(Create([TextAt(72, 700, "DE")], new Dictionary<string, string> { ["F1"] = font }));
        Assert.Equal(Replacement + "E", document.Pages[0].ExtractText());
    }
}
