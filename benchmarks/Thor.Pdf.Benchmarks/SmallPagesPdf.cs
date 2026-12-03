// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using System.Text;

namespace Thor.Pdf.Benchmarks;

/// <summary>
/// Writes many A6 pages of a few lines each, like receipts or labels, in the PDF 1.5 layout of current writers:
/// a two-level page tree, object streams and a compressed xref stream. The cost per page dominates here.
/// </summary>
internal static class SmallPagesPdf
{
    private const int PagesPerNode = 100;

    public static byte[] Create(int pages, PdfDamage damage = PdfDamage.None)
    {
        var builder = new BenchmarkPdfBuilder();
        var root = builder.Reserve();
        var font = builder.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
        var nodes = new List<int>();
        for (var first = 0; first < pages; first += PagesPerNode)
        {
            var node = builder.Reserve();
            var kids = new List<int>();
            for (var page = first; page < Math.Min(pages, first + PagesPerNode); page++)
            {
                var stream = builder.AddStream(Encoding.Latin1.GetBytes(Content(page)));
                kids.Add(builder.Add(BenchmarkPdfBuilder.Invariant(
                    $"<< /Type /Page /Parent {node} 0 R /MediaBox [0 0 298 420] /Resources << /Font << /F1 {font} 0 R >> >> /Contents {stream} 0 R >>")));
            }

            builder.Set(node, BenchmarkPdfBuilder.Invariant($"<< /Type /Pages /Parent {root} 0 R /Kids [{BenchmarkPdfBuilder.References(kids)}] /Count {kids.Count} >>"));
            nodes.Add(node);
        }

        builder.Set(root, BenchmarkPdfBuilder.Invariant($"<< /Type /Pages /Kids [{BenchmarkPdfBuilder.References(nodes)}] /Count {pages} >>"));
        var catalog = builder.Add(BenchmarkPdfBuilder.Invariant($"<< /Type /Catalog /Pages {root} 0 R >>"));
        return builder.BuildCompressed(catalog, damage);
    }

    /// <summary>The first line of a page, used to check that a document was read completely.</summary>
    public static string FirstLine(int page) => string.Create(CultureInfo.InvariantCulture, $"Reçu n° {page + 1:D5}");

    private static string Content(int page) => string.Create(
        CultureInfo.InvariantCulture,
        $"BT /F1 9 Tf 11 TL 20 390 Td ({FirstLine(page)}) Tj ({2026}-{page % 12 + 1:D2}-{page % 28 + 1:D2}, caisse {page % 7 + 1}) ' (Total : {page * 37 % 1000},{page % 100:D2} EUR) ' ET");
}
