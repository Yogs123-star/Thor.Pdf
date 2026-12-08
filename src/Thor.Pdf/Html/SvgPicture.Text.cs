// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Text;
using Thor.Pdf.Drawing;

namespace Thor.Pdf.Html;

/// <summary>
/// Text (SVG 2, 11): a <c>text</c> and the <c>tspan</c>, <c>a</c> and <c>textPath</c> in it, placed by the lists of
/// its <c>x</c>, <c>y</c>, <c>dx</c> and <c>dy</c>, one number for each character, in the fonts the page's text is
/// drawn in (its <c>@font-face</c> rules, font directories and standard fonts), with <c>font-family</c>,
/// <c>font-size</c>, <c>font-weight</c>, <c>font-style</c> and <c>text-anchor</c>; white space collapsed as CSS does.
/// A <c>textPath</c> sets each glyph on its path, from <c>startOffset</c>, turned along it. A bold or italic the font
/// lacks is imitated, as for the page's text. The glyphs are filled and stroked as shapes are, a gradient fill through
/// a clip to the glyphs (render mode 7).
/// </summary>
/// <remarks>
/// shortcut: rotate, textLength, lengthAdjust, letter-spacing, the path attribute and side of a textPath, baselines
/// other than the alphabetic one, vertical and right-to-left text are left out; a synthetic bold is the glyphs drawn
/// twice, a little apart, so that where they overlap a fill-opacity below 1 is darker; upgrade when real drawings need them.
/// </remarks>
internal sealed partial class SvgPicture
{
    // The slant of a synthetic italic: a quarter of the height, about 14 degrees, as for the page's text.
    private const double ItalicSlant = 0.25;

    // A curve of a textPath's path is followed through this many straight pieces.
    private const int CurvePieces = 16;

    /// <summary>
    /// A piece of text in one font: its baseline starts at (X, Y), in user units, and runs Width along Angle, in
    /// radians, turning clockwise as the drawing's y goes down.
    /// </summary>
    private sealed record SvgRun(string Text, PdfDrawingFont Font, double Size, double X, double Y, double Slant, double Width, SvgStyle Style, double Angle = 0);

    /// <summary>The x, y, dx and dy lists of an element of a text, and the number of the first character they place.</summary>
    private sealed record SvgPositions(double[] X, double[] Y, double[] Dx, double[] Dy, int Start);

    private void Text(PdfCanvas canvas, HtmlElement text, SvgMatrix matrix, SvgStyle style, (double Width, double Height) viewport)
    {
        var runs = Lay(text, style, viewport);
        if (Extent(runs) is not { } extent || !Drawable(matrix, [SvgSegment.Move(extent.Left, extent.Top), SvgSegment.Move(extent.Right, extent.Bottom)]))
        {
            return;
        }

        // The pieces of one style are painted together, in the order they are written.
        for (var i = 0; i < runs.Count;)
        {
            var j = i + 1;
            while (j < runs.Count && ReferenceEquals(runs[j].Style, runs[i].Style))
            {
                j++;
            }

            List<(string, PdfDrawingFont, double, double[])> shown = [.. runs.Skip(i).Take(j - i).Select(run => (run.Text, run.Font, run.Size, Placement(run)))];
            Paint(canvas, matrix, runs[i].Style, extent, viewport, fillable: true, (c, painting) => c.ShowText(
                painting switch
                {
                    SvgPainting.Fill => 0,
                    SvgPainting.Stroke => 1,
                    SvgPainting.FillAndStroke => 2,
                    _ => 7,
                },
                shown));
            i = j;
        }
    }

    // The text matrix of a run: the glyphs upright as the drawing's y goes down, slanted, then turned.
    private static double[] Placement(SvgRun run)
    {
        // Rounded, so that a quarter turn writes 0 rather than 6E-17 (and never -0).
        var (cos, sin) = (Math.Round(Math.Cos(run.Angle), 9) + 0.0, Math.Round(Math.Sin(run.Angle), 9) + 0.0);
        return [cos, sin, (run.Slant * cos) + sin, (run.Slant * sin) - cos, run.X, run.Y];
    }

    /// <summary>The box of the glyphs of <paramref name="text"/>, from their ascent to their descent; null when it shows none.</summary>
    private SvgBox? TextExtent(HtmlElement text, SvgStyle style, (double Width, double Height) viewport) => Extent(Lay(text, style, viewport));

