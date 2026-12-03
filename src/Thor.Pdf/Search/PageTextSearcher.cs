// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Buffers;
using Thor.Pdf.Geometry;
using Thor.Pdf.Text;

namespace Thor.Pdf.Search;

/// <summary>Runs a query on the text of one page and maps each match back to glyphs and highlight areas.</summary>
internal static class PageTextSearcher
{
    /// <summary>U+2026, where the context is cut from the page text.</summary>
    private const char Ellipsis = (char)0x2026;

    public static IEnumerable<PdfSearchHit> Search(PdfPageText page, SearchQuery query)
    {
        if (page.Text.Length == 0)
        {
            yield break;
        }

        var normalized = query.Normalizer.Normalize(page);
        (int First, int Last)? previousGlyphs = null;
        foreach (var (start, length) in query.FindMatches(normalized.Text))
        {
            var sourceStart = normalized.SourceIndex[start];
            var sourceEnd = ExtendOverLowSurrogate(page.Text, normalized.SourceIndex[start + length - 1]);
            if (GlyphSpan(page, sourceStart, sourceEnd) is not { } span)
            {
                continue;
            }

            // Two matches inside one ligature glyph ("l" twice in "ll") would highlight the same area twice.
            if (span == previousGlyphs)
            {
                continue;
            }

            previousGlyphs = span;
            yield return CreateHit(page, sourceStart, sourceEnd, query.Options.ContextLength);
        }
    }

    /// <summary>The first and last glyphs of the characters from <paramref name="sourceStart"/> to <paramref name="sourceEnd"/>; null when they have none.</summary>
    private static (int First, int Last)? GlyphSpan(PdfPageText page, int sourceStart, int sourceEnd)
    {
        var first = -1;
        for (var i = sourceStart; i <= sourceEnd && first < 0; i++)
        {
            first = page.GlyphIndexAt(i);
        }

        if (first < 0)
        {
            return null;
        }

        var last = -1;
        for (var i = sourceEnd; last < 0; i--)
        {
            last = page.GlyphIndexAt(i);
        }

        return (first, last);
    }

    private static PdfSearchHit CreateHit(PdfPageText page, int sourceStart, int sourceEnd, int contextLength)
    {
        // A hit rarely spans more than two lines; the array grows with the lines, not with the characters of a long match.
        var areas = ArrayPool<LineArea>.Shared.Rent(4);
        try
        {
            var count = CollectAreas(page, sourceStart, sourceEnd, ref areas);
            var rectangles = new PdfRectangle[count];
            var quads = new PdfQuad[count];
            for (var i = 0; i < count; i++)
            {
                rectangles[i] = areas[i].Bounds;
                quads[i] = new PdfQuad(areas[i].First.BottomLeft, areas[i].Last.BottomRight, areas[i].Last.TopRight, areas[i].First.TopLeft);
            }

            var text = page.Text.Substring(sourceStart, sourceEnd - sourceStart + 1);
            return new PdfSearchHit(page.PageNumber, text, BuildContext(page.Text, sourceStart, sourceEnd, contextLength), sourceStart, rectangles, quads);
        }
        finally
        {
            ArrayPool<LineArea>.Shared.Return(areas);
        }
    }

    /// <summary>
    /// Groups the glyphs of a hit by line, lines in the order they first appear: for each line, the box enclosing its
    /// glyphs, united in reading order, and its first and last glyph. The glyph boxes are read from the page: a search
    /// creates no glyph objects.
    /// </summary>
    /// <returns>How many lines the hit covers.</returns>
    private static int CollectAreas(PdfPageText page, int sourceStart, int sourceEnd, ref LineArea[] areas)
    {
        var count = 0;
        var previous = -1;
        for (var i = sourceStart; i <= sourceEnd; i++)
        {
            var glyph = page.GlyphIndexAt(i);
            if (glyph < 0 || glyph == previous)
            {
                continue;
            }

            previous = glyph;
            var line = page.LineIndexOf(glyph);
            var quad = page.GlyphQuad(glyph);
            var area = FindLine(areas, count, line);
            if (area < 0)
            {
                if (count == areas.Length)
                {
                    areas = Grow(areas);
                }

                areas[count++] = new LineArea(line, quad.BoundingBox, quad, quad);
            }
            else
            {
                areas[area] = areas[area] with { Bounds = areas[area].Bounds.Union(quad.BoundingBox), Last = quad };
            }
        }

        return count;
    }

    /// <summary>The area of <paramref name="line"/> among the first <paramref name="count"/>; searched from the last, which almost always holds it.</summary>
    private static int FindLine(LineArea[] areas, int count, int line)
    {
        for (var i = count - 1; i >= 0; i--)
        {
            if (areas[i].Line == line)
            {
                return i;
            }
        }

        return -1;
    }

    private static LineArea[] Grow(LineArea[] areas)
    {
        var larger = ArrayPool<LineArea>.Shared.Rent(areas.Length * 2);
        areas.CopyTo(larger, 0);
        ArrayPool<LineArea>.Shared.Return(areas);
        return larger;
    }

    /// <summary>The source index of a character outside the BMP points at its high surrogate; include the low one too.</summary>
    private static int ExtendOverLowSurrogate(string text, int index) =>
        index + 1 < text.Length && char.IsHighSurrogate(text[index]) && char.IsLowSurrogate(text[index + 1]) ? index + 1 : index;

    /// <summary>
    /// The hit with up to <paramref name="contextLength"/> characters on each side, line breaks as spaces, trimmed, with an
    /// ellipsis where the page text goes on. Built in one string: trimming the slice before the line breaks become
    /// spaces gives the same ends, since a line break is whitespace too.
    /// </summary>
    private static string BuildContext(string text, int start, int end, int contextLength)
    {
        var from = Math.Max(0, start - contextLength);
        var to = Math.Min(text.Length, end + 1 + contextLength);
        if (from > 0 && char.IsLowSurrogate(text[from]))
        {
            from--;
        }

        if (to < text.Length && char.IsLowSurrogate(text[to]))
        {
            to++;
        }

        var before = from > 0;
        var after = to < text.Length;
        while (from < to && char.IsWhiteSpace(text[from]))
        {
            from++;
        }

        while (to > from && char.IsWhiteSpace(text[to - 1]))
        {
            to--;
        }

        return string.Create(to - from + (before ? 1 : 0) + (after ? 1 : 0), (text, from, to, before, after), static (context, state) =>
        {
            var (text, from, to, before, after) = state;
            var at = before ? 1 : 0;
            text.AsSpan(from, to - from).Replace(context[at..], '\n', ' ');
            if (before)
            {
                context[0] = Ellipsis;
            }

            if (after)
            {
                context[^1] = Ellipsis;
            }
        });
    }

    /// <summary>One line of a hit: its index on the page, the box enclosing its glyphs, and its first and last glyph.</summary>
    private readonly record struct LineArea(int Line, PdfRectangle Bounds, PdfQuad First, PdfQuad Last);
}
