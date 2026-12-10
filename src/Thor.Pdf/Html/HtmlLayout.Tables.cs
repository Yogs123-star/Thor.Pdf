// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Thor.Pdf.Drawing;

namespace Thor.Pdf.Html;

/// <summary>
/// Tables (CSS 2.1, 17): rows of the header groups first, then of the bodies, then of the footer groups; cells placed in
/// a grid with their <c>colspan</c> and <c>rowspan</c>; column widths by the automatic layout, from the narrowest and
/// widest each cell's content can be (17.5.2.2, simplified); borders separated by <c>border-spacing</c> or collapsed
/// into one where they meet; cells as high as their row, their content aligned by <c>vertical-align</c>.
/// </summary>
internal sealed partial class HtmlLayout
{
    /// <summary>More columns than this are not laid out: cells beyond are dropped.</summary>
    public const int MaxColumns = 1000;

    private readonly Dictionary<HtmlElement, (double Min, double Max)> _measures = [];

    private sealed class TableCell(HtmlElement element, CssComputedStyle style, int row, int column, int columns, int rows)
    {
        public HtmlElement Element { get; } = element;

        public CssComputedStyle Style { get; } = style;

        public int Row { get; } = row;

        public int Column { get; } = column;

        public int Columns { get; } = columns;

        public int Rows { get; } = rows;

        public int LastRow => Row + Rows - 1;

        public Box? Box { get; set; }

        public (int Texts, int Boxes, int Markers) Start { get; set; }

        public (int Texts, int Boxes, int Markers) End { get; set; }

        /// <summary>For a flex or grid item: where it sits in its row, from <c>align-items</c>, in place of <c>vertical-align</c>.</summary>
        public string? Alignment { get; init; }

        /// <summary>For a flex or grid item: its bottom margin, below its box in its cell.</summary>
        public double After { get; set; }
    }

    /// <summary>
    /// The grid of a table: its captions, rows (the first <paramref name="HeaderRows"/> those of its header groups, the
    /// last <paramref name="FooterRows"/> those of its footer groups) and
    /// cells, and how far the boxes on each side of each column and row line reach into it: minus the spacing between
    /// separated borders, or the width of the border collapsed there. For a flex line or a CSS grid, <c>Widths</c> are
    /// the columns' widths, already decided, and its rows have no style of their own.
    /// </summary>
    private sealed record TableGrid(
        List<HtmlElement> Captions, List<HtmlElement> Rows, List<TableCell> Cells, int ColumnCount,
        double[] ColumnOverlaps, double[] RowOverlaps, int HeaderRows, int FooterRows, double[]? Widths = null);

