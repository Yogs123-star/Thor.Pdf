// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Text;
using Thor.Pdf.Drawing;

namespace Thor.Pdf.Html;

/// <summary>
/// Vertical writing (CSS Writing Modes 3): a box whose <c>writing-mode</c> is vertical, in horizontal lines, is an
/// orthogonal flow. Its content is laid out on its own column, as wide as the box is high, then drawn turned: a quarter
/// clockwise for <c>vertical-rl</c> and <c>sideways-rl</c>, its lines going from right to left; for <c>vertical-lr</c>
/// each line turned the same way but placed from left to right; a quarter anticlockwise for <c>sideways-lr</c>. Its
/// height is the one it is given, else its content's widest line, at most a page's; its width, when auto, is how far its
/// lines reach. Characters that stand upright in vertical text (CJK, kana, Hangul, full-width forms), or all of them
/// under <c>text-orientation: upright</c>, are drawn with the font's vertical form (<see cref="PdfVerticalFont"/>).
/// </summary>
/// <remarks>
/// shortcut: a vertical box is not broken across pages, and the links, anchors and headings inside it are left out; a
/// horizontal box inside a vertical one is laid out in its lines; its own borders and padding stay physical, but in
/// <c>vertical-lr</c> those of the boxes inside it are mirrored across the lines; no vertical glyph forms (<c>vert</c>)
/// are applied, so upright punctuation keeps its horizontal place in its cell; upgrade when real documents need them.
/// </remarks>
internal sealed partial class HtmlLayout
{
    // A vertical flow's column never breaks into pages.
    private const double UnboundedColumn = 1e12;

    private readonly bool _vertical;
    private readonly List<Flow> _flows = [];

    /// <summary>A vertical box's content: its layout, the left and top of its content box, its width, its height and its writing mode.</summary>
    private sealed record Flow(HtmlLayout Content, double Left, double Top, double Width, double Height, string Mode);

    /// <summary>A layout of the content of a vertical box of <paramref name="parent"/>, on one unbroken column.</summary>
    private HtmlLayout(HtmlLayout parent)
    {
        (_document, _styles, _fonts, _resources, _rgbOnly) = (parent._document, parent._styles, parent._fonts, parent._resources, parent._rgbOnly);
        (_pageWidth, _pageHeight, _contentHeight) = (parent._pageWidth, 0, UnboundedColumn);
        _margin = new CssSides<double>(0, 0, 0, 0);
        _canvasColorSource = parent._canvasColorSource;

        // The document's limits and images are shared.
        (_images, _svgBudget, _svgIds, _pixels) = (parent._images, parent._svgBudget, parent._svgIds, parent._pixels);
        _vertical = true;
    }

    /// <summary>The lowest point of everything laid out on the column.</summary>
    private double ColumnEnd() =>
        Math.Max(_y, Math.Max(_boxes.Count > 0 ? _boxes.Max(box => box.Bottom) : 0, _texts.Count > 0 ? _texts.Max(text => text.Top + text.Line.Height) : 0));

    /// <summary>
    /// Lays out the content of the vertical box <paramref name="element"/>, whose borders and padding take
    /// <paramref name="vertical"/> of its height: the layout, and the height of its content box.
    /// </summary>
    private (HtmlLayout Content, double Length) LayoutFlow(HtmlElement element, CssComputedStyle style, TextLines lines, string? link, double vertical)
    {
        var content = new HtmlLayout(this);
        double length;
        if (style.Height.Unit == CssUnit.Point)
        {
            length = style.Height.Value;
        }
        else
        {
            // Fit-content (CSS Writing Modes 3, 7.3), the page's height being the space there is.
            var (_, max) = content.Measure(element, style);
            length = Math.Min(max, _contentHeight - vertical);
        }

        length = Math.Max(1, length);
        content.LayoutChildren(element, style, 0, length, lines, link);
        content.PlacePending(content._y, 0);
        _pixels = content._pixels;
        return (content, length);
    }

