// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using System.Text;
using Thor.Pdf.Document;
using Thor.Pdf.Objects;
using Thor.Pdf.Tests.TestSupport;
using Thor.Pdf.Text;

namespace Thor.Pdf.Tests.Performance;

/// <summary>
/// Guards against allocation regressions in text extraction. The bound is the measured cost plus a small margin; lower
/// it whenever an optimization reduces the cost, so that a later change cannot silently give the gain back.
/// </summary>
public sealed class ExtractionAllocationTests
{
    /// <summary>Bytes allocated per glyph to open the document and extract every page, measured in Release: 890 before lot A1, 744.7 after OPT-16, 335 after OPT-03, 238.1 after OPT-02, 236.6 after OPT-13 point 1, 126.5 after OPT-06, 124.3 after OPT-04, 117.5 after OPT-07, 113.1 after OPT-08, 102.7 after OPT-22, 101.0 after OPT-23.</summary>
    private const double MaxBytesPerGlyph = 110;

    /// <summary>The same for a subset Type 0 font with a ToUnicode CMap, as in the CID benchmark document: 526.1 before OPT-18, 326.1 after, 324.6 after OPT-13 point 1, 214.5 after OPT-06, 191.1 after OPT-04, 188.0 after OPT-05, 158.2 after OPT-07, 136.5 after OPT-08, 135.7 after OPT-21, 125.2 after OPT-22, 106.7 after OPT-23.</summary>
    private const double MaxBytesPerGlyphType0 = 116;

    private const int Pages = 3;
    private const int LinesPerPage = 40;
    private const int GlyphsPerKernedRun = 5;

    private static readonly int[] Kerning = [-15, 10, -25, 5];

    [OptimizedBuildFact]
    public void OpenAndExtract_StaysWithinTheAllocationBudgetPerGlyph() => AssertWithinBudget(CreateDocument(), MaxBytesPerGlyph);

    [OptimizedBuildFact]
    public void OpenAndExtract_Type0Font_StaysWithinTheAllocationBudgetPerGlyph() => AssertWithinBudget(CreateType0Document(), MaxBytesPerGlyphType0);

    /// <summary>The interpreter of a page whose fonts all load builds no fallback font: it used to build one per page, two tables of 256 entries: 4,912 bytes before, 640 after, 776 with the glyph buffer and font table of OPT-06.</summary>
    [OptimizedBuildFact]
    public void PageInterpreter_BuildsNoFallbackFontUpFront()
    {
        using var document = TestDocuments.Open(TestDocuments.TextAt(72, 700, "a"));
        var budget = new PageBudget(document.Options, CancellationToken.None);
        new TextInterpreter(document.Reader, document.Fonts, document.Options.MaxFormXObjectDepth, budget).Dispose();

        // Disposed as a page disposes it, so that its glyph buffer goes back to the pool.
        var bytes = MeasureAllocations(() => new TextInterpreter(document.Reader, document.Fonts, document.Options.MaxFormXObjectDepth, budget).Dispose());
        Assert.True(bytes <= 1024, string.Create(CultureInfo.InvariantCulture, $"{bytes} bytes allocated to create a page interpreter."));
    }

