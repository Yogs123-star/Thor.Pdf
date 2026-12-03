// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using System.Text;

namespace Thor.Pdf.Benchmarks;

/// <summary>Writes a compressed multi-page PDF with a standard font, for benchmarking only.</summary>
internal static class SyntheticPdf
{
    /// <summary>The text of one line, shared with <see cref="CidPdf"/> so that both documents read the same.</summary>
    public static string LineText(int page, int line) =>
        string.Create(CultureInfo.InvariantCulture, $"Lorem ipsum dolor sit amet, l'école {2000 + page}-{line % 12 + 1:D2} consectetur adipiscing elit.");

    public static byte[] Create(int pages, int linesPerPage)
    {
        var builder = new BenchmarkPdfBuilder();
        var catalog = builder.Add("<< /Type /Catalog /Pages 2 0 R >>");
        var tree = builder.Reserve();
        var font = builder.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
        var kids = new List<int>();
        for (var page = 0; page < pages; page++)
        {
            var content = new StringBuilder("BT /F1 10 Tf 12 TL 50 760 Td\n");
            for (var line = 0; line < linesPerPage; line++)
            {
                content.Append('(').Append(LineText(page, line)).Append(") '\n");
            }

            content.Append("ET");
            var stream = builder.AddStream(Encoding.Latin1.GetBytes(content.ToString()));
            kids.Add(builder.Add(BenchmarkPdfBuilder.Invariant(
                $"<< /Type /Page /Parent {tree} 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 {font} 0 R >> >> /Contents {stream} 0 R >>")));
        }

        builder.Set(tree, BenchmarkPdfBuilder.Invariant($"<< /Type /Pages /Kids [{BenchmarkPdfBuilder.References(kids)}] /Count {kids.Count} >>"));
        return builder.BuildClassic(catalog);
    }
}
