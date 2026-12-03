// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using Thor.Pdf.Document;
using Thor.Pdf.Tests.TestSupport;

namespace Thor.Pdf.Tests.Performance;

/// <summary>
/// Guards against allocation regressions in search. The bound is the measured cost plus a small margin; lower it
/// whenever an optimization reduces the cost.
/// </summary>
public sealed class SearchAllocationTests
{
    /// <summary>Bytes allocated per hit to search cached pages and read the context and areas of every hit, measured in Release: 2,077.2 before OPT-09, 460.0 after.</summary>
    private const double MaxBytesPerHit = 500;

    private const int Pages = 3;
    private const int LinesPerPage = 40;

    [OptimizedBuildFact]
    public void SearchAndReadEveryHit_StaysWithinTheAllocationBudgetPerHit()
    {
        var line = "lorem ipsum dolor sit amet, consectetur lorem ipsum adipiscing elit";
        var page = string.Concat(Enumerable.Range(0, LinesPerPage).Select(i => TestDocuments.TextAt(72, 750 - (i * 15), line)));
        using var document = PdfDocument.Open(TestDocuments.Create(Enumerable.Repeat(page, Pages).ToList()));
        _ = document.ExtractText();
        var hits = SearchAndRead(document);
        Assert.Equal(Pages * LinesPerPage * 2, hits);

        var before = GC.GetAllocatedBytesForCurrentThread();
        SearchAndRead(document);
        var perHit = (double)(GC.GetAllocatedBytesForCurrentThread() - before) / hits;
        Assert.True(perHit <= MaxBytesPerHit, string.Create(CultureInfo.InvariantCulture, $"{perHit:F1} bytes allocated per hit."));
    }

    private static int SearchAndRead(PdfDocument document)
    {
        var hits = 0;
        foreach (var hit in document.Search("lorem ipsum"))
        {
            _ = hit.Context.Length + hit.Rectangles.Count + hit.Quads.Count;
            hits++;
        }

        return hits;
    }
}
