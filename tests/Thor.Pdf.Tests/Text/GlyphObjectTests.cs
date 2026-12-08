// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using System.Text;
using Thor.Pdf.Document;
using Thor.Pdf.Geometry;
using Thor.Pdf.Tests.TestSupport;
using Thor.Pdf.Text;

namespace Thor.Pdf.Tests.Text;

/// <summary>
/// The public glyph objects of a page: they are created on the first read of <c>Glyphs</c>, once for the whole page,
/// and every later read, from any thread, gets the same collections and the same objects.
/// </summary>
public sealed class GlyphObjectTests
{
    private const int Lines = 12;

    [Fact]
    public void GlyphObjects_AreCreatedByTheFirstReadOfGlyphs_NotByExtractionOrSearch()
    {
        using var document = PdfDocument.Open(CreateDocument());
        var page = document.Pages[0];
        Assert.NotEmpty(page.ExtractText());
        Assert.NotEmpty(page.Search("ipsum"));
        var text = page.GetText();

        var firstRead = MeasureAllocations(() => _ = text.Glyphs[0]);
        var secondRead = MeasureAllocations(() => _ = text.Glyphs[^1]);

        Assert.True(firstRead >= 32 * Lines * 60, string.Create(CultureInfo.InvariantCulture, $"The first read of Glyphs allocated {firstRead} bytes: the glyph objects already existed."));
        Assert.Equal(0, secondRead);
    }

    [Fact]
    public void Glyphs_ReadFromManyThreadsAtOnce_AreTheSameObjects()
    {
        const int Threads = 8;
        for (var round = 0; round < 20; round++)
        {
            using var document = PdfDocument.Open(CreateDocument());
            var text = document.Pages[0].GetText();
            using var start = new Barrier(Threads);
            var seen = new (IReadOnlyList<PdfTextGlyph> Page, IReadOnlyList<PdfTextGlyph> Line)[Threads];
            var threads = Enumerable.Range(0, Threads).Select(index => new Thread(() =>
            {
                start.SignalAndWait();

                // Half the threads reach the glyphs through a line first, the other half through the page.
                var line = index % 2 == 0 ? text.Lines[index % Lines].Glyphs : null;
                seen[index] = (text.Glyphs, line ?? text.Lines[index % Lines].Glyphs);
            })).ToList();
            threads.ForEach(thread => thread.Start());
            threads.ForEach(thread => thread.Join());

            for (var index = 0; index < Threads; index++)
            {
                Assert.Same(text.Glyphs, seen[index].Page);
                Assert.Same(text.Lines[index % Lines].Glyphs, seen[index].Line);
            }

            for (var i = 0; i < text.Lines.Count; i++)
            {
                var first = text.Lines[i].Glyphs[0];
                Assert.Same(text.Glyphs[text.GlyphIndexAt(text.Lines[i].StartIndex)], first);
            }
        }
    }

    /// <summary>Line texts are taken from the page text on first read (OPT-22, an approved change): the extraction copies none.</summary>
    [Fact]
    public void LineTexts_AreCreatedByTheirFirstRead_AndAreTheSlicesOfThePageText()
    {
        using var document = PdfDocument.Open(CreateDocument());
        var text = document.Pages[0].GetText();
        var line = text.Lines[3];

        var firstRead = MeasureAllocations(() => _ = line.Text);
        var secondRead = MeasureAllocations(() => _ = line.Text);

        Assert.True(firstRead >= 2 * line.Text.Length, string.Create(CultureInfo.InvariantCulture, $"The first read of a line text allocated {firstRead} bytes: the text already existed."));
        Assert.Equal(0, secondRead);
        Assert.Same(line.Text, line.Text);
        Assert.All(text.Lines, l => Assert.Equal(text.Text.Substring(l.StartIndex, l.Text.Length), l.Text));
        Assert.Equal(text.Text, string.Join('\n', text.Lines.Select(l => l.Text)));
    }

