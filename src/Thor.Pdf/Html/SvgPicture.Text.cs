// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Text;
using Thor.Pdf.Drawing;

namespace Thor.Pdf.Html;

/// <summary>
/// Text (SVG 2, 11): a <c>text</c> and the <c>tspan</c> and <c>a</c> in it, laid out on one line from its <c>x</c>,
/// <c>y</c>, <c>dx</c> and <c>dy</c>, in the fonts the page's text is drawn in (its <c>@font-face</c> rules, font
/// directories and standard fonts), with <c>font-family</c>, <c>font-size</c>, <c>font-weight</c>, <c>font-style</c>
/// and <c>text-anchor</c>; white space collapsed as CSS does. The glyphs are filled and stroked as shapes are, a
/// gradient fill through a clip to the glyphs (render mode 7).
/// </summary>
/// <remarks>
/// shortcut: only the first number of an x, y, dx or dy list counts, and rotate, textPath, textLength,
/// letter-spacing, baselines other than the alphabetic one, vertical and right-to-left text are left out; a missing
/// bold is not synthesized (a missing italic is slanted); upgrade when real drawings need them.
/// </remarks>
internal sealed partial class SvgPicture
{
    // The slant of a synthetic italic: a quarter of the height, about 14 degrees, as for the page's text.
    private const double ItalicSlant = 0.25;

    /// <summary>A piece of text in one font: its baseline starts at (X, Y), in user units, and runs Width.</summary>
    private sealed record SvgRun(string Text, PdfDrawingFont Font, double Size, double X, double Y, double Slant, double Width, SvgStyle Style);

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

            List<(string, PdfDrawingFont, double, double[])> shown =
                [.. runs.Skip(i).Take(j - i).Select(run => (run.Text, run.Font, run.Size, new[] { 1, 0, run.Slant, -1, run.X, run.Y }))];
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

    /// <summary>The box of the glyphs of <paramref name="text"/>, from their ascent to their descent; null when it shows none.</summary>
    private SvgBox? TextExtent(HtmlElement text, SvgStyle style, (double Width, double Height) viewport) => Extent(Lay(text, style, viewport));

    private static SvgBox? Extent(List<SvgRun> runs) => runs.Count == 0 ? null : new SvgBox(
        runs.Min(run => run.X),
        runs.Min(run => run.Y - (run.Font.Ascent * run.Size / 1000)),
        runs.Max(run => run.X + run.Width),
        runs.Max(run => run.Y - (run.Font.Descent * run.Size / 1000)));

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

    /// <summary>The first length of a list of them, in user units; null when there is none.</summary>
    private static double? First(string? value, double reference)
    {
        var first = value?.Split([' ', ',', '\t', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        var length = Length(first, reference, double.NaN);
        return double.IsFinite(length) && Math.Abs(length) <= MaxCoordinate ? length : null;
    }

    /// <summary>The text of a <c>text</c> element as it is walked: where the next glyph goes, and the chunk it ends.</summary>
    private sealed class SvgTextLayout(SvgPicture picture, (double Width, double Height) viewport, string anchor)
    {
        private double _x;
        private double _y;
        private double _chunkX;
        private int _chunkStart;
        private string _anchor = anchor;
        private bool _started;
        private bool _space;

        public List<SvgRun> Runs { get; } = [];

        public void Walk(HtmlElement element, SvgStyle style)
        {
            var (x, y) = (First(element.GetAttribute("x"), viewport.Width), First(element.GetAttribute("y"), viewport.Height));
            if (x is not null || y is not null)
            {
                // A new absolute position starts a new chunk, aligned as its first element says.
                EndChunk();
                (_x, _y, _space, _anchor) = (x ?? _x, y ?? _y, false, style.TextAnchor);
            }

            _x += First(element.GetAttribute("dx"), viewport.Width) ?? 0;
            _y += First(element.GetAttribute("dy"), viewport.Height) ?? 0;
            if (Runs.Count == _chunkStart)
            {
                _chunkX = _x;
            }

            foreach (var child in element.Children)
            {
                if (child is HtmlText node)
                {
                    Add(node.Text, style);
                }
                else if (child is HtmlElement { IsSvg: true, Name: "tspan" or "a" } span && picture._budget.Take(1))
                {
                    var declarations = Declarations(span);
                    if (declarations.GetValueOrDefault("display") != "none")
                    {
                        Walk(span, style.With(declarations));
                    }
                }
            }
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

            if (shown.Length == 0)
            {
                return;
            }

            var chain = picture._fonts!(style.FontFamily, style.FontWeight, style.FontStyle);
            foreach (var (piece, font, synthetic) in HtmlFonts.Split(shown.ToString(), chain))
            {
                var width = font.MeasureText(piece, style.FontSize);
                var slant = synthetic.HasFlag(TextSynthesis.Italic) ? ItalicSlant : 0;
                Runs.Add(new SvgRun(piece, font, style.FontSize, _x, _y, slant, width, style));
                _x += width;
            }
        }
    }
}
