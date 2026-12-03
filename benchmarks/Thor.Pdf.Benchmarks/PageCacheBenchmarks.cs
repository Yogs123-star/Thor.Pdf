// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using BenchmarkDotNet.Attributes;
using Thor.Pdf.Document;

namespace Thor.Pdf.Benchmarks;

/// <summary>
/// The cost of keeping the text of every page alive. With the page cache (the default), the glyphs of each page
/// survive until the document is closed, so the GC promotes and copies them; without it, they die young.
/// </summary>
[MemoryDiagnoser]
public class PageCacheBenchmarks
{
    private static readonly PdfOpenOptions WithoutCache = new() { CachePageText = false };

    private byte[] _pdf = [];

    [Params(Corpus.Helvetica, Corpus.Cid, Corpus.SmallPages)]
    public string Document { get; set; } = Corpus.Helvetica;

    [GlobalSetup]
    public void Setup()
    {
        _pdf = Corpus.Load(Document);
        Corpus.Validate(Document, _pdf);
        Corpus.Check(Document, Corpus.ExtractText(_pdf, WithoutCache) == Corpus.ExtractText(_pdf), "the text differs without the page cache");
        using var uncached = PdfDocument.Open(_pdf, WithoutCache);
        Corpus.Check(Document, !ReferenceEquals(uncached.Pages[0].GetText(), uncached.Pages[0].GetText()), "pages are still cached");
    }

    [Benchmark(Baseline = true, Description = "Extract every page, page cache on (default)")]
    public int CacheOn() => Extract(PdfOpenOptions.Default);

    [Benchmark(Description = "Extract every page, page cache off")]
    public int CacheOff() => Extract(WithoutCache);

    private int Extract(PdfOpenOptions options)
    {
        using var document = PdfDocument.Open(_pdf, options);
        return document.ExtractText().Length;
    }
}
