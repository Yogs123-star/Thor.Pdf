// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Thor.Pdf.Writing;

namespace Thor.Pdf.Drawing;

public sealed partial class PdfCanvas
{
    /// <summary>
    /// Draws a table of text whose top left corner is (<paramref name="x"/>, <paramref name="top"/>): each cell's text is
    /// a paragraph as <see cref="DrawParagraph(string, PdfDrawingFont, double, double, double, double, PdfTextAlignment, double)"/> draws it, left-aligned inside <paramref name="padding"/>, and a row is as
    /// high as its highest cell. Cell borders are stroked with the stroke colour and line width when
    /// <paramref name="borders"/> is set. Rows are not cut at the page's bottom. Every cell is laid out, and so checked,
    /// before anything is drawn.
    /// </summary>
    /// <param name="rows">The rows, each with one text per column.</param>
    /// <param name="columnWidths">The width of each column, padding included.</param>
    /// <param name="font">The font of every cell.</param>
    /// <param name="size">The font size.</param>
    /// <param name="x">Horizontal coordinate of the left edge.</param>
    /// <param name="top">Vertical coordinate of the top edge.</param>
    /// <param name="padding">Space between a cell's border and its text, on every side.</param>
    /// <param name="borders">Whether to stroke each cell's border.</param>
    /// <param name="lineSpacing">Height of a line, in font sizes.</param>
    /// <returns>The height of the table.</returns>
    /// <exception cref="ArgumentNullException">An argument, a row or a cell is null.</exception>
    /// <exception cref="ArgumentException">
    /// A row has not one cell per column, or the font cannot show a character of a cell.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// A coordinate is not finite, the size or line spacing is not finite and positive, the padding is negative or not
    /// finite, or a column is not finite or not wider than twice the padding.
    /// </exception>
    /// <exception cref="InvalidOperationException">A path is under way.</exception>
    /// <exception cref="ObjectDisposedException">The canvas was disposed.</exception>
    public double DrawTable(
        IReadOnlyList<IReadOnlyList<string>> rows, IReadOnlyList<double> columnWidths, PdfDrawingFont font, double size,
        double x, double top, double padding = 4, bool borders = true, double lineSpacing = 1.2)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(columnWidths);
        ArgumentNullException.ThrowIfNull(font);
        RequireNoPath();
        Finite(x);
        Finite(top);
        CheckLayout(size, lineSpacing);
        if (!double.IsFinite(padding) || padding < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(padding), padding, "The padding must be finite and not negative.");
        }

        foreach (var width in columnWidths)
        {
            if (!double.IsFinite(width) || width <= 2 * padding)
            {
                throw new ArgumentOutOfRangeException(nameof(columnWidths), width, "Each column must be finite and wider than twice the padding.");
            }
        }

        // Every cell laid out and placed first: a cell the font cannot show, or out of range, leaves nothing drawn.
        var cells = new List<(List<(string, bool)> Lines, double Left)>[rows.Count];
        var heights = new double[rows.Count];
        for (var r = 0; r < rows.Count; r++)
        {
            var row = rows[r] ?? throw new ArgumentNullException(nameof(rows), $"Row {r} is null.");
            if (row.Count != columnWidths.Count)
            {
                throw new ArgumentException($"Row {r} has {row.Count} cells for {columnWidths.Count} columns.", nameof(rows));
            }

            cells[r] = [];
            var left = x;
            for (var c = 0; c < row.Count; c++)
            {
                var text = row[c] ?? throw new ArgumentNullException(nameof(rows), $"Cell {c} of row {r} is null.");
                var lines = TextLayout.Break(font, text, size, columnWidths[c] - (2 * padding));
                cells[r].Add((lines, left));
                heights[r] = Math.Max(heights[r], (lines.Count * lineSpacing * size) + (2 * padding));
                left += columnWidths[c];
            }
        }

        var paragraphs = new List<(List<PlacedLine> Lines, double Left, double Bottom, double Width, double Height)>();
        var rowTop = top;
        for (var r = 0; r < rows.Count; r++)
        {
            for (var c = 0; c < columnWidths.Count; c++)
            {
                var (lines, left) = cells[r][c];
                var placed = Place(lines, font, size, left + padding, rowTop - padding, columnWidths[c] - (2 * padding), PdfTextAlignment.Left, lineSpacing);
                paragraphs.Add((placed, Finite(left), Finite(rowTop - heights[r]), columnWidths[c], heights[r]));
            }

            rowTop = Finite(rowTop - heights[r]);
        }

        var content = new System.Text.StringBuilder();
        foreach (var (placed, left, bottom, width, height) in paragraphs)
        {
            content.Append(ParagraphContent(placed, font, size));
            if (borders)
            {
                content.AppendNumber(left, Decimals).Append(' ').AppendNumber(bottom, Decimals).Append(' ').AppendNumber(width, Decimals).Append(' ')
                    .AppendNumber(height, Decimals).Append(" re\nS\n");
            }
        }

        _content.Append(content);
        return top - rowTop;
    }
}
