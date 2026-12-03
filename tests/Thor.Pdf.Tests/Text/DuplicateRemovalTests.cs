// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Thor.Pdf.Geometry;
using Thor.Pdf.Text;

namespace Thor.Pdf.Tests.Text;

/// <summary>
/// The fake bold filter of <see cref="TextLayoutEngine"/> against a brute-force model of its rule: in drawing order, a
/// glyph is dropped when a glyph kept before it has the same text, starts and ends within the tolerance on both axes,
/// and runs in the same direction. Whitespace is always kept. The pages are random but seeded, with coordinates
/// gathered around the borders of the 8-point cells the filter indexes, on both sides of zero. Each glyph has its own
/// drawing order, so the glyphs kept are compared by that order.
/// </summary>
public sealed class DuplicateRemovalTests
{
    private static readonly string[] Texts = ["a", "a", "b", " "];
    private static readonly double[] FontSizes = [0.5, 1, 5, 10, 19.5, 20, 21, 39.5, 40, 50];
    private static readonly PdfPoint[] Directions = [new(1, 0), new(1, 0), new(0, 1), new(-1, 0), new(0.995, 0.0998)];
    private static readonly string[] FontNames = ["Test"];

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void Layout_KeepsExactlyTheGlyphsTheRuleKeeps(int seed)
    {
        var random = new Random(seed);
        for (var page = 0; page < 40; page++)
        {
            var glyphs = RandomPage(random, 300);
            var kept = TextLayoutEngine.Build(1, [.. glyphs], FontNames, []).Glyphs.Select(glyph => glyph.ContentOrder).ToHashSet();
            var expected = KeptByTheRule(glyphs).Select(glyph => glyph.ContentOrder).ToHashSet();
            Assert.True(expected.SetEquals(kept), $"seed {seed}, page {page}: {kept.Count} glyphs kept instead of {expected.Count}.");
        }
    }

