// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Buffers;
using Thor.Pdf.Geometry;

namespace Thor.Pdf.Text;

/// <summary>
/// Columns: lines a gutter splits are read column by column, but only when the file draws each side as a flow of its
/// own and each side holds lines of text. Tables, mostly drawn row by row, labels facing short values, and form fields
/// (annotations, drawn after the page) keep being read line by line across the page.
/// </summary>
internal static partial class TextLayoutEngine
{
    /// <summary>A gap between the glyphs of a line at least this many font sizes wide may belong to a gutter.</summary>
    private const double GutterRatio = 0.8;

    /// <summary>The narrowest a gutter may get, in font sizes, as the lines it runs through narrow it.</summary>
    private const double MinimumGutterRatio = 0.5;

    /// <summary>How far, in font sizes, a line on one side may reach into the gutter: the end of a column line, not a page number.</summary>
    private const double ReachRatio = 1.0;

    /// <summary>Lines with glyphs on both sides of a gutter, at the least, for it to split columns.</summary>
    private const int MinimumColumnLines = 3;

    /// <summary>Glyphs per line on each side of a gutter, on average, at the least: lines of text, not labels and values.</summary>
    private const int MinimumColumnGlyphs = 15;

    /// <summary>Gutters split per direction of a page, at the most: more columns than any newspaper has.</summary>
    private const int MaxColumnSplits = 16;

    /// <summary>Wide gaps kept per line: a gutter line has a few; a line of thousands costs no more.</summary>
    // shortcut: the first ones along the line; keep the widest instead if a column line with many table cells is missed.
    private const int MaxGapsPerLine = 8;

    /// <summary>A gap along a line between two glyphs, and the smaller font size of the two.</summary>
    private readonly record struct Gap(double Low, double High, double FontSize);

    /// <summary>Lines <c>[Start, End)</c> of the line list, which the gutter <c>[Low, High]</c> splits.</summary>
    private readonly record struct ColumnRegion(int Start, int End, double Low, double High);

    /// <summary>
    /// What the column search needs of each line from <see cref="First"/> on, measured once: its wide gaps and the
    /// extent of its glyphs along the line. The arrays are rented.
    /// </summary>
    private readonly record struct LineShapes(int First, Gap[] Gaps, int[] GapCounts, double[] Leading, double[] Trailing);

    /// <summary>
    /// Splits into columns the lines of one direction, from <paramref name="first"/> on in <paramref name="lines"/>.
    /// Glyphs drawn from <paramref name="annotationOrder"/> on are annotations, never part of a column.
    /// </summary>
    private static void SplitColumns(ReadOnlySpan<EmittedGlyph> all, ReadOnlySpan<Placed> placed, double angle, List<IndexRange> lines, int first, int annotationOrder)
    {
        var radians = angle * Math.PI / 180;
        var direction = new PdfPoint(Math.Cos(radians), Math.Sin(radians));

        // After a split, the parts are scanned again: the right part of three columns holds the second gutter. Each
        // scan reads the rest of the page, so the splits are bounded.
        var start = first;
        for (var splits = 0; splits < MaxColumnSplits && FindColumns(all, placed, direction, lines, start, annotationOrder) is { } region; splits++)
        {
            start = region.Start;
            SplitRegion(placed, lines, region);
        }
    }

