// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

#:package Microsoft.Diagnostics.Tracing.TraceEvent@3.1.21

// Summarizes an EventPipe trace written by "Thor.Pdf.Benchmarks --trace cpu|gc":
// CPU samples and allocation ticks are kept only when their stack goes through the benchmark method, then grouped
// by extraction stage, by Thor.Pdf method and by allocated type.
//
// Usage: dotnet run scripts/TraceSummary.cs -- <file.nettrace> <benchmark method> [rows]
// Example: dotnet run scripts/TraceSummary.cs -- trace.nettrace ExtractionBenchmarks.OpenAndExtract 15
// The benchmark method is matched as a whole name, with or without its namespace.

using System.Globalization;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Etlx;
using Microsoft.Diagnostics.Tracing.Parsers.Clr;

const string Usage = "Usage: dotnet run scripts/TraceSummary.cs -- <file.nettrace> <benchmark method> [rows]";
var rows = 15;
if (args.Length < 2 || (args.Length > 2 && !int.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out rows)))
{
    Console.Error.WriteLine(Usage);
    return 1;
}

var summary = TraceSummary.Read(args[0], args[1]);
if (!summary.HasEvents)
{
    Console.Error.WriteLine($"No CPU sample or allocation tick has '{args[1]}' on its stack. Check the method name.");
    return 2;
}

summary.Print(rows);
return 0;

/// <summary>CPU samples and allocated bytes of one benchmark method, grouped several ways.</summary>
internal sealed class TraceSummary
{
    private const string SampleProfiler = "Microsoft-DotNETCore-SampleProfiler";

    /// <summary>
    /// Stages of extraction, by priority: the first stage whose marker appears anywhere on the stack wins. A marker
    /// ending with a dot also matches the nested types of that type, such as iterators and lambdas.
    /// </summary>
    private static readonly (string Marker, string Stage)[] Stages =
    [
        ("Thor.Pdf.Text.TextLayoutEngine.", "Layout (TextLayoutEngine)"),
        ("Thor.Pdf.Fonts.FontCache.", "Font loading (FontCache)"),
        ("Thor.Pdf.Text.TextInterpreter.Show", "Glyph creation (Show, EmitGlyph)"),
        ("Thor.Pdf.Text.ContentStreamReader.", "Content splitting (ContentStreamReader, lexer)"),
        ("Thor.Pdf.Filters.", "Stream decoding (Filters)"),
        ("Thor.Pdf.Text.TextInterpreter.", "Other operators (TextInterpreter)"),
        ("Thor.Pdf.Parsing.", "Objects and xref (Parsing)"),
        ("Thor.Pdf.Document.PageTree.", "Objects and xref (Parsing)"),
        ("Thor.Pdf.Document.PdfDocument.ExtractText", "Joining page texts (PdfDocument.ExtractText)"),
    ];

    private readonly string _benchmark;
    private readonly Tally _cpuByStage = new();
    private readonly Tally _cpuSelfByMethod = new();
    private readonly Tally _cpuInclusiveByMethod = new();
    private readonly Tally _bytesByStage = new();
    private readonly Tally _bytesByType = new();
    private readonly Tally _bytesBySite = new();
    private readonly List<(double Start, double End)> _pauses = [];
    private double _firstMsec = double.MaxValue;
    private double _lastMsec;
    private long _nativeSamples;
    private long _untypedSamples;
    private int _inducedPauses;
    private double? _suspendedAt;
    private bool _inducedGc;

    private TraceSummary(string benchmark) => _benchmark = benchmark;

    public bool HasEvents => _cpuByStage.Total > 0 || _bytesByStage.Total > 0;

    public static TraceSummary Read(string tracePath, string benchmark)
    {
        var summary = new TraceSummary(benchmark);
        var etlxPath = TraceLog.CreateFromEventPipeDataFile(tracePath);
        try
        {
            using var log = new TraceLog(etlxPath);
            foreach (var data in log.Events)
            {
                if (data is GCAllocationTickTraceData tick)
                {
                    summary.AddAllocation(tick);
                }
                else if (data.ProviderName == SampleProfiler)
                {
                    summary.AddSample(data);
                }
                else
                {
                    summary.TrackPause(data);
                }
            }
        }
        finally
        {
            File.Delete(etlxPath);
        }

        return summary;
    }

    public void Print(int rows)
    {
        Console.WriteLine(Format($"Benchmark frame: {_benchmark}"));
        Console.WriteLine(Format($"Window: {_lastMsec - _firstMsec:F0} ms, {PauseSummary()}"));
        if (_cpuByStage.Total > 0)
        {
            var native = _untypedSamples > 0 ? "n/a (sample type missing)" : Percent(_nativeSamples, _cpuByStage.Total);
            Console.WriteLine(Format($"CPU samples: {_cpuByStage.Total}, outside managed code: {native}"));
            _cpuByStage.Print("CPU by stage", "samples", rows);
            _cpuInclusiveByMethod.Print("CPU by Thor.Pdf method, inclusive", "samples", rows, _cpuByStage.Total);
            _cpuSelfByMethod.Print("CPU by Thor.Pdf method, own time plus framework callees", "samples", rows);
        }

        if (_bytesByStage.Total > 0)
        {
            Console.WriteLine(Format($"Allocated (sampled): {_bytesByStage.Total / 1048576.0:F0} MB"));
            _bytesByStage.Print("Allocations by stage", "bytes", rows);
            _bytesByType.Print("Allocations by type", "bytes", rows);
            _bytesBySite.Print("Allocations by type and Thor.Pdf method", "bytes", rows);
        }
    }