    /// <summary>
    /// Pages drawn in reading order, the only ones on which the filter can be skipped (OPT-22): lines from top to
    /// bottom, glyphs from left to right, with steps a hair either side of the tolerance. A quarter of the pages keep
    /// every glyph on its line with steps of at least the tolerance, and most of them skip the filter; the others
    /// raise glyphs off their line or take shorter steps, so that some hold twins.
    /// </summary>
    [Theory]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(10)]
    public void Layout_KeepsExactlyTheGlyphsTheRuleKeeps_OnPagesDrawnInReadingOrder(int seed)
    {
        var random = new Random(seed);
        for (var page = 0; page < 40; page++)
        {
            var glyphs = PageInReadingOrder(random, 300, kind: page % 4);
            var kept = TextLayoutEngine.Build(1, [.. glyphs], FontNames, []).Glyphs.Select(glyph => glyph.ContentOrder).ToHashSet();
            var expected = KeptByTheRule(glyphs).Select(glyph => glyph.ContentOrder).ToHashSet();
            Assert.True(expected.SetEquals(kept), $"seed {seed}, page {page}: {kept.Count} glyphs kept instead of {expected.Count}.");
        }
    }

    /// <summary>
    /// A page drawn in reading order, three lines of "a" every 3 points at 10 points (tolerance 2), with one twin of
    /// each kind the shortcut must rule out: on the same line, on a line too close (of one glyph, so that only the test
    /// of a new line can see it), or raised towards the line above.
    /// </summary>
    [Theory]
    [InlineData("none")]
    [InlineData("same line")]
    [InlineData("close line")]
    [InlineData("raised")]
    public void Layout_FindsTheOneTwinOfAPageDrawnInReadingOrder(string twin)
    {
        var glyphs = new List<EmittedGlyph>();
        void Add(string text, double x, double y) => glyphs.Add(Glyph(text, new PdfPoint(x, y), 10, new PdfPoint(1, 0), glyphs.Count));
        double[] lines = [700, twin == "close line" ? 698.8 : 685, 670];
        foreach (var y in lines)
        {
            var lastX = twin == "close line" && y == lines[1] ? 0 : 30;
            for (var x = 0.0; x <= lastX; x += 3)
            {
                Add("a", x, twin == "raised" && y == lines[1] && x == 3 ? 699 : y);
                if (twin == "same line" && y == lines[0] && x == 6)
                {
                    Add("a", 7, y);
                }
            }
        }

        var kept = TextLayoutEngine.Build(1, [.. glyphs], FontNames, []).Glyphs.Select(glyph => glyph.ContentOrder).ToHashSet();
        var expected = KeptByTheRule(glyphs).Select(glyph => glyph.ContentOrder).ToHashSet();
        Assert.Equal(twin == "none" ? glyphs.Count : glyphs.Count - 1, expected.Count);
        Assert.True(expected.SetEquals(kept), $"{twin}: {kept.Count} glyphs kept instead of {expected.Count}.");
    }

    /// <summary>Beyond the range of <see cref="long"/>, cell numbers are clamped; twins must still be found.</summary>
    [Theory]
    [InlineData(1e300)]
    [InlineData(-1e300)]
    [InlineData(7.3786976294838206e19)]
    public void Layout_FindsTwinsAtHugeCoordinates(double coordinate)
    {
        var start = new PdfPoint(coordinate, coordinate);
        EmittedGlyph[] glyphs = [Glyph("a", start, 10, new PdfPoint(1, 0), 0), Glyph("a", start, 10, new PdfPoint(1, 0), 1)];
        Assert.Single(TextLayoutEngine.Build(1, glyphs, FontNames, []).Glyphs);
    }

    private static List<EmittedGlyph> KeptByTheRule(IReadOnlyList<EmittedGlyph> glyphs)
    {
        var kept = new List<EmittedGlyph>();
        foreach (var glyph in glyphs)
        {
            if (glyph.IsWhitespace || !kept.Exists(other => !other.IsWhitespace && IsTwin(glyph, other)))
            {
                kept.Add(glyph);
            }
        }

        return kept;
    }

    private static bool IsTwin(EmittedGlyph a, EmittedGlyph b)
    {
        var tolerance = Math.Min(0.2 * Math.Max(a.FontSize, 1), 8);
        return a.Text == b.Text
            && Math.Abs(a.BaselineStart.X - b.BaselineStart.X) < tolerance
            && Math.Abs(a.BaselineStart.Y - b.BaselineStart.Y) < tolerance
            && Math.Abs(a.BaselineEnd.X - b.BaselineEnd.X) < tolerance
            && Math.Abs(a.BaselineEnd.Y - b.BaselineEnd.Y) < tolerance
            && (a.Direction.X * b.Direction.X) + (a.Direction.Y * b.Direction.Y) > 0.99;
    }

    /// <summary>Half the glyphs copy an earlier one, moved by up to a little more than its tolerance.</summary>
    private static List<EmittedGlyph> RandomPage(Random random, int count)
    {
        var glyphs = new List<EmittedGlyph>(count);
        for (var i = 0; i < count; i++)
        {
            if (glyphs.Count > 0 && random.Next(2) == 0)
            {
                var model = glyphs[random.Next(glyphs.Count)];
                var reach = 1.2 * Math.Min(0.2 * Math.Max(model.FontSize, 1), 8);
                var shift = new PdfPoint(Offset(random, reach), Offset(random, reach));
                glyphs.Add(Glyph(model.Text, Move(model.BaselineStart, shift), model.FontSize, model.Direction, i));
            }
            else
            {
                var start = new PdfPoint(NearACellBorder(random), NearACellBorder(random));
                glyphs.Add(Glyph(Pick(random, Texts), start, Pick(random, FontSizes), Pick(random, Directions), i));
            }
        }

        return glyphs;
    }

    /// <summary>
    /// Glyphs from left to right in lines from top to bottom, with steps along and across the lines that are multiples
    /// of the tolerance of the glyph that takes them. By <paramref name="kind"/>: 0, steps of 1.2 to 3, lines from the
    /// margin; 1, steps a hair either side of 1, lines from near the margin; 2, as 0 with some glyphs raised a little
    /// off their line; 3, as 1 with some steps short or backwards, and some glyphs raised.
    /// </summary>
    private static List<EmittedGlyph> PageInReadingOrder(Random random, int count, int kind)
    {
        double[][] stepsByKind = [[1.2, 1.5, 2, 3], [1, 1.0000001, 0.9999999, 1.2], [1.2, 1.5, 2, 3], [0, 0.5, 1, 1.5, 2, -1]];
        var glyphs = new List<EmittedGlyph>(count);
        var (x, y, size) = (0.0, 700.0, Pick(random, FontSizes));
        for (var i = 0; i < count; i++)
        {
            var newLine = random.Next(12) == 0;
            size = newLine ? Pick(random, FontSizes) : size;
            var tolerance = Math.Min(0.2 * Math.Max(size, 1), 8);
            var step = tolerance * Pick(random, stepsByKind[kind]);
            (x, y) = newLine ? (kind % 2 == 0 ? 0 : Offset(random, tolerance), y - step) : (x + step, y);
            var rise = kind >= 2 && random.Next(8) == 0 ? Offset(random, tolerance) : 0;
            glyphs.Add(Glyph(Pick(random, Texts), new PdfPoint(x, y + rise), size, new PdfPoint(1, 0), i));
        }

        return glyphs;
    }

    /// <summary>A coordinate within 8.5 points of a multiple of 8, often on a tenth of a point, sometimes exactly on it.</summary>
    private static double NearACellBorder(Random random)
    {
        var border = 8.0 * random.Next(-4, 5);
        return random.Next(3) switch
        {
            0 => border,
            1 => border + (Math.Round(Offset(random, 85)) / 10),
            _ => border + Offset(random, 8.5),
        };
    }

    private static double Offset(Random random, double reach) => ((2 * random.NextDouble()) - 1) * reach;

    private static PdfPoint Move(PdfPoint point, PdfPoint shift) => new(point.X + shift.X, point.Y + shift.Y);

    private static T Pick<T>(Random random, T[] items) => items[random.Next(items.Length)];

    private static EmittedGlyph Glyph(string text, PdfPoint start, double fontSize, PdfPoint direction, int order)
    {
        var advance = new PdfPoint(direction.X * fontSize / 2, direction.Y * fontSize / 2);
        var up = new PdfPoint(-direction.Y * fontSize, direction.X * fontSize);
        var end = Move(start, advance);
        var quad = new PdfQuad(start, end, Move(end, up), Move(start, up));
        return new EmittedGlyph(text, quad, 0, fontSize, start, end, direction, fontSize / 4, order);
    }
}
