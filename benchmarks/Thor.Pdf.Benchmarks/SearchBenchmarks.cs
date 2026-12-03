// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using BenchmarkDotNet.Attributes;
using Thor.Pdf.Document;
using Thor.Pdf.Search;

namespace Thor.Pdf.Benchmarks;

/// <summary>Search over the pages of <see cref="Corpus.Helvetica"/>, read once beforehand and kept in the page cache.</summary>
[MemoryDiagnoser]
public class SearchBenchmarks
{
    private PdfDocument _warm = null!;

    /// <summary>Every line of the document holds one match of each query.</summary>
    private const int ExpectedHits = 8000;

    private string[] _pageTexts = [];

    private string[] _cyrillicTexts = [];

    [GlobalSetup]
    public void Setup()
    {
        _warm = PdfDocument.Open(Corpus.Load(Corpus.Helvetica));
        _pageTexts = [.. _warm.Pages.Select(page => page.ExtractText())];
        _cyrillicTexts = [.. _pageTexts.Select(ToCyrillic)];
        Corpus.Check(Corpus.Helvetica, SearchPlain() == ExpectedHits && SearchIgnoringDiacritics() == ExpectedHits && SearchRegex() == ExpectedHits, "a query does not find one match per line");
    }

    [GlobalCleanup]
    public void Cleanup() => _warm.Dispose();

    [Benchmark(Description = "Search plain text, cached pages")]
    public int SearchPlain() => _warm.Search("lorem ipsum").Count();

    [Benchmark(Description = "Search ignoring diacritics, cached pages")]
    public int SearchIgnoringDiacritics() => _warm.Search("ecole", new PdfSearchOptions { IgnoreDiacritics = true }).Count();

    [Benchmark(Description = "Search regex, cached pages")]
    public int SearchRegex() => _warm.Search(@"\d{4}-\d{2}", new PdfSearchOptions { UseRegex = true }).Count();

    /// <summary>What the first search on each page pays, once per combination of settings: its text normalized (OPT-10). Later searches take it from a cache.</summary>
    [Benchmark(Description = "Normalize every page for a first search")]
    public int NormalizeEveryPage() => Normalize(new SearchNormalizer(foldCase: true, removeDiacritics: false, joinHyphens: true, lineBreaksAsSpaces: true));

    [Benchmark(Description = "Normalize every page for a first search, ignoring diacritics")]
    public int NormalizeEveryPageIgnoringDiacritics() => Normalize(new SearchNormalizer(foldCase: true, removeDiacritics: true, joinHyphens: true, lineBreaksAsSpaces: true));

    /// <summary>The same pages in Cyrillic, where every letter is outside ASCII and goes through the slow fold (OPT-10).</summary>
    [Benchmark(Description = "Normalize every page for a first search, Cyrillic text")]
    public int NormalizeEveryCyrillicPage() => Normalize(new SearchNormalizer(foldCase: true, removeDiacritics: false, joinHyphens: true, lineBreaksAsSpaces: true), _cyrillicTexts);

    /// <summary>What a result list does: every hit has its context shown and its areas highlighted (OPT-09).</summary>
    [Benchmark(Description = "Search plain text and read every hit, cached pages")]
    public int SearchPlainAndReadHits()
    {
        var total = 0;
        foreach (var hit in _warm.Search("lorem ipsum"))
        {
            total += hit.Context.Length + hit.Rectangles.Count + hit.Quads.Count;
        }

        return total;
    }

    private int Normalize(SearchNormalizer normalizer) => Normalize(normalizer, _pageTexts);

    private static int Normalize(SearchNormalizer normalizer, string[] texts)
    {
        var total = 0;
        foreach (var text in texts)
        {
            total += normalizer.Normalize(text).Text.Length;
        }

        return total;
    }

    /// <summary>Latin letters become the Cyrillic letters at the same offset (a to U+0430, A to U+0410), so the text keeps its shape.</summary>
    private static string ToCyrillic(string text) => string.Create(text.Length, text, static (span, source) =>
    {
        for (var i = 0; i < source.Length; i++)
        {
            var c = source[i];
            span[i] = c switch
            {
                >= 'a' and <= 'z' => (char)(0x430 + (c - 'a')),
                >= 'A' and <= 'Z' => (char)(0x410 + (c - 'A')),
                _ => c,
            };
        }
    });
}
