// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Jobs;
using Thor.Pdf.Document;

namespace Thor.Pdf.Benchmarks;

/// <summary>
/// The pages of one document read one after another, then on every core, under the workstation GC (the default)
/// and the server GC. The speed-up tells whether the GC or the reader's single lock limits parallel reading (OPT-11).
/// Run it without <c>--job</c>: a job given on the command line runs in addition to these two.
/// </summary>
[MemoryDiagnoser]
[Config(typeof(GcConfig))]
public class ParallelBenchmarks
{
    private byte[] _pdf = [];

    [Params(Corpus.Helvetica, Corpus.Cid, Corpus.SmallPages)]
    public string Document { get; set; } = Corpus.Helvetica;

    [GlobalSetup]
    public void Setup()
    {
        _pdf = Corpus.Load(Document);
        Corpus.Validate(Document, _pdf);
        Corpus.Check(Document, Parallel() == Sequential(), "the parallel read gives other text");
    }

    [Benchmark(Baseline = true, Description = "Extract every page, one after another")]
    public int Sequential()
    {
        using var document = PdfDocument.Open(_pdf);
        var length = 0;
        foreach (var page in document.Pages)
        {
            length += page.ExtractText().Length;
        }

        return length;
    }

    [Benchmark(Description = "Extract every page, on every core")]
    public int Parallel()
    {
        using var document = PdfDocument.Open(_pdf);
        var length = 0;
        System.Threading.Tasks.Parallel.ForEach(document.Pages, page => Interlocked.Add(ref length, page.ExtractText().Length));
        return length;
    }

    private sealed class GcConfig : ManualConfig
    {
        public GcConfig()
        {
            AddJob(Job.Default.WithGcServer(false).WithId("WorkstationGC"));
            AddJob(Job.Default.WithGcServer(true).WithId("ServerGC"));
        }
    }
}