    /// <summary>
    /// Pairs runtime suspensions for a GC with the restart that ends them. The sample profiler suspends the runtime
    /// too, to walk stacks, and BenchmarkDotNet forces collections between iterations: neither counts as a pause.
    /// </summary>
    private void TrackPause(TraceEvent data)
    {
        switch (data)
        {
            case GCSuspendEETraceData { Reason: GCSuspendEEReason.SuspendForGC or GCSuspendEEReason.SuspendForGCPrep }:
                _suspendedAt = data.TimeStampRelativeMSec;
                _inducedGc = false;
                break;
            case GCStartTraceData { Reason: GCReason.Induced or GCReason.InducedNotForced or GCReason.InducedCompacting or GCReason.InducedLowMemory }:
                _inducedGc = true;
                break;
            case { EventName: "GC/RestartEEStop" } when _suspendedAt is { } start:
                if (_inducedGc)
                {
                    _inducedPauses++;
                }
                else
                {
                    _pauses.Add((start, data.TimeStampRelativeMSec));
                }

                _suspendedAt = null;
                break;
        }
    }

    private string PauseSummary()
    {
        if (_pauses.Count == 0 && _inducedPauses == 0)
        {
            return "GC pauses: n/a (no GC events in this trace)";
        }

        var window = _lastMsec - _firstMsec;
        var paused = _pauses.Where(p => p.Start >= _firstMsec && p.End <= _lastMsec).Sum(p => p.End - p.Start);
        return Format($"GC pauses: {paused:F0} ms ({Percent(paused, window)}), not counting {_inducedPauses} induced collections");
    }

    private void AddAllocation(GCAllocationTickTraceData tick)
    {
        var frames = Frames(tick);
        if (!frames.Any(IsBenchmarkFrame))
        {
            return;
        }

        Extend(tick.TimeStampRelativeMSec);
        var amount = tick.AllocationAmount64;
        var site = FirstThorPdfFrame(frames);
        _bytesByStage.Add(StageOf(frames), amount);
        _bytesByType.Add(tick.TypeName, amount);
        _bytesBySite.Add(tick.TypeName + " @ " + site, amount);
    }

    private void AddSample(TraceEvent sample)
    {
        var frames = Frames(sample);
        if (!frames.Any(IsBenchmarkFrame))
        {
            return;
        }

        Extend(sample.TimeStampRelativeMSec);
        if (sample.PayloadByName("Type") is not { } type)
        {
            _untypedSamples++;
        }
        else if (Convert.ToInt32(type, CultureInfo.InvariantCulture) == 1)
        {
            _nativeSamples++;
        }

        _cpuByStage.Add(StageOf(frames), 1);
        _cpuSelfByMethod.Add(FirstThorPdfFrame(frames), 1);
        foreach (var method in frames.Where(IsThorPdf).Distinct(StringComparer.Ordinal))
        {
            _cpuInclusiveByMethod.Add(method, 1);
        }
    }

    private bool IsBenchmarkFrame(string frame) =>
        frame == _benchmark || frame.EndsWith("." + _benchmark, StringComparison.Ordinal);

    private void Extend(double msec)
    {
        _firstMsec = Math.Min(_firstMsec, msec);
        _lastMsec = Math.Max(_lastMsec, msec);
    }

    /// <summary>Method names from the leaf to the root, without their parameter lists.</summary>
    private static List<string> Frames(TraceEvent data)
    {
        var frames = new List<string>();
        for (var frame = data.CallStack(); frame is not null; frame = frame.Caller)
        {
            var name = frame.CodeAddress.FullMethodName;
            var parameters = name.IndexOf('(', StringComparison.Ordinal);
            frames.Add(parameters > 0 ? name[..parameters] : name);
        }

        return frames;
    }

    private static bool IsThorPdf(string frame) =>
        frame.StartsWith("Thor.Pdf.", StringComparison.Ordinal) && !frame.StartsWith("Thor.Pdf.Benchmarks.", StringComparison.Ordinal);

    private static string FirstThorPdfFrame(List<string> frames) => frames.FirstOrDefault(IsThorPdf) ?? "(outside Thor.Pdf)";

    private static string StageOf(List<string> frames)
    {
        foreach (var (marker, stage) in Stages)
        {
            var nested = marker.EndsWith('.') ? marker[..^1] + "+" : null;
            if (frames.Any(frame => frame.StartsWith(marker, StringComparison.Ordinal)
                || (nested is not null && frame.StartsWith(nested, StringComparison.Ordinal))))
            {
                return stage;
            }
        }

        return "Other (benchmark, framework)";
    }

    private static string Percent(double part, double total) => total > 0 ? Format($"{100 * part / total:F1} %") : "n/a";

    private static string Format(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

    /// <summary>Sums of a quantity by key, printed as a Markdown table with shares of the total.</summary>
    private sealed class Tally
    {
        private readonly Dictionary<string, long> _sums = new(StringComparer.Ordinal);

        public long Total { get; private set; }

        public void Add(string key, long amount)
        {
            _sums[key] = _sums.GetValueOrDefault(key) + amount;
            Total += amount;
        }

        /// <summary>Prints the largest sums. Inclusive tallies count a sample once per method, so they pass the sample count as <paramref name="total"/>.</summary>
        public void Print(string title, string unit, int rows, long? total = null)
        {
            Console.WriteLine();
            Console.WriteLine(Format($"## {title}"));
            Console.WriteLine();
            Console.WriteLine(Format($"| Share | {unit} | Key |"));
            Console.WriteLine("| ---: | ---: | --- |");
            foreach (var (key, sum) in _sums.OrderByDescending(pair => pair.Value).Take(rows))
            {
                Console.WriteLine(Format($"| {Percent(sum, total ?? Total)} | {sum} | {key.Replace("|", "\\|", StringComparison.Ordinal)} |"));
            }
        }
    }
}