    private static ColumnRegion? FindColumns(ReadOnlySpan<EmittedGlyph> all, ReadOnlySpan<Placed> placed, PdfPoint direction, List<IndexRange> lines, int first, int annotationOrder)
    {
        var count = lines.Count - first;
        if (count < MinimumColumnLines)
        {
            return null;
        }

        var shapes = new LineShapes(first, ArrayPool<Gap>.Shared.Rent(count * MaxGapsPerLine), ArrayPool<int>.Shared.Rent(count), ArrayPool<double>.Shared.Rent(count), ArrayPool<double>.Shared.Rent(count));
        try
        {
            // Fewer than three lines with a wide gap, most pages: no gutter can run through three lines.
            if (Measure(all, placed, direction, lines, shapes) < MinimumColumnLines)
            {
                return null;
            }

            var line = first;
            while (line < lines.Count)
            {
                var next = line + 1;
                for (var g = 0; g < shapes.GapCounts[line - first]; g++)
                {
                    var region = Grow(lines, shapes, line, shapes.Gaps[((line - first) * MaxGapsPerLine) + g]);
                    // Fewer than three lines never read as columns (IsText): not worth weighing.
                    if (region.End - region.Start >= MinimumColumnLines && Flow(placed, lines, region, annotationOrder) is { } columns)
                    {
                        return columns;
                    }

                    // The longest flow of a region was weighed: its lines are not tried as starts again, so the search
                    // stays linear in lines.
                    next = Math.Max(next, region.End);
                }

                line = next;
            }

            return null;
        }
        finally
        {
            ArrayPool<Gap>.Shared.Return(shapes.Gaps);
            ArrayPool<int>.Shared.Return(shapes.GapCounts);
            ArrayPool<double>.Shared.Return(shapes.Leading);
            ArrayPool<double>.Shared.Return(shapes.Trailing);
        }
    }

    /// <summary>Fills <paramref name="shapes"/> and returns how many lines have a wide gap.</summary>
    private static int Measure(ReadOnlySpan<EmittedGlyph> all, ReadOnlySpan<Placed> placed, PdfPoint direction, List<IndexRange> lines, LineShapes shapes)
    {
        var withGaps = 0;
        for (var i = shapes.First; i < lines.Count; i++)
        {
            var index = i - shapes.First;
            var line = placed.Slice(lines[i].Start, lines[i].Count);
            var gaps = shapes.Gaps.AsSpan(index * MaxGapsPerLine, MaxGapsPerLine);
            var (count, end, previousSize) = (0, double.NegativeInfinity, 0.0);
            foreach (var item in line)
            {
                ref readonly var glyph = ref all[item.Index];
                var size = Math.Min(previousSize, glyph.FontSize);
                if (size > 0 && item.Leading - end >= GutterRatio * size && count < MaxGapsPerLine)
                {
                    gaps[count++] = new Gap(end, item.Leading, size);
                }

                // The farthest edge so far: when glyphs overlap, the last one need not hold it.
                end = Math.Max(end, Math.Max(item.Start, (direction.X * glyph.BaselineEnd.X) + (direction.Y * glyph.BaselineEnd.Y)));
                previousSize = glyph.FontSize;
            }

            (shapes.GapCounts[index], shapes.Leading[index], shapes.Trailing[index]) = (count, line[0].Leading, end);
            withGaps += count > 0 ? 1 : 0;
        }

        return withGaps;
    }

    /// <summary>
    /// The lines from <paramref name="line"/> down that the gutter of <paramref name="gap"/> runs through: each has a
    /// gap that keeps it open, narrowed to their common part, or lies on one side of it (see <see cref="Narrow"/>).
    /// </summary>
    private static ColumnRegion Grow(List<IndexRange> lines, LineShapes shapes, int line, Gap gap)
    {
        var (low, high) = (gap.Low, gap.High);
        var end = line + 1;
        for (; end < lines.Count; end++)
        {
            var index = end - shapes.First;
            if (OpenGap(shapes.Gaps.AsSpan(index * MaxGapsPerLine, shapes.GapCounts[index]), low, high, gap.FontSize) is { } open)
            {
                (low, high) = (Math.Max(low, open.Low), Math.Min(high, open.High));
            }
            else if (Narrow(shapes.Leading[index], shapes.Trailing[index], low, high, gap.FontSize) is { } narrowed)
            {
                (low, high) = narrowed;
            }
            else
            {
                break;
            }
        }

        return new ColumnRegion(line, end, low, high);
    }

    /// <summary>The first gap of a line that keeps the gutter <c>[low, high]</c> open at least <see cref="MinimumGutterRatio"/> font sizes wide.</summary>
    private static Gap? OpenGap(ReadOnlySpan<Gap> gaps, double low, double high, double fontSize)
    {
        foreach (var gap in gaps)
        {
            if (Math.Min(high, gap.High) - Math.Max(low, gap.Low) >= MinimumGutterRatio * Math.Min(fontSize, gap.FontSize))
            {
                return gap;
            }
        }

        return null;
    }

