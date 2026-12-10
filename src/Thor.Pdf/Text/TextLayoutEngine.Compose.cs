// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Buffers;
using Thor.Pdf.Geometry;

namespace Thor.Pdf.Text;

/// <summary>Writes the page text line by line, with the maps from characters to glyphs and from glyphs to lines.</summary>
internal static partial class TextLayoutEngine
{
    private const double WordGapRatio = 0.5;
    private const double MinimumWordGapRatio = 0.1;

    private static PdfPageText Compose(int pageNumber, ReadOnlySpan<EmittedGlyph> glyphs, ReadOnlySpan<Placed> placed, int characters, List<IndexRange> lineRanges, IReadOnlyList<string> fontNames, IReadOnlyList<string> warnings, GlyphRecordArena? arena)
    {
        // Each glyph adds its text, after at most one inserted space or line break. The duplicate filter counted the
        // characters of the glyphs kept.
        var capacity = characters + placed.Length;
        var chars = ArrayPool<char>.Shared.Rent(capacity);
        var charToGlyph = ArrayPool<int>.Shared.Rent(capacity);
        try
        {
            var writer = new PageTextWriter(chars, charToGlyph, new GlyphRecordBlocks(placed.Length, arena));
            var written = new WrittenLine[lineRanges.Count];
            for (var i = 0; i < written.Length; i++)
            {
                if (i > 0)
                {
                    writer.AppendSeparator('\n');
                }

                written[i] = WriteLine(writer, glyphs, placed.Slice(lineRanges[i].Start, lineRanges[i].Count), i);
            }

            var text = writer.TextFrom(0);
            var map = charToGlyph.AsSpan(0, writer.Length).ToArray();
            var pageGlyphs = new PageGlyphs(writer.Records, [.. fontNames], text, map);
            var lines = new PdfTextLine[written.Length];
            for (var i = 0; i < lines.Length; i++)
            {
                var line = written[i];
                lines[i] = new PdfTextLine(line.StartIndex, line.Length, line.Bounds, pageGlyphs, line.FirstGlyph, line.GlyphCount);
            }

            return new PdfPageText(pageNumber, text, new ReadOnlyArraySegment<PdfTextLine>(lines, 0, lines.Length), pageGlyphs, map, writer.GlyphToLine, warnings);
        }
        finally
        {
            ArrayPool<char>.Shared.Return(chars);
            ArrayPool<int>.Shared.Return(charToGlyph);
        }
    }

    private static WrittenLine WriteLine(PageTextWriter writer, ReadOnlySpan<EmittedGlyph> glyphs, ReadOnlySpan<Placed> line, int lineIndex)
    {
        var lineStart = writer.Length;
        var firstGlyph = writer.GlyphCount;
        var previous = -1;
        var previousEnd = 0.0;
        var bounds = default(PdfRectangle);
        List<LineToken>? tokens = null;
        foreach (var item in line)
        {
            if (DirectionOf(glyphs[item.Index].Text) == RightToLeft)
            {
                tokens = new List<LineToken>(line.Length + 8);
                break;
            }
        }

        foreach (var item in line)
        {
            ref readonly var glyph = ref glyphs[item.Index];
            var start = Along(in glyph, glyph.BaselineStart);
            if (previous >= 0 && IsWordGap(in glyphs[previous], in glyph, start - previousEnd))
            {
                if (tokens is null)
                {
                    writer.AppendSeparator(' ');
                }
                else
                {
                    tokens.Add(new LineToken(-1, Neutral));
                }
            }

            if (tokens is null)
            {
                writer.AppendGlyph(in glyph, lineIndex);
            }
            else
            {
                tokens.Add(new LineToken(item.Index, DirectionOf(glyph.Text)));
            }

            // United here, in reading order, rather than by reading the page's records again after the line.
            var box = glyph.Quad.BoundingBox;
            bounds = previous < 0 ? box : bounds.Union(box);
            var end = Along(in glyph, glyph.BaselineEnd);
            previousEnd = previous < 0 ? end : Math.Max(previousEnd, end);
            previous = item.Index;
        }

        if (tokens is not null)
        {
            ToLogicalOrder(tokens);
            foreach (var token in tokens)
            {
                if (token.Glyph < 0)
                {
                    writer.AppendSeparator(' ');
                }
                else
                {
                    writer.AppendGlyph(in glyphs[token.Glyph], lineIndex);
                }
            }
        }

        return new WrittenLine(lineStart, writer.Length - lineStart, firstGlyph, line.Length, bounds);
    }

    private static double Along(in EmittedGlyph glyph, PdfPoint point) => (glyph.Direction.X * point.X) + (glyph.Direction.Y * point.Y);

    private static bool IsWordGap(in EmittedGlyph previous, in EmittedGlyph next, double gap)
    {
        if (previous.IsWhitespace || next.IsWhitespace)
        {
            return false;
        }

        var space = Math.Min(previous.SpaceWidth, next.SpaceWidth);
        var size = Math.Min(previous.FontSize, next.FontSize);
        return gap > Math.Max(WordGapRatio * space, MinimumWordGapRatio * size);
    }

    /// <summary>A line as written: where its text lies in the page text, its glyphs and the box enclosing them.</summary>
    private readonly record struct WrittenLine(int StartIndex, int Length, int FirstGlyph, int GlyphCount, PdfRectangle Bounds);

    /// <summary>
    /// Appends text to rented buffers sized by <see cref="Compose"/>, and fills the arrays the page keeps: its glyphs
    /// in reading order, and the line of each glyph.
    /// </summary>
    private sealed class PageTextWriter(char[] chars, int[] charToGlyph, GlyphRecordBlocks records)
    {
        public int Length { get; private set; }

        public int GlyphCount { get; private set; }

        public GlyphRecordBlocks Records { get; } = records;

        public int[] GlyphToLine { get; } = new int[records.Count];

        /// <summary>Appends a space or a line break, which no glyph produced.</summary>
        public void AppendSeparator(char separator)
        {
            chars[Length] = separator;
            charToGlyph[Length] = -1;
            Length++;
        }

        public void AppendGlyph(in EmittedGlyph glyph, int line)
        {
            Records[GlyphCount] = new GlyphRecord(glyph.Quad, glyph.FontSize, glyph.FontIndex, glyph.ContentOrder);
            GlyphToLine[GlyphCount] = line;
            var text = glyph.Text;
            if (text.Length == 1)
            {
                // Most glyphs are one character: skip the span copies.
                chars[Length] = text[0];
                charToGlyph[Length] = GlyphCount;
            }
            else
            {
                text.CopyTo(chars.AsSpan(Length));
                charToGlyph.AsSpan(Length, text.Length).Fill(GlyphCount);
            }

            Length += text.Length;
            GlyphCount++;
        }

        public string TextFrom(int start) => new(chars, start, Length - start);
    }
}
