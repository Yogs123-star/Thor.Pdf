// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using BenchmarkDotNet.Attributes;
using Thor.Pdf.Document;

namespace Thor.Pdf.Benchmarks;

/// <summary>Opening a document held in memory and extracting the text of every page, for each document of the corpus.</summary>
[MemoryDiagnoser]
public class ExtractionBenchmarks
{
    private byte[] _pdf = [];

    [ParamsSource(nameof(Documents))]
    public string Document { get; set; } = Corpus.Helvetica;

    public static IEnumerable<string> Documents => Corpus.All;

    [GlobalSetup]
    public void Setup()
    {
        _pdf = Corpus.Load(Document);
        Corpus.Validate(Document, _pdf);
    }

    [Benchmark(Description = "Open and extract every page")]
    public int OpenAndExtract()
    {
        using var document = PdfDocument.Open(_pdf);
        return document.ExtractText().Length;
    }

    /// <summary>What opening costs before any page is read: the repair path (OPT-14) and the font loading of the first page.</summary>
    [Benchmark(Description = "Open and extract the first page")]
    public int OpenAndExtractFirstPage()
    {
        using var document = PdfDocument.Open(_pdf);
        return document.Pages[0].ExtractText().Length;
    }

    /// <summary>The same from a stream, which is copied into memory first (OPT-12).</summary>
    [Benchmark(Description = "Open from a stream and extract the first page")]
    public int OpenFromStreamAndExtractFirstPage()
    {
        using var stream = new MemoryStream(_pdf, writable: false);
        using var document = PdfDocument.Open(stream);
        return document.Pages[0].ExtractText().Length;
    }
}