    /// <summary>
    /// The gutter a line on one side of it leaves open. The line may reach <see cref="ReachRatio"/> font sizes into it,
    /// as the end of a column line does. Null otherwise: a title across the page, or a page number inside the gutter,
    /// ends the region. A gutter narrowed to a sliver ends at the next line that spans it, whose gap must keep it
    /// <see cref="MinimumGutterRatio"/> font sizes wide.
    /// </summary>
    private static (double Low, double High)? Narrow(double leading, double trailing, double low, double high, double fontSize)
    {
        var reach = ReachRatio * fontSize;
        if (trailing < high)
        {
            return trailing <= low + reach ? (Math.Max(low, trailing), high) : null;
        }

        return leading > low && leading >= high - reach ? (low, Math.Min(high, leading)) : null;
    }

    /// <summary>
    /// The longest run of lines of the region that reads as columns: the file draws all of one side before any of the
    /// other, no line holds annotations, at least <see cref="MinimumColumnLines"/> lines have both sides, and each
    /// side averages <see cref="MinimumColumnGlyphs"/> glyphs a line. A running head or a page number drawn apart
    /// from the columns falls outside the run. Null when no run qualifies.
    /// </summary>
    private static ColumnRegion? Flow(ReadOnlySpan<Placed> placed, List<IndexRange> lines, ColumnRegion region, int annotationOrder)
    {
        var count = region.End - region.Start;
        var orders = ArrayPool<int>.Shared.Rent(count * 6);
        try
        {
            var leftFirst = orders.AsSpan(0, count);
            var leftLast = orders.AsSpan(count, count);
            var rightFirst = orders.AsSpan(2 * count, count);
            var rightLast = orders.AsSpan(3 * count, count);
            var queues = orders.AsSpan(4 * count, 2 * count);
            DrawingOrders(placed, lines, region, annotationOrder, leftFirst, leftLast, rightFirst, rightLast);
            var leftThenRight = LongestRun(leftLast, rightFirst, queues);
            var rightThenLeft = LongestRun(rightLast, leftFirst, queues);
            var (start, end) = leftThenRight.End - leftThenRight.Start >= rightThenLeft.End - rightThenLeft.Start ? leftThenRight : rightThenLeft;
            var run = region with { Start = region.Start + start, End = region.Start + end };
            return IsText(placed, lines, run) ? run : null;
        }
        finally
        {
            ArrayPool<int>.Shared.Return(orders);
        }
    }

    /// <summary>
    /// The first and last drawing positions of each side of each line, int.MaxValue and int.MinValue for a side
    /// without glyphs. A line with annotation glyphs gets crossed ranges, which no run can hold.
    /// </summary>
    private static void DrawingOrders(ReadOnlySpan<Placed> placed, List<IndexRange> lines, ColumnRegion region, int annotationOrder, Span<int> leftFirst, Span<int> leftLast, Span<int> rightFirst, Span<int> rightLast)
    {
        var middle = (region.Low + region.High) / 2;
        for (var i = 0; i < leftFirst.Length; i++)
        {
            var line = placed.Slice(lines[region.Start + i].Start, lines[region.Start + i].Count);
            var split = SplitPoint(line, middle);
            (leftFirst[i], leftLast[i], rightFirst[i], rightLast[i]) = (int.MaxValue, int.MinValue, int.MaxValue, int.MinValue);
            for (var j = 0; j < line.Length; j++)
            {
                var order = line[j].ContentOrder;
                if (order >= annotationOrder)
                {
                    (leftFirst[i], leftLast[i], rightFirst[i], rightLast[i]) = (int.MinValue, int.MaxValue, int.MinValue, int.MaxValue);
                    break;
                }

                if (j < split)
                {
                    (leftFirst[i], leftLast[i]) = (Math.Min(leftFirst[i], order), Math.Max(leftLast[i], order));
                }
                else
                {
                    (rightFirst[i], rightLast[i]) = (Math.Min(rightFirst[i], order), Math.Max(rightLast[i], order));
                }
            }
        }
    }