    [Fact]
    public void LineTexts_ReadFromManyThreadsAtOnce_AreTheSameStrings()
    {
        const int Threads = 8;
        for (var round = 0; round < 20; round++)
        {
            using var document = PdfDocument.Open(CreateDocument());
            var text = document.Pages[0].GetText();
            using var start = new Barrier(Threads);
            var seen = new string[Threads][];
            var threads = Enumerable.Range(0, Threads).Select(index => new Thread(() =>
            {
                start.SignalAndWait();
                seen[index] = [.. text.Lines.Select(line => line.Text)];
            })).ToList();
            threads.ForEach(thread => thread.Start());
            threads.ForEach(thread => thread.Join());

            Assert.All(seen, texts => Assert.All(texts.Zip(text.Lines), pair => Assert.Same(pair.Second.Text, pair.First)));
        }
    }

    /// <summary>A page of 40 lines, 2,880 glyphs: several blocks when the page is read without the cache, one array with it.</summary>
    [Fact]
    public void PageText_IsTheSameWithOrWithoutThePageCache()
    {
        var pdf = CreateDocument(40);
        using var cached = PdfDocument.Open(pdf);
        using var uncached = PdfDocument.Open(pdf, new PdfOpenOptions { CachePageText = false });
        var withCache = cached.Pages[0].GetText();
        var withoutCache = uncached.Pages[0].GetText();

        Assert.Equal(2880, withCache.Glyphs.Count);
        Assert.Equal(withCache.Text, withoutCache.Text);
        Assert.Equal(Describe(withCache), Describe(withoutCache));
    }

    /// <summary>The text of the whole document does not fill the page cache, and uses the pages already in it.</summary>
    [Fact]
    public void DocumentText_KeepsNoNewPage_AndReusesThoseKept()
    {
        var pdf = TestDocuments.Create([PageContent(3), PageContent(5)]);
        using var document = PdfDocument.Open(pdf);
        var kept = document.Pages[0].GetText();

        var text = document.ExtractText();

        Assert.False(document.Pages[1].IsTextKept);
        Assert.Equal(kept.Text + "" + document.Pages[1].GetText().Text, text);
        Assert.Same(kept, document.Pages[0].GetText());
        Assert.True(document.Pages[1].IsTextKept);
    }

    /// <summary>
    /// Many cached pages of 1 to 40 lines, so that their records may share storage (OPT-24), read at once by 8 threads,
    /// each in its own order: every page keeps its own text, glyphs and lines, as when read without the cache.
    /// </summary>
    [Fact]
    public void ManyPages_ReadFromManyThreadsAtOnce_AreTheSameWithOrWithoutThePageCache()
    {
        const int Threads = 8;
        int[] lineCounts = [.. Enumerable.Range(0, 120).Select(page => page % 7 == 0 ? 40 : 1 + (page % 4))];
        var pdf = TestDocuments.Create([.. lineCounts.Select(PageContent)]);
        using var uncached = PdfDocument.Open(pdf, new PdfOpenOptions { CachePageText = false });
        var expected = uncached.Pages.Select(page => page.GetText()).ToList();
        using var cached = PdfDocument.Open(pdf);
        using var start = new Barrier(Threads);
        var seen = new PdfPageText[Threads][];
        var threads = Enumerable.Range(0, Threads).Select(index => new Thread(() =>
        {
            var texts = new PdfPageText[lineCounts.Length];
            start.SignalAndWait();
            for (var i = 0; i < texts.Length; i++)
            {
                var page = ((i * 37) + (index * 11)) % texts.Length;
                texts[page] = cached.Pages[page].GetText();
            }

            seen[index] = texts;
        })).ToList();
        threads.ForEach(thread => thread.Start());
        threads.ForEach(thread => thread.Join());

        Assert.All(seen, texts => Assert.All(texts.Zip(seen[0]), pair => Assert.Same(pair.Second, pair.First)));
        for (var page = 0; page < expected.Count; page++)
        {
            Assert.Equal(expected[page].Text, seen[0][page].Text);
            Assert.Equal(Describe(expected[page]), Describe(seen[0][page]));
            Assert.Equal(expected[page].Lines.Select(line => (line.Text, line.Bounds)), seen[0][page].Lines.Select(line => (line.Text, line.Bounds)));
        }
    }