    private TableGrid BuildGrid(HtmlElement table)
    {
        var captions = new List<HtmlElement>();
        var (headers, bodies, footers) = (new List<HtmlElement>(), new List<HtmlElement>(), new List<HtmlElement>());
        foreach (var child in table.Children.OfType<HtmlElement>())
        {
            var display = _styles[child].Display;
            var rows = display switch
            {
                "table-header-group" => headers,
                "table-footer-group" => footers,
                _ => bodies,
            };
            if (display == "table-caption")
            {
                captions.Add(child);
            }
            else if (display == "table-row")
            {
                bodies.Add(child);
            }
            else if (display is "table-header-group" or "table-row-group" or "table-footer-group")
            {
                rows.AddRange(child.Children.OfType<HtmlElement>().Where(row => _styles[row].Display == "table-row"));
            }

            // shortcut: content of a table outside its rows and captions (a div, text) is not shown.
        }

        List<HtmlElement> allRows = [.. headers, .. bodies, .. footers];
        var cells = new List<TableCell>();
        var occupied = new List<int>(); // For each column, the first row not taken by a cell spanning rows above.
        for (var r = 0; r < allRows.Count; r++)
        {
            var column = 0;
            foreach (var element in allRows[r].Children.OfType<HtmlElement>())
            {
                var style = _styles[element];
                if (style.Display != "table-cell")
                {
                    continue;
                }

                while (column < occupied.Count && occupied[column] > r)
                {
                    column++;
                }

                if (column >= MaxColumns)
                {
                    break;
                }

                // HTML, 4.9.11: colspan 1 to 1000, rowspan 0 (to the end) to 65534.
                var span = Math.Min(Math.Clamp(Span(element, "colspan") ?? 1, 1, 1000), MaxColumns - column);
                var rowSpan = Span(element, "rowspan") is { } given and >= 0 ? Math.Min(given, 65534) : 1;
                rowSpan = rowSpan == 0 ? allRows.Count - r : Math.Min(rowSpan, allRows.Count - r);
                for (var c = column; c < column + span; c++)
                {
                    while (occupied.Count <= c)
                    {
                        occupied.Add(0);
                    }

                    occupied[c] = r + rowSpan;
                }

                cells.Add(new TableCell(element, style, r, column, span, rowSpan));
                column += span;
            }
        }

        var columns = occupied.Count;
        var tableStyle = _styles[table];
        var (horizontal, vertical) = tableStyle.BorderSpacing;
        var collapse = tableStyle.BorderCollapse == "collapse";
        var columnOverlaps = new double[columns + 1];
        var rowOverlaps = new double[allRows.Count + 1];
        if (!collapse)
        {
            Array.Fill(columnOverlaps, -horizontal);
            Array.Fill(rowOverlaps, -vertical);
        }
        else
        {
            var border = tableStyle.BorderWidth;
            var (left, right) = (new double[columns + 1], new double[columns + 1]);
            var (top, bottom) = (new double[allRows.Count + 1], new double[allRows.Count + 1]);
            // left[i] is what reaches line i from its left (the table's border, or the cells ending there), right[i] from its right.
            (left[0], right[columns], top[0], bottom[allRows.Count]) = (border.Left, border.Right, border.Top, border.Bottom);
            foreach (var cell in cells)
            {
                var width = cell.Style.BorderWidth;
                left[cell.Column + cell.Columns] = Math.Max(left[cell.Column + cell.Columns], width.Right);
                right[cell.Column] = Math.Max(right[cell.Column], width.Left);
                bottom[cell.Row] = Math.Max(bottom[cell.Row], width.Top);
                top[cell.LastRow + 1] = Math.Max(top[cell.LastRow + 1], width.Bottom);
            }

            for (var i = 0; i <= columns; i++)
            {
                columnOverlaps[i] = Math.Min(left[i], right[i]);
            }

            for (var i = 0; i <= allRows.Count; i++)
            {
                rowOverlaps[i] = Math.Min(top[i], bottom[i]);
            }
        }

        return new TableGrid(captions, allRows, cells, columns, columnOverlaps, rowOverlaps, headers.Count, footers.Count);
    }

    private static int? Span(HtmlElement cell, string attribute) =>
        long.TryParse(cell.GetAttribute(attribute)?.Trim(), System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out var value)
            ? (int)Math.Clamp(value, -1, 65534) : null;

    /// <summary>The narrowest and widest each column can be, and the percentage of the table some cell asks for it.</summary>
    private (double[] Min, double[] Max, double[] Percent, bool[] Fixed) Columns(TableGrid grid)
    {
        var count = grid.ColumnCount;
        var (min, max, percent, isFixed) = (new double[count], new double[count], new double[count], new bool[count]);
        foreach (var cell in grid.Cells.OrderBy(cell => cell.Columns))
        {
            var (cellMin, cellMax) = MeasureBox(cell.Element, cell.Style, margins: false);
            if (cell.Columns == 1)
            {
                var c = cell.Column;
                (min[c], max[c]) = (Math.Max(min[c], cellMin), Math.Max(max[c], cellMax));
                percent[c] = cell.Style.Width.Unit == CssUnit.Percent ? Math.Max(percent[c], cell.Style.Width.Value) : percent[c];
                isFixed[c] |= cell.Style.Width.Unit == CssUnit.Point;
                continue;
            }

            // A spanning cell wider than its columns widens each of them as much.
            var (spanMin, spanMax) = (0.0, 0.0);
            for (var c = cell.Column; c < cell.Column + cell.Columns; c++)
            {
                var inner = c > cell.Column ? grid.ColumnOverlaps[c] : 0;
                (spanMin, spanMax) = (spanMin + min[c] - inner, spanMax + max[c] - inner);
            }

            for (var c = cell.Column; c < cell.Column + cell.Columns; c++)
            {
                min[c] += Math.Max(0, cellMin - spanMin) / cell.Columns;
                max[c] += Math.Max(0, cellMax - spanMax) / cell.Columns;
            }
        }

        for (var c = 0; c < count; c++)
        {
            max[c] = Math.Max(max[c], min[c]);
        }

        return (min, max, percent, isFixed);
    }

