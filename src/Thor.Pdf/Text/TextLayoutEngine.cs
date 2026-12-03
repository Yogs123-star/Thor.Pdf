// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Buffers;
using System.Runtime.InteropServices;
using Thor.Pdf.Geometry;

namespace Thor.Pdf.Text;

/// <summary>
/// Puts glyphs back in reading order. Glyphs are grouped by writing direction, then into lines whose baselines lie
/// within a tolerance proportional to the font size, then sorted along each line; lines a gutter splits into columns
/// are then read column by column (see TextLayoutEngine.Columns). A space is inserted where the gap between two
/// glyphs is wider than half a space. Glyphs drawn twice at the same place (fake bold) are kept once.
/// </summary>
/// <remarks>
/// The work happens in arrays rented from the shared pool, on indices into the glyphs the interpreter emitted. Every
/// sort uses a total order that ends on the position of the glyph before the sort, so it gives what a stable sort
/// would. Most pages are drawn in reading order, so each sort first checks whether its glyphs are already in order.
/// </remarks>
internal static partial class TextLayoutEngine
{
    private const double LineToleranceRatio = 0.4;
    private const double AngleTolerance = 1.0;

    /// <summary>Lays out the glyphs of a page.</summary>
    /// <param name="pageNumber">The 1-based number of the page.</param>
    /// <param name="glyphs">The glyphs in drawing order, as the interpreter emitted them.</param>
    /// <param name="fontNames">The font names the glyphs refer to by <see cref="EmittedGlyph.FontIndex"/>.</param>
    /// <param name="warnings">The problems met while reading the page.</param>
    /// <param name="arena">Where a page kept for the life of its document, by the page cache, takes its records; null otherwise. See <see cref="GlyphRecordBlocks"/>.</param>
    /// <param name="annotationOrder">The drawing position of the first glyph of an annotation, after the page content; glyphs from there on never form columns.</param>
    /// <param name="annotationBoxes">The annotations that drew glyphs, in drawing order; a line where they cover page text is read as two. See <see cref="SeparateAnnotations"/>.</param>
    public static PdfPageText Build(int pageNumber, ReadOnlySpan<EmittedGlyph> glyphs, IReadOnlyList<string> fontNames, IReadOnlyList<string> warnings, GlyphRecordArena? arena = null, int annotationOrder = int.MaxValue, List<AnnotationBox>? annotationBoxes = null)
    {
        var kept = ArrayPool<int>.Shared.Rent(glyphs.Length);
        var angles = ArrayPool<double>.Shared.Rent(glyphs.Length);
        var placed = ArrayPool<Placed>.Shared.Rent(glyphs.Length);
        try
        {
            var count = RemoveDuplicates(glyphs, kept, out var characters);
            var lines = new List<IndexRange>();
            var coverageBudget = MaxCoverageTests;
            foreach (var cluster in ClusterByDirection(glyphs, kept.AsSpan(0, count), angles.AsSpan(0, count)))
            {
                var first = lines.Count;
                BuildLines(glyphs, kept.AsSpan(cluster.Start, cluster.Count), cluster.Angle, placed.AsSpan(cluster.Start, cluster.Count), cluster.Start, lines);
                if (annotationBoxes is not null)
                {
                    SeparateAnnotations(glyphs, placed.AsSpan(0, count), lines, first, annotationOrder, CollectionsMarshal.AsSpan(annotationBoxes), ref coverageBudget);
                }

                SplitColumns(glyphs, placed.AsSpan(0, count), cluster.Angle, lines, first, annotationOrder);
            }

            return Compose(pageNumber, glyphs, placed.AsSpan(0, count), characters, lines, fontNames, warnings, arena);
        }
        finally
        {
            ArrayPool<int>.Shared.Return(kept);
            ArrayPool<double>.Shared.Return(angles);
            ArrayPool<Placed>.Shared.Return(placed);
        }
    }

    /// <summary>
    /// The index of a glyph in the emitted glyphs, with its coordinates across and along the line direction, its
    /// position before sorting, and its position in drawing order.
    /// </summary>
    private readonly record struct Placed(int Index, double Perpendicular, double Start, double Leading, int Order, int ContentOrder);

    private readonly record struct AngleKey(double Angle, int Order);

    /// <summary>Glyphs <c>[Start, Start + Count)</c> of the working array share a writing direction.</summary>
    private readonly record struct DirectionCluster(int Start, int Count, double Angle, int Order);

    /// <summary>Items <c>[Start, Start + Count)</c> of a working array: a run of angles, or a line of the placed array.</summary>
    private readonly record struct IndexRange(int Start, int Count);

