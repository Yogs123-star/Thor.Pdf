// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Thor.Pdf.Drawing;

namespace Thor.Pdf.Html;

/// <summary>
/// Flex containers in rows (CSS Flexbox 1) and grid containers (CSS Grid 1), laid out as the rows of a table whose
/// columns are already sized: each flex line, or each grid row, a row; each item a cell. Rows are kept whole across
/// pages as table rows are.
/// </summary>
// shortcut: items keep no margins of their own, align-content and align-self are not read, a column flex container is
// laid out as blocks, text directly in a flex or grid container is not shown, and grid items are placed in order
// (grid-row, grid-area and explicit column lines are not read; only spans are).
internal sealed partial class HtmlLayout
{
    /// <summary>The items of a flex or grid container: its child elements shown and in its flow.</summary>
    private List<HtmlElement> Items(HtmlElement container) =>
        [.. container.Children.OfType<HtmlElement>().Where(child => _styles[child] is { Display: not "none", Position: not ("absolute" or "fixed") })];

    private void LayoutFlexRows(HtmlElement element, CssComputedStyle style, double left, double width, TextLines lines, string? link)
    {
        var items = Items(element);
        if (style.FlexDirection == "row-reverse")
        {
            items.Reverse();
        }

        if (items.Count == 0)
        {
            return;
        }

        var gap = Math.Max(0, Resolve(style.ColumnGap, width));
        var rowGap = Math.Max(0, Resolve(style.RowGap, width));
        var bases = items.Select(item => Basis(item, width)).ToList();

        // Lines: one when nowrap; else as many items as fit, at least one.
        var lineStarts = new List<int> { 0 };
        if (style.FlexWrap != "nowrap")
        {
            var used = 0.0;
            for (var i = 0; i < items.Count; i++)
            {
                var add = bases[i].Basis + (i > lineStarts[^1] ? gap : 0);
                if (i > lineStarts[^1] && used + add > width + Epsilon)
                {
                    lineStarts.Add(i);
                    used = bases[i].Basis;
                }
                else
                {
                    used += add;
                }
            }
        }

        var rows = new List<(List<HtmlElement> Items, double[] Widths, double Lead, double Between)>();
        for (var l = 0; l < lineStarts.Count; l++)
        {
            var from = lineStarts[l];
            var to = l + 1 < lineStarts.Count ? lineStarts[l + 1] : items.Count;
            var line = bases.GetRange(from, to - from);
            var sizes = Flexed(line, width - (gap * (line.Count - 1)));
            var free = Math.Max(0, width - sizes.Sum() - (gap * (line.Count - 1)));
            var (lead, between) = style.JustifyContent switch
            {
                "flex-end" or "end" or "right" => (free, 0.0),
                "center" => (free / 2, 0.0),
                "space-between" => (0.0, line.Count > 1 ? free / (line.Count - 1) : 0),
                "space-around" => (free / line.Count / 2, free / line.Count),
                "space-evenly" => (free / (line.Count + 1), free / (line.Count + 1)),
                _ => (0.0, 0.0),
            };
            rows.Add((items.GetRange(from, to - from), sizes, lead, between + gap));
        }

        for (var r = 0; r < rows.Count; r++)
        {
            if (r > 0)
            {
                _y += rowGap;
            }

            var (lineItems, sizes, lead, between) = rows[r];
            var cells = lineItems.Select((item, c) => new TableCell(item, _styles[item], 0, c, 1, 1) { Alignment = style.AlignItems }).ToList();
            var overlaps = new double[sizes.Length + 1];
            overlaps[0] = -lead;
            for (var c = 1; c < sizes.Length; c++)
            {
                overlaps[c] = -between;
            }

            LayoutTable(new TableGrid([], [element], cells, sizes.Length, overlaps, new double[2], 0, 0, sizes), left, width, lines, link, null);
        }
    }

    /// <summary>An item's flex basis (its border box), its shrink floor, and its factors.</summary>
    private (double Basis, double Min, double Grow, double Shrink) Basis(HtmlElement item, double width)
    {
        var style = _styles[item];
        var (min, max) = MeasureBox(item, style, margins: false);
        var horizontal = Resolve(style.Padding.Left, width) + Resolve(style.Padding.Right, width) + style.BorderWidth.Left + style.BorderWidth.Right;
        var basis = style.FlexBasis.Unit switch
        {
            CssUnit.Point or CssUnit.Percent => Resolve(style.FlexBasis, width) + horizontal,
            _ when style.Width.Unit is CssUnit.Point or CssUnit.Percent => Resolve(style.Width, width) + horizontal,
            _ => max,
        };
        return (basis, Math.Min(min, basis), style.FlexGrow, style.FlexShrink);
    }

