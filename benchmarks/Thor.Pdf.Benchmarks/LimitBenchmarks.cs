// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using BenchmarkDotNet.Attributes;
using Thor.Pdf.Document;

namespace Thor.Pdf.Benchmarks;

/// <summary>How long a hostile file keeps the reader busy before the default safety limits stop it.</summary>
[MemoryDiagnoser]
public class LimitBenchmarks
{
    private byte[] _bomb = [];

    [GlobalSetup]
    public void Setup()
    {
        _bomb = HostilePdf.OperationBomb();
        using var document = PdfDocument.Open(_bomb);
        string? reason = null;
        try
        {
            document.Pages[0].GetText();
        }
        catch (PdfLimitExceededException ex)
        {
            reason = ex.Message;
        }

        Corpus.Check("operation-bomb", reason?.Contains("content operators", StringComparison.Ordinal) == true, "the page was not stopped by the operation limit");
    }

    [Benchmark(Description = "Operation bomb: nested forms stopped at 10 million operators")]
    public int ReadUntilLimit()
    {
        using var document = PdfDocument.Open(_bomb);
        try
        {
            document.Pages[0].GetText();
            return 0;
        }
        catch (PdfLimitExceededException)
        {
            return 1;
        }
    }
}
