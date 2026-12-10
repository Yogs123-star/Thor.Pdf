// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Text;
using Thor.Pdf.Writing;

namespace Thor.Pdf.Drawing;

public sealed partial class PdfCanvas
{
    // Where the lines go and how thick they are, in font sizes: the underline of the 14 standard fonts' metrics.
    private const double UnderlinePosition = -0.1;
    private const double LineThickness = 0.05;
    private const double LineThroughPosition = 0.26;

    /// <summary>
    /// Draws <paramref name="runs"/> as one paragraph in a column <paramref name="width"/> wide whose left edge is
    /// <paramref name="x"/> and top <paramref name="top"/>, as <see cref="DrawParagraph(string, PdfDrawingFont, double, double, double, double, PdfTextAlignment, double)"/>
    /// draws one font's text: lines break between words, which may run from one run into the next. Each line is as
    /// high as the tallest line box on it, a run's line box being <paramref name="lineSpacing"/> times its size, its
    /// ascent and descent centred in it, and the baselines lined up, as in CSS. Everything is checked before anything is
    /// drawn.
    /// </summary>
    /// <param name="runs">The runs, in order: at least one.</param>
    /// <param name="x">Horizontal coordinate of the left edge.</param>
    /// <param name="top">Vertical coordinate of the top of the first line.</param>
    /// <param name="width">Width of the column.</param>
    /// <param name="alignment">Where lines sit between the edges.</param>
    /// <param name="lineSpacing">Height of a run's line box, in its font sizes.</param>
    /// <returns>The height of the paragraph, the sum of its lines' heights.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="runs"/>, a run, or its text or font is null.</exception>
    /// <exception cref="ArgumentException">There is no run, or a font cannot show a character of its run.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// A coordinate is not finite, a size, the width or the line spacing is not finite and positive, the alignment is
    /// unknown, or a line would be placed out of range.
    /// </exception>
    /// <exception cref="InvalidOperationException">A path is under way, or a colour is not allowed in the document's conformance.</exception>
    /// <exception cref="ObjectDisposedException">The canvas was disposed.</exception>
    public double DrawParagraph(
        IReadOnlyList<PdfTextRun> runs, double x, double top, double width,
        PdfTextAlignment alignment = PdfTextAlignment.Left, double lineSpacing = 1.2)
    {
        ArgumentNullException.ThrowIfNull(runs);
        RequireNoPath();
        if (runs.Count == 0)
        {
            throw new ArgumentException("A paragraph needs at least one run.", nameof(runs));
        }

        if (!Enum.IsDefined(alignment))
        {
            throw new ArgumentOutOfRangeException(nameof(alignment), alignment, "Unknown alignment.");
        }

        if (!double.IsFinite(width) || width <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), width, "The width must be finite and positive.");
        }

        var textRuns = new List<TextRun>(runs.Count);
        foreach (var run in runs)
        {
            ArgumentNullException.ThrowIfNull(run, nameof(runs));
            ArgumentNullException.ThrowIfNull(run.Text, nameof(runs));
            ArgumentNullException.ThrowIfNull(run.Font, nameof(runs));
            CheckLayout(run.Size, lineSpacing);
            var text = run.Text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
            var lines = (run.Underline ? TextLines.Underline : 0) | (run.Strikethrough ? TextLines.LineThrough : 0);
            textRuns.Add(new(text, run.Font, run.Size, Finite(lineSpacing * run.Size), run.Color, lines, LetterSpacing: Finite(run.LetterSpacing, nameof(runs))));
        }

        var broken = RichTextLayout.Break(textRuns, width);
        var placed = new List<(TextLine Line, double Top)>(broken.Count);
        var y = Finite(top);
        foreach (var line in broken)
        {
            placed.Add((line, y));
            y -= line.Height;
        }

        DrawTextLines(textRuns, placed, x, width, alignment);
        return top - y;
    }

    /// <summary>
    /// Draws lines that <see cref="RichTextLayout.Break"/> made, each with the top of its line box: backgrounds, then
    /// text and its lines. Every coordinate is checked before anything is written.
    /// </summary>
    /// <param name="runs">The runs the lines were broken from.</param>
    /// <param name="lines">The lines, each with the vertical coordinate of its top.</param>
    /// <param name="x">Horizontal coordinate of the left edge.</param>
    /// <param name="width">Width of the column.</param>
    /// <param name="alignment">Where lines sit between the edges.</param>
    /// <param name="indent">How far right the first of <paramref name="lines"/> starts: the paragraph's text indent, when it is its first line.</param>
    /// <returns>Where each group of consecutive segments of one run was drawn: its run, left and right edges, and baseline.</returns>
    internal List<(int Run, double Left, double Right, double Baseline)> DrawTextLines(
        IReadOnlyList<TextRun> runs, IReadOnlyList<(TextLine Line, double Top)> lines, double x, double width,
        PdfTextAlignment alignment, double indent = 0)
    {
        RequireNoPath();
        Finite(x);
        var groups = new List<Group>();
        for (var i = 0; i < lines.Count; i++)
        {
            var (line, top) = lines[i];
            var lineIndent = i == 0 ? indent : 0;
            GroupLine(line, x + lineIndent, Finite(top), width - lineIndent, alignment, groups);
        }

        // Only the runs drawn here: a paragraph's lines may be drawn one call each.
        foreach (var run in groups.Select(group => runs[group.Run]))
        {
            foreach (var color in new[] { run.Color, run.Background })
            {
                if (color is { } given)
                {
                    _document.RequireColor(given.Space, nameof(runs));
                }
            }
        }

        foreach (var group in groups.Where(group => runs[group.Run].Background is not null))
        {
            var run = runs[group.Run];
            var background = run.Background!.Value;
            SaveState().SetFillColor(background);
            if (background.Transparency > 0)
            {
                SetFillOpacity(1 - background.Transparency);
            }

            Rectangle(group.Left, group.Baseline - run.Descent, group.Right - group.Left, run.Ascent + run.Descent).Fill()
                .RestoreState();
        }

        foreach (var group in groups)
        {
            DrawGroup(runs[group.Run], group);
        }

        return [.. groups.Select(group => (group.Run, group.Left, group.Right, group.Baseline))];
    }

    /// <summary>Consecutive segments of a line in one run, where they are drawn: each segment's left edge, and the baseline.</summary>
    private sealed record Group(int Run, List<TextSegment> Segments, List<double> Lefts, double Baseline, bool Justified)
    {
        public double Left => Lefts[0];

        public double Right => Lefts[^1] + Segments[^1].Width;
    }

    /// <summary>Adds the groups of <paramref name="line"/>, placed and aligned, to <paramref name="groups"/>.</summary>
    private static void GroupLine(TextLine line, double x, double top, double width, PdfTextAlignment alignment, List<Group> groups)
    {
        // A segment wider than the column overflows to the right, whatever the alignment.
        var spare = Math.Max(0, width - line.Width);
        var spaces = line.Segments.Count(segment => segment.IsSpace);
        var justified = alignment == PdfTextAlignment.Justify && !line.EndsParagraph && spaces > 0 && spare > 1e-9;
        var extra = justified ? spare / spaces : 0;
        var left = x + alignment switch
        {
            PdfTextAlignment.Center => spare / 2,
            PdfTextAlignment.Right => spare,
            _ => 0,
        };
        var baseline = Finite(top - line.Above);
        Group? group = null;
        foreach (var segment in line.Segments)
        {
            if (group is null || group.Run != segment.Run)
            {
                group = new(segment.Run, [], [], baseline, justified);
                groups.Add(group);
            }

            group.Segments.Add(segment);
            group.Lefts.Add(Finite(left));
            left += segment.Width + (segment.IsSpace ? extra : 0);
        }
    }

    /// <summary>
    /// Draws a group's text in its own text object, one string when the line is not justified, else each word placed
    /// by its own text matrix, then its lines; a colour is set inside a saved state, so that the next group finds the
    /// canvas's own.
    /// </summary>
    private void DrawGroup(TextRun run, Group group)
    {
        if (run.IsObject)
        {
            for (var i = 0; i < group.Segments.Count; i++)
            {
                if (group.Segments[i].IsSpace)
                {
                    continue;
                }

                if (run.Image is { } image)
                {
                    DrawImage(image, group.Lefts[i], group.Baseline, run.ImageWidth, run.LineHeight);
                }
                else
                {
                    run.Picture!.Draw(this, group.Lefts[i], group.Baseline, run.ImageWidth, run.LineHeight);
                }
            }

            return;
        }

        List<(string Text, double Left)> shown = group.Justified
            ? [.. group.Segments.Select((segment, i) => (segment.Text, group.Lefts[i], segment.IsSpace)).Where(item => !item.IsSpace).Select(item => (item.Text, item.Item2))]
            : [(string.Concat(group.Segments.Select(segment => segment.Text)), group.Left)];
        var (bold, italic) = (run.Synthetic.HasFlag(TextSynthesis.Bold), run.Synthetic.HasFlag(TextSynthesis.Italic));
        var saved = run.Color is not null || bold;
        if (saved)
        {
            SaveState();
        }

        if (run.Color is { } color)
        {
            SetFillColor(color);
            if (bold)
            {
                SetStrokeColor(color);
            }

            if (color.Transparency > 0)
            {
                // A colour with alpha (CSS): its text, decorations and synthetic bold paint through it.
                SetFillOpacity(1 - color.Transparency).SetStrokeOpacity(1 - color.Transparency);
            }
        }

        if (bold)
        {
            SetLineWidth(SyntheticBoldWidth(run.Size)).SetLineJoin(PdfLineJoin.Round);
        }

        if (shown.Count > 0)
        {
            var codes = shown.Select(item => run.Font.Show(item.Text, _document)).ToList();
            var content = new StringBuilder("BT\n").Append(FontOperator(run.Font, codes[0].Font, run.Size)).Append(bold ? "2 Tr\n" : string.Empty);
            if (run.LetterSpacing != 0)
            {
                content.AppendNumber(run.LetterSpacing, Decimals).Append(" Tc\n");
            }

            // Upright glyphs of a vertical line, which is drawn turned a quarter clockwise: turned back, their vertical
            // origins on the middle of the line's ascent and descent, each advancing along the line. A synthetic italic
            // slants by a quarter of the height, about 14 degrees, as Chrome and Edge do.
            var (matrix, y) = run.Font is PdfVerticalFont ? ("0 1 -1 0 ", group.Baseline + ((run.Ascent - run.Descent) / 2))
                : (italic ? "1 0 0.25 1 " : "1 0 0 1 ", group.Baseline);
            for (var i = 0; i < shown.Count; i++)
            {
                content.Append(matrix).AppendNumber(shown[i].Left, Decimals).Append(' ').AppendNumber(y, Decimals).Append(" Tm\n")
                    .Append('<').Append(codes[i].Codes).Append("> Tj\n");
            }

            // The text state outlives the text object: the canvas's other text expects no spacing.
            _content.Append(content.Append(run.LetterSpacing != 0 ? "0 Tc\nET\n" : "ET\n"));
        }

        foreach (var (flag, position) in (ReadOnlySpan<(TextLines, double)>)[
            (TextLines.Underline, UnderlinePosition * run.Size),
            (TextLines.LineThrough, LineThroughPosition * run.Size),
            (TextLines.Overline, run.Ascent - (LineThickness * run.Size))])
        {
            if (run.Lines.HasFlag(flag))
            {
                Rectangle(group.Left, group.Baseline + position, group.Right - group.Left, LineThickness * run.Size).Fill();
            }
        }

        if (saved)
        {
            RestoreState();
        }
    }

    // The outline Chrome and Edge (Skia) add to a font that has no bold: 1/24 of the size up to 9 points, 1/32 from 36, on a line in between.
    internal static double SyntheticBoldWidth(double size) => size * ((1.0 / 24) + ((Math.Clamp(size, 9, 36) - 9) / 27 * ((1.0 / 32) - (1.0 / 24))));
}