    private static SvgBox? Extent(List<SvgRun> runs)
    {
        if (runs.Count == 0)
        {
            return null;
        }

        var (left, top, right, bottom) = (double.MaxValue, double.MaxValue, double.MinValue, double.MinValue);
        foreach (var run in runs)
        {
            var (cos, sin) = (Math.Cos(run.Angle), Math.Sin(run.Angle));
            var (ascent, descent) = (-run.Font.Ascent * run.Size / 1000, -run.Font.Descent * run.Size / 1000);
            foreach (var (u, v) in (ReadOnlySpan<(double, double)>)[(0, ascent), (run.Width, ascent), (0, descent), (run.Width, descent)])
            {
                var (x, y) = (run.X + (u * cos) - (v * sin), run.Y + (u * sin) + (v * cos));
                (left, top, right, bottom) = (Math.Min(left, x), Math.Min(top, y), Math.Max(right, x), Math.Max(bottom, y));
            }
        }

        return new SvgBox(left, top, right, bottom);
    }

    private List<SvgRun> Lay(HtmlElement text, SvgStyle style, (double Width, double Height) viewport)
    {
        var layout = new SvgTextLayout(this, viewport, style.TextAnchor);
        if (_fonts is not null)
        {
            layout.Walk(text, style);
            layout.EndChunk();
        }

        return layout.Runs;
    }