    /// <summary>
    /// Groups glyphs whose writing directions differ by at most <see cref="AngleTolerance"/> degrees from their
    /// neighbour, so that slightly skewed words (common in OCR text layers) stay on one line. The glyphs are reordered
    /// in place, by angle; the clusters come back in the order their lines are read: the largest first.
    /// </summary>
    private static DirectionCluster[] ClusterByDirection(ReadOnlySpan<EmittedGlyph> all, Span<int> glyphs, Span<double> angles)
    {
        // Neighbouring glyphs nearly always share their direction: work its angle out again only when its bits change.
        var previous = default(PdfPoint);
        var angle = 0.0;
        for (var i = 0; i < glyphs.Length; i++)
        {
            var direction = all[glyphs[i]].Direction;
            if (i == 0 || !SameBits(direction, previous))
            {
                angle = Math.Atan2(direction.Y, direction.X) * 180 / Math.PI;
                previous = direction;
            }

            angles[i] = angle;
        }

        SortByAngle(glyphs, angles);
        var segments = SplitByAngle(angles);

        // -180 and +180 degrees are the same direction: join the two ends of the range when they meet.
        if (segments.Count > 1 && angles[0] + 360 - angles[^1] <= AngleTolerance)
        {
            var last = segments[^1];
            RotateRight(glyphs, last.Count);
            RotateRight(angles, last.Count);
            for (var i = 0; i < last.Count; i++)
            {
                angles[i] -= 360;
            }

            segments.RemoveAt(segments.Count - 1);
            segments[0] = new IndexRange(0, segments[0].Count + last.Count);
            for (var i = 1; i < segments.Count; i++)
            {
                segments[i] = new IndexRange(segments[i].Start + last.Count, segments[i].Count);
            }
        }

        var clusters = new DirectionCluster[segments.Count];
        for (var i = 0; i < clusters.Length; i++)
        {
            clusters[i] = new DirectionCluster(segments[i].Start, segments[i].Count, Average(angles.Slice(segments[i].Start, segments[i].Count)), i);
        }

        Array.Sort(clusters, CompareClusters);
        return clusters;
    }

    /// <summary>True when both points have the same bits: unlike <c>==</c>, it tells 0 from -0, whose angles differ.</summary>
    private static bool SameBits(PdfPoint a, PdfPoint b) =>
        BitConverter.DoubleToInt64Bits(a.X) == BitConverter.DoubleToInt64Bits(b.X)
        && BitConverter.DoubleToInt64Bits(a.Y) == BitConverter.DoubleToInt64Bits(b.Y);

    private static void SortByAngle(Span<int> glyphs, Span<double> angles)
    {
        if (IsSorted<double, AngleOrder>(angles, default))
        {
            return;
        }

        var keys = ArrayPool<AngleKey>.Shared.Rent(angles.Length);
        try
        {
            var span = keys.AsSpan(0, angles.Length);
            for (var i = 0; i < span.Length; i++)
            {
                span[i] = new AngleKey(angles[i], i);
            }

            span.Sort(glyphs, default(AngleOrder));
            for (var i = 0; i < span.Length; i++)
            {
                angles[i] = span[i].Angle;
            }
        }
        finally
        {
            ArrayPool<AngleKey>.Shared.Return(keys);
        }
    }

    /// <summary>Splits glyphs sorted by angle where two neighbours differ by more than <see cref="AngleTolerance"/>.</summary>
    private static List<IndexRange> SplitByAngle(ReadOnlySpan<double> angles)
    {
        var segments = new List<IndexRange>();
        var start = 0;
        for (var i = 1; i <= angles.Length; i++)
        {
            if (i == angles.Length || angles[i] - angles[i - 1] > AngleTolerance)
            {
                segments.Add(new IndexRange(start, i - start));
                start = i;
            }
        }

        return segments;
    }

    /// <summary>Moves the last <paramref name="count"/> items to the front, keeping the order of both parts.</summary>
    private static void RotateRight<T>(Span<T> items, int count)
    {
        items.Reverse();
        items[..count].Reverse();
        items[count..].Reverse();
    }

    /// <summary>The mean, summed from the first item on, as <see cref="Enumerable.Average(IEnumerable{double})"/> does.</summary>
    private static double Average(ReadOnlySpan<double> values)
    {
        var sum = values[0];
        for (var i = 1; i < values.Length; i++)
        {
            sum += values[i];
        }

        return sum / values.Length;
    }