    /// <summary>
    /// The width of a table's content box: as asked, never narrower than its content can be; else as wide as its content
    /// wants within <paramref name="available"/>, narrower than its content can be rather than past the page's edge.
    /// </summary>
    private double TableWidth(TableGrid grid, CssComputedStyle style, double available, double containingWidth, double horizontal)
    {
        var (min, max, percent, _) = Columns(grid);
        var overlaps = grid.ColumnOverlaps.Sum();
        var (least, most) = (min.Sum() - overlaps, max.Sum() - overlaps);
        // A table's width is its border box's, as browsers take it.
        return style.Width.Unit switch
        {
            CssUnit.Point => Math.Max(least, style.Width.Value - horizontal),
            CssUnit.Percent => Math.Max(least, (style.Width.Value / 100 * containingWidth) - horizontal),
            _ => Math.Max(0, percent.Any(p => p > 0) ? available : Math.Min(available, most)),
        };
    }

    /// <summary>The columns' widths, which with the overlaps make <paramref name="width"/>.</summary>
    private double[] ColumnWidths(TableGrid grid, double width)
    {
        var (min, max, percent, isFixed) = Columns(grid);
        var total = width + grid.ColumnOverlaps.Sum();
        for (var c = 0; c < max.Length; c++)
        {
            if (percent[c] > 0)
            {
                max[c] = Math.Max(min[c], percent[c] / 100 * total);
                isFixed[c] = true;
            }
        }

        var (sumMin, sumMax) = (min.Sum(), max.Sum());
        if (total <= sumMin)
        {
            // Too narrow for its content: each column gives up the same share, its lines then break where they may not.
            return sumMin > 0 ? [.. min.Select(least => least * Math.Max(0, total) / sumMin)] : min;
        }

        if (total < sumMax)
        {
            var spread = sumMax - sumMin;
            return [.. min.Select((least, c) => least + ((total - sumMin) * (spread > 0 ? (max[c] - least) / spread : 1.0 / min.Length)))];
        }

        // What is left goes to the columns no width was asked for, by how wide they want to be; to all when every one has one.
        var growing = Enumerable.Range(0, max.Length).Where(c => !isFixed[c]).ToList();
        if (growing.Count == 0)
        {
            growing = [.. Enumerable.Range(0, max.Length)];
        }

        var weight = growing.Sum(c => max[c]);
        var widths = (double[])max.Clone();
        foreach (var c in growing)
        {
            widths[c] += (total - sumMax) * (weight > 0 ? max[c] / weight : 1.0 / growing.Count);
        }

        return widths;
    }