    /// <summary>
    /// Pages of every size around the limits of <see cref="GlyphRecordArena"/> take their records from the same arena,
    /// small ones sharing arrays (OPT-24): once all are written, each still holds its own records.
    /// </summary>
    [Fact]
    public void RecordArena_GivesEveryPageRecordsOfItsOwn()
    {
        // The first 1,000 fills an array of 1,000 exactly, the next two one of 2,000: the page after each starts a new array.
        int[] counts = [1000, 1000, 1000, 1000, 96, 1, 0, 50, 50, 1062, 1063, 3000, 4095, 4096, 50, 2047, 2049, 1, 5000];
        var arena = new GlyphRecordArena();
        var pages = counts.Select(count => new GlyphRecordBlocks(count, arena)).ToArray();
        for (var page = 0; page < pages.Length; page++)
        {
            for (var i = 0; i < counts[page]; i++)
            {
                pages[page][i] = new GlyphRecord(default, page, 0, (page * 10_000) + i);
            }
        }

        for (var page = 0; page < pages.Length; page++)
        {
            Assert.Equal(counts[page], pages[page].Count);
            for (var i = 0; i < counts[page]; i++)
            {
                Assert.Equal((page * 10_000) + i, pages[page][i].ContentOrder);
            }
        }
    }

    /// <summary>
    /// A small document takes no large shared array: one of 320 KiB per document made the GC run full collections
    /// on small real files. Shared arrays start at the size of the first page and double.
    /// </summary>
    [Fact]
    public void RecordArena_GrowsFromTheFirstPage()
    {
        var arena = new GlyphRecordArena();
        int[] lengths = [.. new[] { 50, 50, 50, 50, 300 }.Select(count => arena.Take(count).Array!.Length)];
        Assert.Equal([50, 100, 100, 200, 400], lengths);
    }

    /// <summary>Every cached page keeps one record per glyph: a field added here costs every glyph of every page kept (OPT-22).</summary>
    [Fact]
    public void GlyphRecord_TakesEightyBytes() => Assert.Equal(80, System.Runtime.CompilerServices.Unsafe.SizeOf<GlyphRecord>());

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(512, false)]
    [InlineData(513, false)]
    [InlineData(1024, false)]
    [InlineData(1025, false)]
    [InlineData(1500, false)]
    [InlineData(0, true)]
    [InlineData(1500, true)]
    [InlineData(5000, true)]
    public void RecordBlocks_HoldEveryRecordAtItsIndex(int count, bool longLived)
    {
        var records = new GlyphRecordBlocks(count, longLived ? new GlyphRecordArena() : null);
        for (var i = 0; i < count; i++)
        {
            records[i] = new GlyphRecord(default, i, 0, i);
        }

        Assert.Equal(count, records.Count);
        Assert.All(Enumerable.Range(0, count), i => Assert.Equal(i, records[i].ContentOrder));
    }

    private static List<(int Order, string Text, string Font, double Size, PdfQuad Quad, int Line)> Describe(PdfPageText page) =>
        [.. page.Glyphs.Select((glyph, index) => (glyph.ContentOrder, glyph.Text, glyph.FontName, glyph.FontSize, glyph.Quad, page.LineIndexOf(index)))];

    /// <summary>Lines of about 72 glyphs, twelve unless told otherwise, with the <c>'</c> operator.</summary>
    private static byte[] CreateDocument(int lines = Lines) => TestDocuments.Create([PageContent(lines)]);

    private static string PageContent(int lines)
    {
        var content = new StringBuilder("BT /F1 10 Tf 12 TL 50 760 Td\n");
        for (var line = 0; line < lines; line++)
        {
            content.Append(CultureInfo.InvariantCulture, $"(Lorem ipsum dolor sit amet, l'ecole 2026-{(line % 12) + 1:D2} consectetur adipiscing elit.) '\n");
        }

        return content.Append("ET").ToString();
    }

    private static long MeasureAllocations(Action action)
    {
        var before = GC.GetAllocatedBytesForCurrentThread();
        action();
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }
}