    /// <summary>
    /// Running content operators allocates nothing per operator once the interpreter is created: the operands live in
    /// a reused buffer, and numbers stay values. The operators chosen leave the graphics state record alone: copying
    /// it on <c>cm</c> or <c>Tc</c> is another matter (OPT-05).
    /// </summary>
    [OptimizedBuildFact]
    public void ContentOperators_AllocateNothingPerOperator()
    {
        const int Repeats = 10_000;
        const int OperatorsPerRepeat = 6;
        var content = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("q BT 1 0 0 1 0 0 Tm 2 0 Td ET Q\n", Repeats)));
        using var document = TestDocuments.Open(TestDocuments.TextAt(72, 700, "a"));
        var resources = new PdfDictionary([]);
        RunOperators(document, content, resources);

        var bytes = MeasureAllocations(() => RunOperators(document, content, resources));
        var perOperator = (double)bytes / (Repeats * OperatorsPerRepeat);
        Assert.True(perOperator < 1, string.Create(CultureInfo.InvariantCulture, $"{perOperator:F1} bytes allocated per content operator."));
    }

    /// <summary>
    /// Selecting again the font and size already in use, as writers that draw word by word do before every word,
    /// costs nothing beyond reading its operands: the font comes from the cache without a new delegate, and the
    /// graphics state record (120 bytes) is not copied. The operands are read as often with <c>Td</c>, which allocates
    /// nothing of its own, so the difference is the cost of <c>Tf</c> itself.
    /// </summary>
    [OptimizedBuildFact]
    public void SameFontSelectedAgain_CostsNothingBeyondItsOperands()
    {
        const int Repeats = 10_000;
        using var document = TestDocuments.Open(TestDocuments.TextAt(72, 700, "a"));
        var fonts = new PdfDictionary(new Dictionary<string, PdfObject> { ["F1"] = new PdfReference(new ObjectId(1, 0)) });
        var resources = new PdfDictionary(new Dictionary<string, PdfObject> { ["Font"] = fonts });
        var selections = Encoding.ASCII.GetBytes("/F1 10 Tf\n" + string.Concat(Enumerable.Repeat("/F1 10 Tf\n", Repeats)));
        var moves = Encoding.ASCII.GetBytes("/F1 10 Tf\n" + string.Concat(Enumerable.Repeat("/F1 10 Td\n", Repeats)));
        RunOperators(document, selections, resources);
        RunOperators(document, moves, resources);

        var bytes = MeasureAllocations(() => RunOperators(document, selections, resources)) - MeasureAllocations(() => RunOperators(document, moves, resources));
        var perSelection = (double)bytes / Repeats;
        Assert.True(perSelection < 1, string.Create(CultureInfo.InvariantCulture, $"{perSelection:F1} bytes allocated per repeated font selection, beyond its operands."));
    }

    /// <summary>
    /// Reading the strings of <c>Tj</c> and the arrays of <c>TJ</c> allocates nothing per operator (OPT-23): their bytes
    /// and items live in buffers the content reader reuses. Glyphs are shown with no font selected, so the run measures
    /// reading and placement only; the glyph buffer is reserved once per run.
    /// </summary>
    [OptimizedBuildFact]
    public void ShowOperators_AllocateNothingPerString()
    {
        const int Repeats = 10_000;
        using var document = TestDocuments.Open(TestDocuments.TextAt(72, 700, "a"));
        var resources = new PdfDictionary([]);
        foreach (var operation in new[] { "(abc) Tj\n", "<616263> Tj\n", "(a\\(b\\)c) Tj\n", "[(ab) -120 (c) 30.5 <64>] TJ\n" })
        {
            var content = Encoding.ASCII.GetBytes("BT " + string.Concat(Enumerable.Repeat(operation, Repeats)) + "ET");
            RunOperators(document, content, resources);

            var bytes = MeasureAllocations(() => RunOperators(document, content, resources));
            var perOperator = (double)bytes / Repeats;
            Assert.True(perOperator < 1, string.Create(CultureInfo.InvariantCulture, $"{perOperator:F1} bytes allocated per '{operation.Trim()}'."));
        }
    }

    private static void RunOperators(PdfDocument document, byte[] content, PdfDictionary resources)
    {
        using var interpreter = new TextInterpreter(document.Reader, document.Fonts, document.Options.MaxFormXObjectDepth, new PageBudget(document.Options, CancellationToken.None));
        interpreter.Run(content, resources);
    }

    private static void AssertWithinBudget(byte[] pdf, double maxBytesPerGlyph)
    {
        var glyphs = CountGlyphs(pdf);
        OpenAndExtract(pdf);

        // Keep the cheapest of a few runs: the first calls may still run code the JIT has not optimized yet.
        var bytes = Enumerable.Range(0, 3).Min(_ => MeasureAllocations(() => OpenAndExtract(pdf)));
        var perGlyph = (double)bytes / glyphs;
        Assert.True(perGlyph <= maxBytesPerGlyph, string.Create(CultureInfo.InvariantCulture, $"{perGlyph:F1} bytes allocated per glyph, over the budget of {maxBytesPerGlyph}."));
    }

    private static string LineText(int page, int line) =>
        string.Create(CultureInfo.InvariantCulture, $"Lorem ipsum dolor sit amet, l'ecole {2000 + page}-{(line % 12) + 1:D2} consectetur adipiscing elit.");

    /// <summary>Lines of 72 characters shown with the <c>'</c> operator, as in the Helvetica benchmark document.</summary>
    private static byte[] CreateDocument()
    {
        var pages = new List<string>();
        for (var page = 0; page < Pages; page++)
        {
            var content = new StringBuilder("BT /F1 10 Tf 12 TL 50 760 Td\n");
            for (var line = 0; line < LinesPerPage; line++)
            {
                content.Append('(').Append(LineText(page, line)).Append(") '\n");
            }

            pages.Add(content.Append("ET").ToString());
        }

        return TestDocuments.Create(pages);
    }

    /// <summary>
    /// The same lines in a subset Type 0 font (<c>ABCDEF+TestCID</c>) whose ToUnicode CMap maps printable ASCII with a
    /// bfrange, one kerned <c>TJ</c> array per line, as in the CID benchmark document.
    /// </summary>
    private static byte[] CreateType0Document()
    {
        var builder = new TestPdfBuilder();
        var font = TestDocuments.AddCidFont(builder, "1 beginbfrange\n<0020> <007E> <0020>\nendbfrange", metrics: "/DW 500");
        var pages = new List<string>();
        for (var page = 0; page < Pages; page++)
        {
            var content = new StringBuilder();
            for (var line = 0; line < LinesPerPage; line++)
            {
                content.Append(CultureInfo.InvariantCulture, $"BT /F1 10 Tf 1 0 0 1 50 {760 - (12 * line)} Tm ");
                AppendKernedRun(content, LineText(page, line));
                content.Append(" TJ ET\n");
            }

            pages.Add(content.ToString());
        }

        return TestDocuments.CreatePages(builder, string.Create(CultureInfo.InvariantCulture, $"<< /F1 {font} 0 R >>"), pages);
    }

    /// <summary>Runs of five two-byte codes in hexadecimal, separated by kerning numbers.</summary>
    private static void AppendKernedRun(StringBuilder content, string text)
    {
        content.Append('[');
        for (var i = 0; i < text.Length; i += GlyphsPerKernedRun)
        {
            if (i > 0)
            {
                content.Append(CultureInfo.InvariantCulture, $"{Kerning[i / GlyphsPerKernedRun % Kerning.Length]}");
            }

            content.Append('<');
            foreach (var c in text.AsSpan(i, Math.Min(GlyphsPerKernedRun, text.Length - i)))
            {
                content.Append(CultureInfo.InvariantCulture, $"{(int)c:X4}");
            }

            content.Append('>');
        }

        content.Append(']');
    }

    private static int CountGlyphs(byte[] pdf)
    {
        using var document = PdfDocument.Open(pdf);
        return document.Pages.Sum(page => page.GetText().Glyphs.Count);
    }

    private static int OpenAndExtract(byte[] pdf)
    {
        using var document = PdfDocument.Open(pdf);
        return document.ExtractText().Length;
    }

    private static long MeasureAllocations(Action action)
    {
        var before = GC.GetAllocatedBytesForCurrentThread();
        action();
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }
}