    /// <summary>
    /// Lays out the rows of a table. A row that would cross into the next page starts that page instead, under a copy
    /// of the table's header rows, and leaves a copy of its footer rows under the last row of the page it leaves (CSS 2.1,
    /// 17.2: header and footer groups repeat on each page); the first row that does so takes
    /// with it the rows above it and <paramref name="kept"/>, the kept block (a heading) before the table, when they fit there.
    /// </summary>
    // shortcut: rows of tables nested deeper than two cells are not kept whole, since each level lays its rows out again
    // up to three times; a row taller than a page is cut, with no header above
    // its second part; a header or footer taller than a quarter of the page is not repeated.
    private void LayoutTable(TableGrid grid, double left, double width, TextLines lines, string? link, Snapshot? kept)
    {
        if (grid.Rows.Count == 0 || grid.ColumnCount == 0)
        {
            return;
        }

        var widths = grid.Widths ?? ColumnWidths(grid, width);
        var x = new double[grid.ColumnCount + 1];
        x[0] = left - grid.ColumnOverlaps[0];
        for (var c = 0; c < grid.ColumnCount; c++)
        {
            x[c + 1] = x[c] + widths[c] - grid.ColumnOverlaps[c + 1];
        }

        ResolveMargins();
        _keep = null; // Cells do not move a kept block line by line: rows do, whole.
        var keepRows = _cellDepth <= MaxKeptCellDepth;
        // Without a kept block, the header rows go with the first body row: the table box, last opened, goes with them.
        var first = kept ?? (keepRows && grid.HeaderRows > 0 ? TakeSnapshot() with { Open = _open.Count - 1 } : null);
        var table = new TableRows(grid, x, lines, link, grid.Cells.ToLookup(cell => cell.Row), grid.Cells.ToLookup(cell => cell.LastRow));
        var rowTop = _y - grid.RowOverlaps[0];
        var headerHeight = 0.0;
        var headerCounters = (From: _counterChanges.Count, To: _counterChanges.Count);
        var header = (From: 0, To: grid.HeaderRows);
        var footer = (From: grid.Rows.Count - grid.FooterRows, To: grid.Rows.Count);
        // Body rows leave room at the bottom of their page for the copy of the footer.
        var footerHeight = keepRows && grid.FooterRows > 0 && footer.From > grid.HeaderRows ? MeasureRows(table, footer, rowTop) : 0;
        footerHeight = Repeats(footerHeight) ? footerHeight : 0;
        for (var r = 0; r < grid.Rows.Count; r++)
        {
            // The rows before ended with the page. A row that then does not fit under the copy would not on any page.
            var repeated = keepRows && r > grid.HeaderRows && Repeats(headerHeight) && rowTop - (PageOf(rowTop) * _contentHeight) <= Epsilon;
            if (repeated)
            {
                rowTop = RepeatRows(table, rowTop, header, headerCounters);
            }

            var start = keepRows && !repeated ? TakeSnapshot() : null;
            var bottom = LayoutRow(table, r, rowTop);
            var pageStart = PageOf(rowTop) * _contentHeight;
            var reserve = r >= grid.HeaderRows && r < footer.From ? footerHeight : 0;
            if (start is not null && PageOf(bottom + reserve - (2 * Epsilon)) != PageOf(rowTop) && rowTop > pageStart + Epsilon)
            {
                var top = rowTop;
                Rollback(start);
                double? moved = null;
                if (first is not null && r <= grid.HeaderRows)
                {
                    // Its height where nothing pushes its lines down: what must fit below what goes with it.
                    var height = LayoutRow(table, r, pageStart + _contentHeight) - pageStart - _contentHeight;
                    Rollback(start);
                    _keep = first;
                    moved = KeepWithNext(pageStart, pageStart + _contentHeight, top + height);
                }

                if (moved is { } delta)
                {
                    rowTop += delta;
                }
                else
                {
                    if (reserve > 0 && r > grid.HeaderRows)
                    {
                        RepeatRows(table, top, footer, (_counterChanges.Count, _counterChanges.Count));
                    }

                    rowTop = pageStart + _contentHeight;
                    if (r >= grid.HeaderRows && Repeats(headerHeight))
                    {
                        rowTop = RepeatRows(table, rowTop, header, headerCounters);
                    }
                }

                _keep = first = null;
                bottom = LayoutRow(table, r, rowTop);
                if (PageOf(bottom - (2 * Epsilon)) != PageOf(rowTop) && moved is null)
                {
                    // Too tall for a page, under the header copy: it is cut wherever it starts, so it starts where it was.
                    Rollback(start);
                    rowTop = top;
                    bottom = LayoutRow(table, r, rowTop);
                }
            }

            if (r < grid.HeaderRows)
            {
                headerHeight += bottom - rowTop - grid.RowOverlaps[r + 1];
                headerCounters.To = _counterChanges.Count;
            }
            else
            {
                first = null;
            }

            rowTop = bottom - grid.RowOverlaps[r + 1];
        }

        _y = rowTop;
    }

    /// <summary>The height of a copy of <paramref name="rows"/> at the top of the page after <paramref name="top"/>, where nothing pushes their lines down.</summary>
    private double MeasureRows(TableRows table, (int From, int To) rows, double top)
    {
        var start = TakeSnapshot();
        var pageTop = (PageOf(top) + 1) * _contentHeight;
        var height = RepeatRows(table, pageTop, rows, (_counterChanges.Count, _counterChanges.Count)) - pageTop;
        Rollback(start);
        return height;
    }

    private const int MaxKeptCellDepth = 2;

    private bool Repeats(double headerHeight) => headerHeight > 0 && headerHeight <= _contentHeight / 4;

    /// <summary>A table being laid out: its grid, the left edges of its columns, and its cells by first and last row.</summary>
    private sealed record TableRows(
        TableGrid Grid, double[] X, TextLines Lines, string? Link, ILookup<int, TableCell> ByRow, ILookup<int, TableCell> ByLastRow);