    /// <summary>
    /// The longest run <c>[Start, End)</c> where every <paramref name="lasts"/> is below every <paramref name="firsts"/>:
    /// one side drawn before the other. Two indices sweep the lines once, with a queue for the greatest of
    /// <paramref name="lasts"/> and one for the least of <paramref name="firsts"/> in the run.
    /// </summary>
    private static (int Start, int End) LongestRun(ReadOnlySpan<int> lasts, ReadOnlySpan<int> firsts, Span<int> queues)
    {
        var greatest = queues[..lasts.Length];
        var least = queues[lasts.Length..];
        var (greatestHead, greatestTail, leastHead, leastTail) = (0, 0, 0, 0);
        var (best, start) = ((0, 0), 0);
        for (var end = 0; end < lasts.Length; end++)
        {
            while (greatestTail > greatestHead && lasts[greatest[greatestTail - 1]] <= lasts[end])
            {
                greatestTail--;
            }

            while (leastTail > leastHead && firsts[least[leastTail - 1]] >= firsts[end])
            {
                leastTail--;
            }

            (greatest[greatestTail++], least[leastTail++]) = (end, end);
            while (start <= end && lasts[greatest[greatestHead]] >= firsts[least[leastHead]])
            {
                start++;
                greatestHead += greatest[greatestHead] < start ? 1 : 0;
                leastHead += least[leastHead] < start ? 1 : 0;
                if (greatestHead == greatestTail || leastHead == leastTail)
                {
                    break;
                }
            }

            if (end + 1 - start > best.Item2 - best.Item1)
            {
                best = (start, end + 1);
            }
        }

        return best;
    }

    /// <summary>True when at least <see cref="MinimumColumnLines"/> lines of the run have both sides, each side averaging <see cref="MinimumColumnGlyphs"/> glyphs a line.</summary>
    private static bool IsText(ReadOnlySpan<Placed> placed, List<IndexRange> lines, ColumnRegion run)
    {
        var middle = (run.Low + run.High) / 2;
        var (leftLines, leftGlyphs, rightLines, rightGlyphs, bothSides) = (0, 0, 0, 0, 0);
        for (var i = run.Start; i < run.End; i++)
        {
            var split = SplitPoint(placed.Slice(lines[i].Start, lines[i].Count), middle);
            leftLines += split > 0 ? 1 : 0;
            rightLines += split < lines[i].Count ? 1 : 0;
            bothSides += split > 0 && split < lines[i].Count ? 1 : 0;
            leftGlyphs += split;
            rightGlyphs += lines[i].Count - split;
        }

        return bothSides >= MinimumColumnLines && leftGlyphs >= MinimumColumnGlyphs * leftLines && rightGlyphs >= MinimumColumnGlyphs * rightLines;
    }

    /// <summary>The number of glyphs of a line, sorted along it, that start before <paramref name="middle"/>.</summary>
    private static int SplitPoint(ReadOnlySpan<Placed> line, double middle)
    {
        var split = 0;
        while (split < line.Length && line[split].Leading < middle)
        {
            split++;
        }

        return split;
    }

    /// <summary>Replaces the lines of the region with their left parts, top to bottom, then their right parts.</summary>
    private static void SplitRegion(ReadOnlySpan<Placed> placed, List<IndexRange> lines, ColumnRegion region)
    {
        var middle = (region.Low + region.High) / 2;
        var left = new List<IndexRange>();
        var right = new List<IndexRange>();
        for (var i = region.Start; i < region.End; i++)
        {
            var line = lines[i];
            var split = SplitPoint(placed.Slice(line.Start, line.Count), middle);
            if (split > 0)
            {
                left.Add(new IndexRange(line.Start, split));
            }

            if (split < line.Count)
            {
                right.Add(new IndexRange(line.Start + split, line.Count - split));
            }
        }

        lines.RemoveRange(region.Start, region.End - region.Start);
        lines.InsertRange(region.Start, [.. left, .. right]);
    }
}