    /// <summary>The widths of a line's items: grown by their factors into free space, or shrunk weighted by their bases, never below their content.</summary>
    private static double[] Flexed(List<(double Basis, double Min, double Grow, double Shrink)> line, double available)
    {
        var sizes = line.Select(item => item.Basis).ToArray();
        var free = available - sizes.Sum();
        if (free > Epsilon)
        {
            var grow = line.Sum(item => item.Grow);
            if (grow > 0)
            {
                for (var i = 0; i < sizes.Length; i++)
                {
                    sizes[i] += free * line[i].Grow / grow;
                }
            }
        }
        else if (free < -Epsilon)
        {
            // Shrinking, frozen items taken out each round, until it fits or nothing can give.
            var frozen = new bool[sizes.Length];
            for (var round = 0; round < sizes.Length && free < -Epsilon; round++)
            {
                var weight = Enumerable.Range(0, sizes.Length).Where(i => !frozen[i]).Sum(i => line[i].Shrink * line[i].Basis);
                if (weight <= 0)
                {
                    break;
                }

                var overflow = free;
                for (var i = 0; i < sizes.Length; i++)
                {
                    if (frozen[i])
                    {
                        continue;
                    }

                    var target = sizes[i] + (overflow * line[i].Shrink * line[i].Basis / weight);
                    if (target < line[i].Min)
                    {
                        target = line[i].Min;
                        frozen[i] = true;
                    }

                    free += sizes[i] - target;
                    sizes[i] = target;
                }
            }
        }

        return sizes;
    }

    private void LayoutCssGrid(HtmlElement element, CssComputedStyle style, double left, double width, TextLines lines, string? link)
    {
        var items = Items(element);
        if (items.Count == 0)
        {
            return;
        }

        var gap = Math.Max(0, Resolve(style.ColumnGap, width));
        var rowGap = Math.Max(0, Resolve(style.RowGap, width));
        var tracks = style.GridTemplateColumns.Count > 0 ? style.GridTemplateColumns : [new CssLength(1, CssUnit.Number)];
        var count = tracks.Count;

        // Items placed row by row; one spanning past the row's end starts the next row.
        var cells = new List<TableCell>();
        var (row, column) = (0, 0);
        foreach (var item in items)
        {
            var span = Math.Clamp(_styles[item].GridColumnSpan, 1, count);
            if (column + span > count)
            {
                (row, column) = (row + 1, 0);
            }

            cells.Add(new TableCell(item, _styles[item], row, column, span, 1) { Alignment = style.AlignItems });
            column += span;
        }

        var rows = row + 1;
        var available = width - (gap * (count - 1));
        var widths = new double[count];
        var fixedTotal = 0.0;
        for (var c = 0; c < count; c++)
        {
            var track = tracks[c];
            widths[c] = track.Unit switch
            {
                CssUnit.Point => track.Value,
                CssUnit.Percent => track.Value / 100 * width,
                CssUnit.Auto => cells.Where(cell => cell.Column == c && cell.Columns == 1)
                    .Select(cell => MeasureBox(cell.Element, cell.Style, margins: false).Max).DefaultIfEmpty(0).Max(),
                _ => 0,
            };
            fixedTotal += widths[c];
        }

        var fractions = tracks.Where(t => t.Unit == CssUnit.Number).Sum(t => t.Value);
        var free = Math.Max(0, available - fixedTotal);
        for (var c = 0; c < count; c++)
        {
            if (tracks[c].Unit == CssUnit.Number && fractions > 0)
            {
                widths[c] = free * tracks[c].Value / Math.Max(1, fractions);
            }
        }

        if (fractions == 0 && fixedTotal > available && fixedTotal > 0)
        {
            // Auto tracks too wide together: each gives up the same share, as table columns do.
            for (var c = 0; c < count; c++)
            {
                widths[c] *= available / fixedTotal;
            }
        }

        var columnOverlaps = new double[count + 1];
        for (var c = 1; c < count; c++)
        {
            columnOverlaps[c] = -gap;
        }

        var rowOverlaps = new double[rows + 1];
        for (var r = 1; r < rows; r++)
        {
            rowOverlaps[r] = -rowGap;
        }

        LayoutTable(new TableGrid([], [.. Enumerable.Repeat(element, rows)], cells, count, columnOverlaps, rowOverlaps, 0, 0, widths), left, width, lines, link, null);
    }
}