    /// <summary>Lays out the cells of row <paramref name="r"/> from <paramref name="rowTop"/>; the bottom of the row.</summary>
    private double LayoutRow(TableRows table, int r, double rowTop, (int From, int To)? copy = null)
    {
        var (grid, x) = (table.Grid, table.X);
        var rowStyle = grid.Widths is null ? _styles[grid.Rows[r]] : null;
        var rowBox = rowStyle?.BackgroundColor is { } background ? new Box(rowStyle, x[0], x[^1] + grid.ColumnOverlaps[^1] - x[0], background) : null;
        if (rowBox is not null)
        {
            _boxes.Add(rowBox);
        }

        var bottom = rowTop + (rowStyle?.Height.Unit == CssUnit.Point ? rowStyle.Height.Value : 0);
        // A copy of the header or footer leaves out its cells that reach into the body.
        bool InCopy(TableCell cell) => copy is not { } rows || (cell.Row >= rows.From && cell.LastRow < rows.To);
        foreach (var cell in table.ByRow[r].Where(InCopy))
        {
            _y = rowTop;
            _positiveMargin = _negativeMargin = 0;
            cell.Start = (_texts.Count, _boxes.Count, _markers.Count);
            var cellLeft = x[cell.Column];
            var cellWidth = x[cell.Column + cell.Columns] + grid.ColumnOverlaps[cell.Column + cell.Columns] - cellLeft;
            var item = grid.Widths is not null; // A flex or grid item keeps its margins inside its cell.
            cell.Box = LayoutBlock(cell.Element, cell.Style, cellLeft, cellWidth, table.Lines, table.Link, cellWidth, itemMargins: item);
            cell.After = item ? Resolve(cell.Style.Margin.Bottom, cellWidth) : 0;
            cell.End = (_texts.Count, _boxes.Count, _markers.Count);
        }

        var ending = table.ByLastRow[r].Where(InCopy).ToList();
        foreach (var cell in ending)
        {
            bottom = Math.Max(bottom, cell.Box!.Bottom + cell.After);
        }

        foreach (var cell in ending)
        {
            Align(cell, bottom - cell.After);
        }

        if (rowBox is not null)
        {
            (rowBox.Top, rowBox.Bottom) = (rowTop, bottom);
        }

        return bottom;
    }

    /// <summary>
    /// Lays out a copy of the header or footer <paramref name="rows"/> from <paramref name="top"/>, without the bookmarks
    /// and link targets they hold (those of the first copy stand); where the row after them starts.
    /// </summary>
    private double RepeatRows(TableRows table, double top, (int From, int To) rows, (int From, int To) headerCounters)
    {
        var (headings, anchors, counters) = (_headings.Count, _anchorOrder.Count, _counterChanges.Count);
        // The lists of the header count again from where they started in the first copy, and go on as they were after.
        var lists = _counterChanges.Skip(headerCounters.From).Take(headerCounters.To - headerCounters.From)
            .DistinctBy(change => change.List).Select(change => (change.List, change.Before, After: _listCounters[change.List])).ToList();
        foreach (var (list, before, _) in lists)
        {
            if (before is { } value)
            {
                _listCounters[list] = value;
            }
            else
            {
                _listCounters.Remove(list);
            }
        }

        for (var h = rows.From; h < rows.To; h++)
        {
            top = LayoutRow(table, h, top, rows) - table.Grid.RowOverlaps[h + 1];
        }

        _headings.RemoveRange(headings, _headings.Count - headings);
        _anchorOrder.RemoveRange(anchors, _anchorOrder.Count - anchors); // AddAnchor kept the first copy's targets.
        UndoCounters(counters);
        foreach (var (list, _, after) in lists)
        {
            _listCounters[list] = after;
        }
        return top;
    }