    /// <summary>The largest cluster first, then the one closest to horizontal, then the smallest angle.</summary>
    private static int CompareClusters(DirectionCluster a, DirectionCluster b)
    {
        var order = b.Count.CompareTo(a.Count);
        if (order == 0)
        {
            order = Math.Abs(a.Angle).CompareTo(Math.Abs(b.Angle));
        }

        return order != 0 ? order : a.Order.CompareTo(b.Order);
    }

    private static void BuildLines(ReadOnlySpan<EmittedGlyph> all, ReadOnlySpan<int> glyphs, double angle, Span<Placed> placed, int offset, List<IndexRange> lines)
    {
        var radians = angle * Math.PI / 180;
        var (cos, sin) = (Math.Cos(radians), Math.Sin(radians));
        for (var i = 0; i < glyphs.Length; i++)
        {
            ref readonly var g = ref all[glyphs[i]];
            var start = (cos * g.BaselineStart.X) + (sin * g.BaselineStart.Y);
            var end = (cos * g.BaselineEnd.X) + (sin * g.BaselineEnd.Y);
            placed[i] = new Placed(glyphs[i], (-sin * g.BaselineStart.X) + (cos * g.BaselineStart.Y), start, Math.Min(start, end), i, g.ContentOrder);
        }

        SortIfNeeded<AcrossLines>(placed);
        var lineStart = 0;
        var reference = 0.0;
        var referenceSize = 0.0;
        for (var i = 0; i < placed.Length; i++)
        {
            var item = placed[i];
            var fontSize = all[item.Index].FontSize;
            var tolerance = LineToleranceRatio * Math.Max(1.0, Math.Min(referenceSize, fontSize));
            if (i > lineStart && Math.Abs(reference - item.Perpendicular) > tolerance)
            {
                SortIfNeeded<AlongLine>(placed[lineStart..i]);
                lines.Add(new IndexRange(offset + lineStart, i - lineStart));
                lineStart = i;
            }

            if (i == lineStart)
            {
                reference = item.Perpendicular;
                referenceSize = fontSize;
            }
        }

        if (placed.Length > lineStart)
        {
            SortIfNeeded<AlongLine>(placed[lineStart..]);
            lines.Add(new IndexRange(offset + lineStart, placed.Length - lineStart));
        }
    }

    /// <summary>
    /// Sorts unless already sorted, then numbers the items by their new position, so that a later sort of part of the
    /// span breaks its ties in this order.
    /// </summary>
    private static void SortIfNeeded<TOrder>(Span<Placed> items)
        where TOrder : struct, IComparer<Placed>
    {
        if (IsSorted<Placed, TOrder>(items, default))
        {
            return;
        }

        items.Sort(default(TOrder));
        for (var i = 0; i < items.Length; i++)
        {
            items[i] = items[i] with { Order = i };
        }
    }

    private static bool IsSorted<T, TOrder>(ReadOnlySpan<T> items, TOrder order)
        where TOrder : struct, IComparer<T>
    {
        for (var i = 1; i < items.Length; i++)
        {
            if (order.Compare(items[i - 1], items[i]) > 0)
            {
                return false;
            }
        }

        return true;
    }

    // The orders are structures rather than delegates, so that the JIT compiles a sort for each and inlines its comparisons.

    /// <summary>Angles in increasing order, then glyphs by their position before the sort.</summary>
    private readonly struct AngleOrder : IComparer<AngleKey>, IComparer<double>
    {
        public int Compare(AngleKey x, AngleKey y)
        {
            var order = x.Angle.CompareTo(y.Angle);
            return order != 0 ? order : x.Order.CompareTo(y.Order);
        }

        public int Compare(double x, double y) => x.CompareTo(y);
    }

    /// <summary>Lines from the top of the direction to its bottom, then glyphs by their start along the line.</summary>
    private readonly struct AcrossLines : IComparer<Placed>
    {
        public int Compare(Placed x, Placed y)
        {
            var order = y.Perpendicular.CompareTo(x.Perpendicular);
            if (order == 0)
            {
                order = x.Start.CompareTo(y.Start);
            }

            return order != 0 ? order : x.Order.CompareTo(y.Order);
        }
    }

    /// <summary>Glyphs by their leading edge along the line, then in drawing order.</summary>
    private readonly struct AlongLine : IComparer<Placed>
    {
        public int Compare(Placed x, Placed y)
        {
            var order = x.Leading.CompareTo(y.Leading);
            if (order == 0)
            {
                order = x.ContentOrder.CompareTo(y.ContentOrder);
            }

            return order != 0 ? order : x.Order.CompareTo(y.Order);
        }
    }
}
