// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Diagnosers;
using BenchmarkDotNet.Running;

// "--trace cpu" or "--trace gc" runs the selected benchmarks once more under the EventPipe profiler, with CPU
// sampling or with allocation sampling. The .nettrace files are written to BenchmarkDotNet.Artifacts and can be
// summarized with scripts/TraceSummary.cs. Every other argument goes to BenchmarkDotNet.
var traceAt = Array.IndexOf(args, "--trace");
IConfig? config = null;
if (traceAt >= 0)
{
    var profile = args.ElementAtOrDefault(traceAt + 1) switch
    {
        "cpu" => EventPipeProfile.CpuSampling,
        "gc" => EventPipeProfile.GcVerbose,
        _ => throw new ArgumentException("--trace takes 'cpu' or 'gc'.", nameof(args)),
    };
    config = DefaultConfig.Instance.AddDiagnoser(new EventPipeProfiler(profile));
    args = [.. args.Take(traceAt), .. args.Skip(traceAt + 2)];
}

BenchmarkSwitcher.FromAssembly(typeof(Thor.Pdf.Benchmarks.SearchBenchmarks).Assembly).Run(args, config);