    /// <summary>Stretches a cell to the bottom of its last row, and moves its content down as its <c>vertical-align</c> says, when it is on one page.</summary>
    private void Align(TableCell cell, double bottom)
    {
        var box = cell.Box!;
        var share = (cell.Alignment ?? cell.Style.VerticalAlign) switch
        {
            "middle" or "center" => 0.5,
            "bottom" or "flex-end" or "end" or "self-end" => 1.0,
            _ => 0.0,
        };
        var offset = (bottom - box.Bottom) * share;
        box.Bottom = bottom;
        if (offset <= Epsilon || PageOf(box.Top!.Value) != PageOf(bottom - Epsilon))
        {
            return;
        }

        for (var i = cell.Start.Texts; i < cell.End.Texts; i++)
        {
            _texts[i] = _texts[i] with { Top = _texts[i].Top + offset };
        }

        for (var i = cell.Start.Boxes; i < cell.End.Boxes; i++)
        {
            if (_boxes[i] != box)
            {
                (_boxes[i].Top, _boxes[i].Bottom) = (_boxes[i].Top + offset, _boxes[i].Bottom + offset);
            }
        }

        for (var i = cell.Start.Markers; i < cell.End.Markers; i++)
        {
            _markers[i] = _markers[i] with { Top = _markers[i].Top + offset };
        }
    }

    /// <summary>
    /// How narrow and how wide a block can be (CSS Sizing 3, 5): its widest word, image or narrowest child, and its
    /// widest line unbroken or widest child; with its padding and borders, and its margins in points when
    /// <paramref name="margins"/>. A width in points is both.
    /// </summary>
    private (double Min, double Max) MeasureBox(HtmlElement element, CssComputedStyle style, bool margins)
    {
        var (padding, border, margin) = (style.Padding, style.BorderWidth, style.Margin);
        var outside = Resolve(padding.Left, 0) + Resolve(padding.Right, 0) + border.Left + border.Right +
            (margins ? Resolve(margin.Left, 0) + Resolve(margin.Right, 0) : 0);
        var (min, max) = Measure(element, style);
        if (style.Width.Unit == CssUnit.Point)
        {
            // A table's width is its border box's; anything else's, its content box's.
            var inside = outside - (margins ? Resolve(margin.Left, 0) + Resolve(margin.Right, 0) : 0);
            var fixedWidth = style.Display is "table" or "inline-table"
                ? Math.Max(min + inside, style.Width.Value) + outside - inside
                : Math.Max(min, style.Width.Value) + outside;
            return (fixedWidth, fixedWidth);
        }

        return (min + outside, max + outside);
    }

    /// <summary>How narrow and how wide the content of a block can be, measured once.</summary>
    private (double Min, double Max) Measure(HtmlElement element, CssComputedStyle style)
    {
        var measuring = _measuring;
        _measuring = true;
        try
        {
            return MeasureCore(element, style);
        }
        finally
        {
            _measuring = measuring;
        }
    }

    private (double Min, double Max) MeasureCore(HtmlElement element, CssComputedStyle style)
    {
        if (_measures.TryGetValue(element, out var known))
        {
            return known;
        }

        var (min, max) = (0.0, 0.0);
        if (style.Display is "table" or "inline-table" && BuildGrid(element) is { Rows.Count: > 0 } grid)
        {
            var (columnMin, columnMax, _, _) = Columns(grid);
            var overlaps = grid.ColumnOverlaps.Sum();
            (min, max) = (Math.Max(0, columnMin.Sum() - overlaps), Math.Max(0, columnMax.Sum() - overlaps));
            foreach (var caption in grid.Captions)
            {
                var (captionMin, captionMax) = MeasureBox(caption, _styles[caption], margins: true);
                (min, max) = (Math.Max(min, captionMin), Math.Max(max, captionMax));
            }
        }
        else
        {
            var inline = new InlineContent(_vertical);
            void Flush()
            {
                if (inline.Runs.Count > 0 && inline.HasContent)
                {
                    foreach (var line in RichTextLayout.Break(inline.Runs, double.PositiveInfinity))
                    {
                        max = Math.Max(max, line.Width);
                        var word = 0.0;
                        foreach (var segment in line.Segments)
                        {
                            word = segment.IsSpace ? 0 : word + segment.Width;
                            min = Math.Max(min, word);
                        }
                    }
                }

                inline = new InlineContent(_vertical);
            }

            void Block(HtmlElement child, CssComputedStyle childStyle, InlineContext context)
            {
                Flush();
                var (childMin, childMax) = MeasureBox(child, childStyle, margins: true);
                (min, max) = (Math.Max(min, childMin), Math.Max(max, childMax));
            }

            foreach (var child in element.Children)
            {
                Collect(child, default, () => inline, null, Block, record: false);
            }

            Flush();
        }

        _measures[element] = (min, max);
        return (min, max);
    }
}