    /// <summary>A list of lengths, in user units; empty when there is none or one of them is not a length.</summary>
    private static double[] Lengths(string? value, double reference)
    {
        var items = value?.Split([' ', ',', '\t', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries) ?? [];
        var lengths = new double[items.Length];
        for (var i = 0; i < items.Length; i++)
        {
            lengths[i] = Length(items[i], reference, double.NaN);
            if (!double.IsFinite(lengths[i]) || Math.Abs(lengths[i]) > MaxCoordinate)
            {
                return [];
            }
        }

        return lengths;
    }

    /// <summary>
    /// The path a <c>textPath</c> names, as straight pieces in user units, each point with its distance from the start
    /// along the path; null when it names no shape or the shape has no length.
    /// </summary>
    private List<(double X, double Y, double Length)>? Guide(HtmlElement textPath, (double Width, double Height) viewport)
    {
        if ((textPath.GetAttribute("href") ?? textPath.GetAttribute("xlink:href")) is not ['#', .. var id] || _find(id) is not { IsSvg: true } shape
            || !Shapes.Contains(shape.Name) || !_budget.Take((shape.GetAttribute("d")?.Length ?? 0) + SvgBudget.Shape))
        {
            return null;
        }

        var at = Transform(shape.GetAttribute("transform")) ?? SvgMatrix.Identity;
        var points = new List<(double X, double Y, double Length)>();
        var (startX, startY, x, y, length) = (0.0, 0.0, 0.0, 0.0, 0.0);
        void To(double toX, double toY)
        {
            length += Math.Sqrt(((toX - x) * (toX - x)) + ((toY - y) * (toY - y)));
            (x, y) = (toX, toY);
            points.Add((x, y, length));
        }

        foreach (var s in Outline(shape, viewport).Select(s => Map(s, at)))
        {
            switch (s.Kind)
            {
                case SvgSegmentKind.Move:
                    (startX, startY, x, y) = (s.X3, s.Y3, s.X3, s.Y3);
                    points.Add((x, y, length)); // A move adds no length.
                    break;
                case SvgSegmentKind.Line:
                    To(s.X3, s.Y3);
                    break;
                case SvgSegmentKind.Curve:
                    var (x0, y0) = (x, y);
                    for (var k = 1; k <= CurvePieces; k++)
                    {
                        var t = (double)k / CurvePieces;
                        var (a, b, c, d) = ((1 - t) * (1 - t) * (1 - t), 3 * (1 - t) * (1 - t) * t, 3 * (1 - t) * t * t, t * t * t);
                        To((a * x0) + (b * s.X1) + (c * s.X2) + (d * s.X3), (a * y0) + (b * s.Y1) + (c * s.Y2) + (d * s.Y3));
                    }

                    break;
                default:
                    To(startX, startY);
                    break;
            }
        }

        return points.Count > 1 && length > 0 && double.IsFinite(length) ? points : null;
    }

    /// <summary>The point at <paramref name="distance"/> along <paramref name="path"/> and the angle of the path there; null off the path.</summary>
    private static (double X, double Y, double Angle)? On(List<(double X, double Y, double Length)> path, double distance)
    {
        if (!(distance >= 0 && distance <= path[^1].Length))
        {
            return null;
        }

        // The first point at or past the distance, on a piece of some length: a move has none.
        var (low, high) = (1, path.Count - 1);
        while (low < high)
        {
            var middle = (low + high) / 2;
            (low, high) = path[middle].Length < distance ? (middle + 1, high) : (low, middle);
        }

        var i = low;
        while (i < path.Count - 1 && path[i].Length == path[i - 1].Length)
        {
            i++;
        }

        while (i > 1 && path[i].Length == path[i - 1].Length)
        {
            i--;
        }

        var (from, to) = (path[i - 1], path[i]);
        var t = Math.Clamp((distance - from.Length) / (to.Length - from.Length), 0, 1);
        return (from.X + (t * (to.X - from.X)), from.Y + (t * (to.Y - from.Y)), Math.Atan2(to.Y - from.Y, to.X - from.X));
    }

    /// <summary>The text of a <c>text</c> element as it is walked: where the next glyph goes, and the chunk it ends.</summary>
    private sealed class SvgTextLayout(SvgPicture picture, (double Width, double Height) viewport, string anchor)
    {
        // The position lists of the elements being walked, the innermost last.
        private readonly List<SvgPositions> _positions = [];
        private double _x;
        private double _y;
        private double _chunkX;
        private int _chunkStart;
        private int _count;
        private string _anchor = anchor;
        private bool _started;
        private bool _space;

        public List<SvgRun> Runs { get; } = [];

        public void Walk(HtmlElement element, SvgStyle style)
        {
            // A space still to be shown ends the text before: the element's lists start after it.
            _positions.Add(new SvgPositions(
                Lengths(element.GetAttribute("x"), viewport.Width), Lengths(element.GetAttribute("y"), viewport.Height),
                Lengths(element.GetAttribute("dx"), viewport.Width), Lengths(element.GetAttribute("dy"), viewport.Height),
                _count + (_space ? 1 : 0)));
            foreach (var child in element.Children)
            {
                if (child is HtmlText node)
                {
                    Add(node.Text, style);
                }
                else if (child is HtmlElement { IsSvg: true, Name: "tspan" or "a" or "textpath" } span && picture._budget.Take(1))
                {
                    var declarations = Declarations(span);
                    if (declarations.GetValueOrDefault("display") == "none")
                    {
                        continue;
                    }

                    if (span.Name == "textpath")
                    {
                        OnPath(span, style.With(declarations));
                    }
                    else
                    {
                        Walk(span, style.With(declarations));
                    }
                }
            }

            _positions.RemoveAt(_positions.Count - 1);
        }

        /// <summary>Moves the glyphs since the chunk started as its text-anchor says.</summary>
        public void EndChunk()
        {
            var shift = _anchor switch
            {
                "middle" => -(_x - _chunkX) / 2,
                "end" => -(_x - _chunkX),
                _ => 0,
            };
            for (var i = _chunkStart; i < Runs.Count && shift != 0; i++)
            {
                Runs[i] = Runs[i] with { X = Runs[i].X + shift };
            }

            _chunkStart = Runs.Count;
            _chunkX = _x;
        }

        // The text of a textPath is laid out on a line, x the distance along the path and y the distance off it, then bent.
        private void OnPath(HtmlElement textPath, SvgStyle style)
        {
            if (picture.Guide(textPath, viewport) is not { } path)
            {
                return;
            }

            EndChunk();
            var start = Runs.Count;
            (_x, _y, _anchor) = (Length(textPath.GetAttribute("startoffset"), path[^1].Length, 0), 0, style.TextAnchor);
            _chunkX = _x;
            Walk(textPath, style);
            EndChunk();

            var bent = new List<SvgRun>();
            foreach (var run in Runs.Skip(start))
            {
                var along = run.X;
                for (var i = 0; i < run.Text.Length;)
                {
                    var n = char.IsHighSurrogate(run.Text[i]) && i + 1 < run.Text.Length ? 2 : 1;
                    var glyph = run.Text.Substring(i, n);
                    var width = run.Font.MeasureText(glyph, run.Size);

                    // A glyph is set where its middle falls, and left out when that is off the path.
                    if (On(path, along + (width / 2)) is { } at)
                    {
                        var (cos, sin) = (Math.Cos(at.Angle), Math.Sin(at.Angle));
                        bent.Add(run with
                        {
                            Text = glyph,
                            X = at.X - (width / 2 * cos) - (run.Y * sin),
                            Y = at.Y - (width / 2 * sin) + (run.Y * cos),
                            Width = width,
                            Angle = at.Angle,
                        });
                    }

                    along += width;
                    i += n;
                }
            }

            Runs.RemoveRange(start, Runs.Count - start);
            Runs.AddRange(bent);

            // The text after it goes on from the end of the last glyph.
            if (bent.Count > 0)
            {
                var last = bent[^1];
                (_x, _y) = (last.X + (last.Width * Math.Cos(last.Angle)), last.Y + (last.Width * Math.Sin(last.Angle)));
            }

            _chunkStart = Runs.Count;
            _chunkX = _x;
        }

        // White space collapses to one space, kept only between two other characters of the text.
        private void Add(string text, SvgStyle style)
        {
            if (!picture._budget.Take(text.Length + SvgBudget.Shape) || !(style.FontSize > 0))
            {
                return;
            }

            var shown = new StringBuilder();
            foreach (var c in text)
            {
                if (c is ' ' or '\t' or '\n' or '\r')
                {
                    _space = _started;
                    continue;
                }

                if (_space)
                {
                    shown.Append(' ');
                    _space = false;
                }

                shown.Append(c);
                _started = true;
            }

            // A character with a position of its own starts a new piece.
            var chain = picture._fonts!(style.FontFamily, style.FontWeight, style.FontStyle);
            var from = 0;
            for (var i = 0; i < shown.Length; i++)
            {
                if (i > 0 && char.IsLowSurrogate(shown[i]))
                {
                    continue;
                }

                if (At(_count++) is { } at)
                {
                    Place(shown.ToString(from, i - from), style, chain);
                    from = i;
                    Move(at, style);
                }
            }

            Place(shown.ToString(from, shown.Length - from), style, chain);
        }

        /// <summary>The position character <paramref name="n"/> takes, each list from the innermost element that has a number for it; null when none.</summary>
        private (double? X, double? Y, double Dx, double Dy)? At(int n)
        {
            static double? Item(double[] list, int k) => k >= 0 && k < list.Length ? list[k] : null;

            var (x, y, dx, dy) = ((double?)null, (double?)null, (double?)null, (double?)null);
            for (var i = _positions.Count - 1; i >= 0; i--)
            {
                var (positions, k) = (_positions[i], n - _positions[i].Start);
                (x, y, dx, dy) = (x ?? Item(positions.X, k), y ?? Item(positions.Y, k), dx ?? Item(positions.Dx, k), dy ?? Item(positions.Dy, k));
            }

            return x is null && y is null && dx is null && dy is null ? null : (x, y, dx ?? 0, dy ?? 0);
        }

        private void Move((double? X, double? Y, double Dx, double Dy) at, SvgStyle style)
        {
            if (at.X is not null || at.Y is not null)
            {
                // A new absolute position starts a new chunk, aligned as the element of its first character says.
                EndChunk();
                (_x, _y, _anchor) = (at.X ?? _x, at.Y ?? _y, style.TextAnchor);
            }

            _x += at.Dx;
            _y += at.Dy;
            if (Runs.Count == _chunkStart)
            {
                _chunkX = _x;
            }
        }

        private void Place(string text, SvgStyle style, IReadOnlyList<HtmlFont> chain)
        {
            if (text.Length == 0)
            {
                return;
            }

            foreach (var (piece, font, synthetic) in HtmlFonts.Split(text, chain))
            {
                var width = font.MeasureText(piece, style.FontSize);
                var slant = synthetic.HasFlag(TextSynthesis.Italic) ? ItalicSlant : 0;
                var run = new SvgRun(piece, font, style.FontSize, _x, _y, slant, width, style);
                Runs.Add(run);
                if (synthetic.HasFlag(TextSynthesis.Bold))
                {
                    // Drawn again a stroke's width further: thicker whether filled, stroked or clipped to, and read once.
                    Runs.Add(run with { X = _x + PdfCanvas.SyntheticBoldWidth(style.FontSize) });
                }

                _x += width;
            }
        }
    }
}