    /// <summary>Draws a vertical box's content, turned into its content box.</summary>
    private void DrawFlow(PdfCanvas canvas, int page, Flow flow)
    {
        var content = flow.Content;
        var top = PdfY(page, flow.Top);

        // The column's x runs along the lines, its y (down from 0) across them: turned and moved into the box, the
        // band of the column from t to t + height being placed where the mode puts it.
        void Turned(double t, double height, Action draw)
        {
            var (a, b, c, d, e, f) = flow.Mode switch
            {
                "sideways-lr" => (0, 1, -1, 0, flow.Left, top - flow.Height),
                "vertical-lr" => (0, -1, 1, 0, flow.Left + (2 * t) + height, top),
                _ => (0, -1, 1, 0, flow.Left + flow.Width, top),
            };
            canvas.SaveState().Transform(a, b, c, d, e, f);
            draw();
            canvas.RestoreState();
        }

        foreach (var box in content._boxes)
        {
            Turned(box.Top!.Value, box.Bottom - box.Top.Value, () => content.DrawBox(canvas, 0, box));
        }

        foreach (var marker in content._markers)
        {
            Turned(marker.Top, marker.Size, () => content.DrawMarker(canvas, 0, marker));
        }

        foreach (var text in content._texts)
        {
            Turned(text.Top, text.Line.Height, () =>
                canvas.DrawTextLines(text.Runs, [(text.Line, content.PdfY(0, text.Top))], text.X, text.Width, text.Alignment, text.Indent));
        }
    }

    /// <summary>
    /// A run of a vertical line cut where its characters change between upright, drawn with its font's vertical form,
    /// and sideways; whole when its font has no vertical form or <paramref name="style"/> sets every character sideways.
    /// </summary>
    private static IEnumerable<TextRun> Upright(TextRun run, CssComputedStyle style)
    {
        if (run.Font is not PdfEmbeddedFont font || style.WritingMode is "sideways-rl" or "sideways-lr" || style.TextOrientation == "sideways")
        {
            yield return run;
            yield break;
        }

        var all = style.TextOrientation == "upright";
        var piece = new StringBuilder();
        bool? upright = null;
        foreach (var rune in run.Text.EnumerateRunes())
        {
            var stands = all ? rune.Value != ' ' : StandsUpright(rune.Value);
            if (upright is { } current && current != stands && piece.Length > 0)
            {
                yield return run with { Text = piece.ToString(), Font = current ? font.Vertical : font };
                piece.Clear();
            }

            upright = stands;
            piece.Append(rune.ToString());
        }

        if (piece.Length > 0)
        {
            yield return run with { Text = piece.ToString(), Font = upright == true ? font.Vertical : font };
        }
    }

    /// <summary>
    /// Whether a character stands upright in <c>text-orientation: mixed</c>: about those Unicode's Vertical_Orientation
    /// (UAX 50) gives U or Tu; those it gives Tr (brackets, dashes, the long vowel mark), lacking vertical forms, turn.
    /// </summary>
    internal static bool StandsUpright(int c) => c switch
    {
        >= 0x3008 and <= 0x3011 or >= 0x3014 and <= 0x301F or 0x3030 or 0x30A0 or 0x30FC => false,
        0xFF08 or 0xFF09 or 0xFF0D or 0xFF1A or 0xFF1B or 0xFF3B or 0xFF3D or 0xFF3F or >= 0xFF5B and <= 0xFF60 or 0xFFE3 => false,
        >= 0x1100 and <= 0x11FF => true, // Hangul Jamo
        >= 0x2E80 and <= 0xA4CF => true, // CJK radicals to Yi, kana and CJK ideographs among them
        >= 0xA960 and <= 0xA97F or >= 0xAC00 and <= 0xD7FF => true, // Hangul
        >= 0xF900 and <= 0xFAFF or >= 0xFE10 and <= 0xFE1F or >= 0xFE30 and <= 0xFE4F => true, // compatibility ideographs and forms
        >= 0xFF01 and <= 0xFF60 or >= 0xFFE0 and <= 0xFFE7 => true, // full-width forms
        >= 0x1F200 and <= 0x1F2FF or >= 0x20000 and <= 0x3FFFF => true, // enclosed ideographs, CJK extensions
        _ => false,
    };
}
