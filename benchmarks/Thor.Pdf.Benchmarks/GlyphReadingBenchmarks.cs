// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using BenchmarkDotNet.Attributes;
using Thor.Pdf.Document;

namespace Thor.Pdf.Benchmarks;

/// <summary>
/// Extraction followed by a read of every glyph, as a caller that draws or exports glyph boxes does. A page creates
/// its glyph objects on the first read of its glyphs, so this measures their creation on top of the extraction.
/// </summary>
[MemoryDiagnoser]
public class GlyphReadingBenchmarks
{
    private byte[] _pdf = [];

    [Params(Corpus.Helvetica, Corpus.Cid)]
    public string Document { get; set; } = Corpus.Helvetica;

    [GlobalSetup]
    public void Setup()
    {
        _pdf = Corpus.Load(Document);
        Corpus.Validate(Document, _pdf);
    }

    [Benchmark(Description = "Extract every page and read every glyph")]
    public double ExtractAndReadGlyphs()
    {
        using var document = PdfDocument.Open(_pdf);
        var sum = 0.0;
        foreach (var page in document.Pages)
        {
            foreach (var glyph in page.GetText().Glyphs)
            {
                sum += glyph.Bounds.Left + glyph.FontSize + glyph.Text.Length;
            }
        }

        return sum;
    }
}
