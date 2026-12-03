// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using BenchmarkDotNet.Attributes;
using Thor.Pdf.Document;
using Thor.Pdf.Objects;
using Thor.Pdf.Text;

namespace Thor.Pdf.Benchmarks;

/// <summary>
/// The stages of page extraction measured one at a time on a document already open, with its fonts loaded: decoding
/// the content streams, splitting them into operations, running the text operators, and laying out the glyphs.
/// Running the operators includes splitting, since the interpreter pulls operations as it goes. Unlike
/// <see cref="PdfPage.GetText()"/>, decoding skips the concatenation of content parts and the decoded bytes are not
/// counted against the page budget, so the stages add up to slightly less than a real extraction.
/// </summary>
[MemoryDiagnoser]
public class ExtractionStageBenchmarks
{
    private PdfDocument _document = null!;
    private List<PageNode> _pages = [];
    private byte[][] _contents = [];
    private (EmittedGlyph[] Glyphs, string[] FontNames)[] _glyphs = [];

    [Params(Corpus.Helvetica, Corpus.Cid, Corpus.Disordered)]
    public string Document { get; set; } = Corpus.Helvetica;

    [GlobalSetup]
    public void Setup()
    {
        var pdf = Corpus.Load(Document);
        Corpus.Validate(Document, pdf);
        _document = PdfDocument.Open(pdf);
        _pages = PageTree.Collect(_document.Reader);
        _contents = [.. _pages.Select(DecodeContent)];
        _glyphs = [.. _pages.Select((page, index) => RunOperators(page, _contents[index]))];
        var stagedText = string.Join('\f', _glyphs.Select((page, index) => TextLayoutEngine.Build(index + 1, page.Glyphs, page.FontNames, []).Text));
        Corpus.Check(Document, stagedText == Corpus.ExtractText(pdf), "the stages do not rebuild the text of a real extraction");
    }

    [GlobalCleanup]
    public void Cleanup() => _document.Dispose();

    [Benchmark(Description = "1. Decode content streams")]
    public int Decode()
    {
        var bytes = 0;
        foreach (var page in _pages)
        {
            bytes += DecodeContent(page).Length;
        }

        return bytes;
    }

    [Benchmark(Description = "2. Split content into operations")]
    public int Split()
    {
        var operations = 0;
        foreach (var content in _contents)
        {
            var reader = new ContentStreamReader(content);
            while (reader.Read())
            {
                operations += reader.Operands.Length;
            }
        }

        return operations;
    }

    [Benchmark(Description = "3. Run text operators (includes 2)")]
    public int Interpret()
    {
        var glyphs = 0;
        for (var i = 0; i < _pages.Count; i++)
        {
            using var interpreter = CreateInterpreter();
            interpreter.Run(_contents[i], _pages[i].Resources);
            glyphs += interpreter.Glyphs.Length;
        }

        return glyphs;
    }

    [Benchmark(Description = "4. Lay out glyphs into lines")]
    public int Layout()
    {
        var characters = 0;
        for (var i = 0; i < _glyphs.Length; i++)
        {
            characters += TextLayoutEngine.Build(i + 1, _glyphs[i].Glyphs, _glyphs[i].FontNames, []).Text.Length;
        }

        return characters;
    }

    /// <summary>The benchmark documents have one content stream per page, so no concatenation is needed.</summary>
    private byte[] DecodeContent(PageNode page) =>
        _document.Reader.Resolve(page.Page.Get("Contents")) is PdfStream stream
            ? _document.Reader.DecodeStream(stream)
            : throw new InvalidOperationException("A benchmark page has no single content stream.");

    /// <summary>The glyphs of a page, copied out of the interpreter's pooled buffer so that the layout stage can reuse them.</summary>
    private (EmittedGlyph[] Glyphs, string[] FontNames) RunOperators(PageNode page, byte[] content)
    {
        using var interpreter = CreateInterpreter();
        interpreter.Run(content, page.Resources);
        return (interpreter.Glyphs.ToArray(), [.. interpreter.FontNames]);
    }

    private TextInterpreter CreateInterpreter()
    {
        var options = _document.Options;
        return new TextInterpreter(_document.Reader, _document.Fonts, options.MaxFormXObjectDepth, new PageBudget(options, CancellationToken.None));
    }
}
