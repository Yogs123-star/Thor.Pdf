// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Text;

namespace Thor.Pdf.Benchmarks;

/// <summary>Files built to keep a reader busy, for measuring how long the safety limits take to stop them.</summary>
internal static class HostilePdf
{
    /// <summary>Times each level of forms is drawn: the page draws A 100 times, and A draws B 100 times.</summary>
    public const int FanOut = 100;

    /// <summary>Save and restore pairs in form B. 100 x 100 x 500 pairs make 10 million operators, the default limit.</summary>
    public const int SavesPerLeaf = 500;

    /// <summary>
    /// A one-page file of about 1 KB whose nested form XObjects expand to more operators than
    /// <see cref="PdfOpenOptions.MaxOperationsPerPage"/> allows by default, so reading the page must fail.
    /// </summary>
    public static byte[] OperationBomb()
    {
        var builder = new BenchmarkPdfBuilder();
        var catalog = builder.Add("<< /Type /Catalog /Pages 2 0 R >>");
        var tree = builder.Reserve();
        var leaf = builder.AddStream(Repeat("q Q ", SavesPerLeaf), "/Type /XObject /Subtype /Form /BBox [0 0 10 10]");
        var middle = builder.AddStream(Repeat("/B Do ", FanOut), BenchmarkPdfBuilder.Invariant(
            $"/Type /XObject /Subtype /Form /BBox [0 0 10 10] /Resources << /XObject << /B {leaf} 0 R >> >>"));
        var content = builder.AddStream(Repeat("/A Do ", FanOut));
        var page = builder.Add(BenchmarkPdfBuilder.Invariant(
            $"<< /Type /Page /Parent {tree} 0 R /MediaBox [0 0 612 792] /Resources << /XObject << /A {middle} 0 R >> >> /Contents {content} 0 R >>"));
        builder.Set(tree, BenchmarkPdfBuilder.Invariant($"<< /Type /Pages /Kids [{page} 0 R] /Count 1 >>"));
        return builder.BuildClassic(catalog);
    }

    private static byte[] Repeat(string text, int count) => Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat(text, count)));
}
