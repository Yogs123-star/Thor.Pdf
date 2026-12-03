// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Thor.Pdf.Document;

namespace Thor.Pdf.Benchmarks;

/// <summary>
/// The documents the extraction benchmarks run on. Each one is checked before it is measured, so that a benchmark
/// never silently measures a fallback path instead of the one it is named after.
/// </summary>
internal static class Corpus
{
    /// <summary>200 pages of 40 lines in Helvetica, one <c>'</c> operator per line.</summary>
    public const string Helvetica = "helvetica-200p";

    /// <summary>The same text in a subset Type 0 font, one kerned TJ array per line.</summary>
    public const string Cid = "cid-200p";

    /// <summary>2,000 A6 pages of three lines, with object streams and an xref stream.</summary>
    public const string SmallPages = "small-2000p";

    /// <summary>The same file with its xref stream cut off and every stream length wrong, so it must be repaired.</summary>
    public const string Damaged = "damaged-2000p";

    /// <summary>50 pages in Courier drawn out of reading order: a turned label first, lines bottom up, words right to left.</summary>
    public const string Disordered = "disordered-50p";

    /// <summary>tests/Thor.Pdf.Tests/Fixtures/latex-fr.pdf: pdfLaTeX, embedded Type 1 fonts, two pages.</summary>
    public const string Latex = "latex-fixture";

    /// <summary>tests/Thor.Pdf.Tests/Fixtures/edge-invoice.pdf: Microsoft Edge, Type 3 fonts with ToUnicode, one page.</summary>
    public const string Edge = "edge-fixture";

    private const int SmallPageCount = 2000;
    private const int DisorderedPageCount = 50;

    public static IEnumerable<string> All => [Helvetica, Cid, SmallPages, Damaged, Disordered, Latex, Edge];

    public static byte[] Load(string name) => name switch
    {
        Helvetica => SyntheticPdf.Create(pages: 200, linesPerPage: 40),
        Cid => CidPdf.Create(pages: 200, linesPerPage: 40),
        SmallPages => SmallPagesPdf.Create(SmallPageCount),
        Damaged => SmallPagesPdf.Create(SmallPageCount, PdfDamage.MissingXref | PdfDamage.WrongStreamLengths),
        Disordered => DisorderedPdf.Create(DisorderedPageCount),
        Latex => Fixture("latex-fr.pdf"),
        Edge => Fixture("edge-invoice.pdf"),
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, "Unknown benchmark document."),
    };

    /// <summary>Throws when the document does not read as expected.</summary>
    public static void Validate(string name, byte[] pdf)
    {
        using var document = PdfDocument.Open(pdf);
        var text = document.ExtractText();
        Check(name, document.Pages.All(page => page.GetText().Warnings.Count == 0), "pages have warnings");
        Check(name, document.WasRepaired == (name == Damaged), "the repair flag is wrong");
        switch (name)
        {
            case Helvetica:
                Check(name, document.Pages.Count == 200 && text.StartsWith(SyntheticPdf.LineText(0, 0), StringComparison.Ordinal), "unexpected text");
                break;
            case Cid:
                Check(name, text == ExtractText(Load(Helvetica)), "the text differs from the Helvetica document");
                break;
            case SmallPages:
                Check(name, document.Pages.Count == SmallPageCount && document.Pages[^1].ExtractText().StartsWith(SmallPagesPdf.FirstLine(SmallPageCount - 1), StringComparison.Ordinal), "unexpected text");
                break;
            case Damaged:
                Check(name, text == ExtractText(Load(SmallPages)), "the repaired text differs from the intact document");
                break;
            case Disordered:
                Check(name, document.Pages.Count == DisorderedPageCount && document.Pages.All(page => page.ExtractText() == DisorderedPdf.PageText(page.Number - 1)), "a page does not read in reading order");
                break;
            case Latex:
                Check(name, document.Pages.Count == 2 && text.StartsWith("Rapport de reconnaissance", StringComparison.Ordinal), "unexpected text");
                break;
            case Edge:
                Check(name, document.Pages.Count == 1 && text.StartsWith("Facture n° 2026-0042", StringComparison.Ordinal), "unexpected text");
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(name), name, "Unknown benchmark document.");
        }
    }

    /// <summary>The text of a document read through the public API, in a document of its own.</summary>
    public static string ExtractText(byte[] pdf, PdfOpenOptions? options = null)
    {
        using var document = PdfDocument.Open(pdf, options);
        return document.ExtractText();
    }

    /// <summary>Throws when a benchmark would measure something other than what it is named after.</summary>
    public static void Check(string name, bool condition, string problem)
    {
        if (!condition)
        {
            throw new InvalidOperationException($"Benchmark document '{name}' is not read as expected: {problem}.");
        }
    }

    /// <summary>Benchmarks run from a project generated under bin/, so the fixtures are found from the repository root.</summary>
    internal static byte[] Fixture(string fileName)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var path = Path.Combine(directory.FullName, "tests", "Thor.Pdf.Tests", "Fixtures", fileName);
            if (File.Exists(path))
            {
                return File.ReadAllBytes(path);
            }
        }

        throw new FileNotFoundException("The test fixture was not found above the benchmark directory.", fileName);
    }
}
