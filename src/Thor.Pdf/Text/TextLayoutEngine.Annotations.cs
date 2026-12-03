// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Buffers;
using Thor.Pdf.Geometry;

namespace Thor.Pdf.Text;

/// <summary>The rectangle of an annotation that drew the glyphs of drawing positions <c>[FirstOrder, EndOrder)</c>.</summary>
internal readonly record struct AnnotationBox(PdfRectangle Box, int FirstOrder, int EndOrder);

/// <summary>Annotations drawn over the page text, such as comb fields filled over the dot leaders of a printed form.</summary>
internal static partial class TextLayoutEngine
{
    /// <summary>Glyph-in-rectangle tests allowed per page, so that a crafted page of widgets cannot make the check quadratic.</summary>
    private const int MaxCoverageTests = 1 << 20;

    /// <summary>
    /// Splits in two, page glyphs first, each line where an annotation that drew glyphs on it covers page glyphs with
    /// its rectangle: sorted along the line, the two would interleave (<c>.1..2..3.</c>). A field beside its label,
    /// whose rectangle covers no page glyph, stays on the label's line.
    /// </summary>
    /// <param name="all">The emitted glyphs.</param>
    /// <param name="placed">The placed glyphs that <paramref name="lines"/> slice.</param>
    /// <param name="lines">The lines; those from <paramref name="first"/> on, of one direction, are checked.</param>
    /// <param name="first">The first line of the direction.</param>
    /// <param name="annotationOrder">The drawing position of the first annotation glyph.</param>
    /// <param name="boxes">The annotations that drew glyphs, in drawing order.</param>
    /// <param name="budget">The tests left for the page; once spent, lines are left as they are.</param>
    private static void SeparateAnnotations(ReadOnlySpan<EmittedGlyph> all, Span<Placed> placed, List<IndexRange> lines, int first, int annotationOrder, ReadOnlySpan<AnnotationBox> boxes, ref int budget)
    {
        var owners = new List<int>();
        for (var i = first; i < lines.Count; i++)
        {
            var line = placed.Slice(lines[i].Start, lines[i].Count);
            if (!IsCoveredByItsAnnotations(all, line, annotationOrder, boxes, owners, ref budget))
            {
                continue;
            }

            var pageCount = PartitionPageFirst(line, annotationOrder);
            lines[i] = new IndexRange(lines[i].Start, pageCount);
            lines.Insert(i + 1, new IndexRange(lines[i].Start + pageCount, line.Length - pageCount));
            i++;
        }
    }

    /// <summary>True when a visible page glyph of the line has its baseline middle in the rectangle of an annotation that drew glyphs on the line.</summary>
    private static bool IsCoveredByItsAnnotations(ReadOnlySpan<EmittedGlyph> all, ReadOnlySpan<Placed> line, int annotationOrder, ReadOnlySpan<AnnotationBox> boxes, List<int> owners, ref int budget)
    {
        owners.Clear();
        var pageGlyphs = 0;
        foreach (var item in line)
        {
            if (item.ContentOrder < annotationOrder)
            {
                pageGlyphs++;
            }
            else if (OwnerOf(boxes, item.ContentOrder) is var owner and >= 0 && (owners.Count == 0 || owners[^1] != owner))
            {
                owners.Add(owner);
            }
        }

        if (owners.Count == 0 || pageGlyphs == 0)
        {
            return false;
        }

        owners.Sort();
        var unique = 1;
        for (var k = 1; k < owners.Count; k++)
        {
            if (owners[k] != owners[unique - 1])
            {
                owners[unique++] = owners[k];
            }
        }

        // shortcut: past the page budget a line keeps its glyphs interleaved; index the rectangles if real pages reach it.
        if ((long)pageGlyphs * unique > budget)
        {
            budget = 0;
            return false;
        }

        budget -= pageGlyphs * unique;
        foreach (var item in line)
        {
            ref readonly var g = ref all[item.Index];
            if (item.ContentOrder >= annotationOrder || g.IsWhitespace)
            {
                continue;
            }

            var middle = new PdfPoint((g.BaselineStart.X + g.BaselineEnd.X) / 2, (g.BaselineStart.Y + g.BaselineEnd.Y) / 2);
            for (var k = 0; k < unique; k++)
            {
                if (boxes[owners[k]].Box.Contains(middle))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>The index of the annotation that drew the glyph at drawing position <paramref name="order"/>; -1 if none.</summary>
    private static int OwnerOf(ReadOnlySpan<AnnotationBox> boxes, int order)
    {
        var (low, high) = (0, boxes.Length - 1);
        while (low <= high)
        {
            var mid = low + ((high - low) / 2);
            if (order < boxes[mid].FirstOrder)
            {
                high = mid - 1;
            }
            else if (order >= boxes[mid].EndOrder)
            {
                low = mid + 1;
            }
            else
            {
                return mid;
            }
        }

        return -1;
    }

    /// <summary>Moves the page glyphs before the annotation glyphs, each part in its order along the line.</summary>
    /// <returns>The number of page glyphs.</returns>
    private static int PartitionPageFirst(Span<Placed> line, int annotationOrder)
    {
        var copy = ArrayPool<Placed>.Shared.Rent(line.Length);
        try
        {
            line.CopyTo(copy);
            var next = 0;
            foreach (var item in copy.AsSpan(0, line.Length))
            {
                if (item.ContentOrder < annotationOrder)
                {
                    line[next++] = item;
                }
            }

            var pageCount = next;
            foreach (var item in copy.AsSpan(0, line.Length))
            {
                if (item.ContentOrder >= annotationOrder)
                {
                    line[next++] = item;
                }
            }

            return pageCount;
        }
        finally
        {
            ArrayPool<Placed>.Shared.Return(copy);
        }
    }
}
