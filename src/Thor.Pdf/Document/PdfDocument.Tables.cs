// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Thor.Pdf.Drawing;

namespace Thor.Pdf.Document;

/// <summary>Where a table drawn across pages by <see cref="PdfDocument.DrawTable"/> ended.</summary>
/// <param name="PageIndex">The page of its last row, from 0.</param>
/// <param name="Bottom">The vertical coordinate of its bottom edge on that page.</param>
public readonly record struct PdfTableEnd(int PageIndex, double Bottom);

public sealed partial class PdfDocument
{
    /// <summary>
    /// Draws a table that goes on to new pages when its rows reach <paramref name="bottom"/>: from the page at
    /// <paramref name="pageIndex"/>, each new page inserted after the last one used, of the same size, the table taken up
    /// at <paramref name="continuationTop"/> (or <paramref name="top"/>) with its first <paramref name="headerRows"/>
    /// rows repeated. A row is never cut: a row taller than a whole page is drawn past <paramref name="bottom"/>. Cells
    /// are drawn as <see cref="PdfCanvas.DrawTable"/> draws them.
    /// </summary>
    /// <param name="pageIndex">The page the table starts on, from 0.</param>
    /// <param name="rows">The rows, header rows first, each with one text per column.</param>
    /// <param name="columnWidths">The width of each column, padding included.</param>
    /// <param name="font">The font of every cell.</param>
    /// <param name="size">The font size.</param>
    /// <param name="x">Horizontal coordinate of the left edge.</param>
    /// <param name="top">Vertical coordinate of the top edge on the first page.</param>
    /// <param name="bottom">The lowest a row may reach before the table goes on to a new page.</param>
    /// <param name="headerRows">How many first rows repeat at the top of each new page.</param>
    /// <param name="continuationTop">The top edge on the new pages; null for <paramref name="top"/>.</param>
    /// <param name="padding">Space between a cell's border and its text.</param>
    /// <param name="borders">Whether to stroke each cell's border.</param>
    /// <param name="lineSpacing">Height of a line, in font sizes.</param>
    /// <returns>The page and coordinate where the table ends, to go on drawing below it.</returns>
    /// <exception cref="ArgumentNullException">An argument, a row or a cell is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="pageIndex"/> or <paramref name="headerRows"/> is out of range, or a measure is not finite (see <see cref="PdfCanvas.DrawTable"/>).</exception>
    /// <exception cref="ArgumentException">A row has not one cell per column, the font cannot show a character, or <paramref name="bottom"/> is not below the tops.</exception>
    /// <exception cref="ObjectDisposedException">The document was disposed.</exception>
    public PdfTableEnd DrawTable(
        int pageIndex, IReadOnlyList<IReadOnlyList<string>> rows, IReadOnlyList<double> columnWidths, PdfDrawingFont font, double size,
        double x, double top, double bottom, int headerRows = 1, double? continuationTop = null, double padding = 4, bool borders = true,
        double lineSpacing = 1.2)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(columnWidths);
        ArgumentNullException.ThrowIfNull(font);
        ArgumentOutOfRangeException.ThrowIfNegative(headerRows);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(headerRows, rows.Count);
        var nextTop = continuationTop ?? top;
        if (!double.IsFinite(bottom) || bottom >= top || bottom >= nextTop)
        {
            throw new ArgumentException("The bottom limit lies below the table's top on every page.", nameof(bottom));
        }

        ThrowIfDisposed();
        var page = Pages[pageIndex];
        var (width, height) = (page.MediaBox.Width, page.MediaBox.Height);
        var heights = rows.Select((row, r) => RowHeight(row ?? throw new ArgumentNullException(nameof(rows), $"Row {r} is null."), columnWidths, font, size, padding, lineSpacing)).ToArray();
        var header = rows.Take(headerRows).ToList();
        var headerHeight = heights.Take(headerRows).Sum();

        // The rows of each page: the header, then the body rows that fit, at least one.
        var chunks = new List<List<IReadOnlyList<string>>>();
        var chunk = new List<IReadOnlyList<string>>(header);
        var y = top - headerHeight;
        var bodyOnPage = 0;
        for (var r = headerRows; r < rows.Count; r++)
        {
            if (bodyOnPage > 0 && y - heights[r] < bottom)
            {
                chunks.Add(chunk);
                chunk = [.. header];
                y = nextTop - headerHeight;
                bodyOnPage = 0;
            }

            chunk.Add(rows[r]);
            y -= heights[r];
            bodyOnPage++;
        }

        chunks.Add(chunk);
        var index = pageIndex;
        var end = top;
        for (var i = 0; i < chunks.Count; i++)
        {
            if (i > 0)
            {
                var added = AddBlankPage(width, height);
                MovePage(added, index + 1);
                index++;
            }

            var chunkTop = i == 0 ? top : nextTop;
            using var canvas = DrawOnPage(index);
            end = chunkTop - canvas.DrawTable(chunks[i], columnWidths, font, size, x, chunkTop, padding, borders, lineSpacing);
        }

        return new PdfTableEnd(index, end);
    }

    private static double RowHeight(IReadOnlyList<string> row, IReadOnlyList<double> columnWidths, PdfDrawingFont font, double size, double padding, double lineSpacing)
    {
        var height = 0.0;
        for (var c = 0; c < Math.Min(row.Count, columnWidths.Count); c++)
        {
            var lines = TextLayout.Break(font, row[c] ?? string.Empty, size, Math.Max(columnWidths[c] - (2 * padding), 1e-3));
            height = Math.Max(height, (lines.Count * lineSpacing * size) + (2 * padding));
        }

        return height;
    }
}
