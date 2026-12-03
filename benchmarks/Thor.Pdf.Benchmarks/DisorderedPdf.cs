// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using System.Text;

namespace Thor.Pdf.Benchmarks;

/// <summary>
/// Writes pages drawn out of reading order, so that the layout engine cannot skip its sorts: on each page, a label
/// turned by 90 degrees comes first, then the lines from the bottom of the page to the top, and the words of each
/// line from right to left, one text object per word. The other documents of the corpus are drawn in reading order.
/// </summary>
internal static class DisorderedPdf
{
    private const int LinesPerPage = 60;
    private const int FontSize = 10;

    /// <summary>Courier advances 600 thousandths of an em, so a character takes 6 points at 10 points.</summary>
    private const int CharacterWidth = 6;

    private const int Left = 50;
    private const int Top = 760;
    private const int Leading = 12;

    public static byte[] Create(int pages)
    {
        var builder = new BenchmarkPdfBuilder();
        var catalog = builder.Add("<< /Type /Catalog /Pages 2 0 R >>");
        var tree = builder.Reserve();
        var font = builder.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Courier /Encoding /WinAnsiEncoding >>");
        var kids = new List<int>();
        for (var page = 0; page < pages; page++)
        {
            var stream = builder.AddStream(Encoding.Latin1.GetBytes(Content(page)));
            kids.Add(builder.Add(BenchmarkPdfBuilder.Invariant(
                $"<< /Type /Page /Parent {tree} 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 {font} 0 R >> >> /Contents {stream} 0 R >>")));
        }

        builder.Set(tree, BenchmarkPdfBuilder.Invariant($"<< /Type /Pages /Kids [{BenchmarkPdfBuilder.References(kids)}] /Count {kids.Count} >>"));
        return builder.BuildClassic(catalog);
    }

    /// <summary>The text a page reads as: its lines from top to bottom, then the turned label.</summary>
    public static string PageText(int page) =>
        string.Join('\n', Enumerable.Range(0, LinesPerPage).Select(line => SyntheticPdf.LineText(page, line)).Append(Label(page)));

    private static string Label(int page) => string.Create(CultureInfo.InvariantCulture, $"Page {page + 1}, drawn out of order");

    private static string Content(int page)
    {
        var content = new StringBuilder();
        content.Append(CultureInfo.InvariantCulture, $"BT /F1 {FontSize} Tf 0 1 -1 0 30 100 Tm ({Label(page)}) Tj ET\n");
        for (var line = LinesPerPage - 1; line >= 0; line--)
        {
            var text = SyntheticPdf.LineText(page, line);
            var y = Top - (Leading * line);
            for (var end = text.Length; end > 0;)
            {
                var start = text.LastIndexOf(' ', end - 1) + 1;
                content.Append(CultureInfo.InvariantCulture, $"BT /F1 {FontSize} Tf {Left + (CharacterWidth * start)} {y} Td ({text[start..end]}) Tj ET\n");
                end = start - 1;
            }
        }

        return content.ToString();
    }
}
