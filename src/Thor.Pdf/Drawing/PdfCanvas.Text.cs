// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Text;
using Thor.Pdf.Writing;

namespace Thor.Pdf.Drawing;

public sealed partial class PdfCanvas
{
    /// <summary>
    /// Draws <paramref name="text"/> on one line in <paramref name="font"/>, its baseline starting at
    /// (<paramref name="x"/>, <paramref name="y"/>), painted with the fill colour (9.4). The font is added to the
    /// document the first time it is drawn there, and to the page's resources under a free name at once; an embedded
    /// font's subset is written when the document is saved. Empty text writes nothing. Use
    /// <see cref="PdfDrawingFont.MeasureText"/> for its width.
    /// </summary>
    /// <param name="text">The text, without line breaks: every character must be one the font shows.</param>
    /// <param name="font">The font.</param>
    /// <param name="size">The font size, in user space units.</param>
    /// <param name="x">Horizontal coordinate of the start of the baseline.</param>
    /// <param name="y">Vertical coordinate of the baseline.</param>
    /// <returns>This canvas.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> or <paramref name="font"/> is null.</exception>
    /// <exception cref="ArgumentException">The font cannot show a character of <paramref name="text"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The size or a coordinate is not finite.</exception>
    /// <exception cref="InvalidOperationException">A path is under way.</exception>
    /// <exception cref="ObjectDisposedException">The canvas was disposed.</exception>
    public PdfCanvas DrawText(string text, PdfDrawingFont font, double size, double x, double y)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(font);
        RequireNoPath();
        ReadOnlySpan<double> position = [Finite(x), Finite(y)];
        Finite(size);
        if (text.Length == 0)
        {
            return this;
        }

        var (codes, reference) = font.Show(text, _document);
        Write("BT");
        _content.Append(FontOperator(font, reference, size));
        Operator("Td", position);
        _content.Append(Shown(codes));
        Write("ET");
        return this;
    }

    /// <summary>
    /// Draws <paramref name="text"/> as a paragraph in a column <paramref name="width"/> wide whose left edge is
    /// <paramref name="x"/> and top <paramref name="top"/>, broken into lines as <see cref="PdfDrawingFont.BreakLines"/>
    /// breaks it, painted with the fill colour. Each line takes <paramref name="lineSpacing"/> times the size, the font's
    /// ascent and descent centred in it, as CSS line boxes do: the paragraph is that many times the size high per line
    /// (an empty text is one empty line), which is returned so that the next paragraph can start below it. Lines are not
    /// cut at the page's bottom. Everything is checked before anything is drawn.
    /// </summary>
    /// <param name="text">
    /// The text: line breaks start new paragraphs and runs of spaces are one; every other character, tabs included, must
    /// be one the font shows.
    /// </param>
    /// <param name="font">The font.</param>
    /// <param name="size">The font size, in user space units.</param>
    /// <param name="x">Horizontal coordinate of the left edge.</param>
    /// <param name="top">Vertical coordinate of the top of the first line.</param>
    /// <param name="width">Width of the column.</param>
    /// <param name="alignment">Where lines sit between the edges.</param>
    /// <param name="lineSpacing">Height of a line, in font sizes.</param>
    /// <returns>The height of the paragraph: the number of lines times <paramref name="lineSpacing"/> times the size.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> or <paramref name="font"/> is null.</exception>
    /// <exception cref="ArgumentException">The font cannot show a character of <paramref name="text"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// A coordinate is not finite, the size, width or line spacing is not finite and positive, the alignment is unknown,
    /// or a line would be placed out of range.
    /// </exception>
    /// <exception cref="InvalidOperationException">A path is under way.</exception>
    /// <exception cref="ObjectDisposedException">The canvas was disposed.</exception>
    public double DrawParagraph(
        string text, PdfDrawingFont font, double size, double x, double top, double width,
        PdfTextAlignment alignment = PdfTextAlignment.Left, double lineSpacing = 1.2)
    {
        ArgumentNullException.ThrowIfNull(font);
        RequireNoPath();
        CheckLayout(size, lineSpacing);
        if (!Enum.IsDefined(alignment))
        {
            throw new ArgumentOutOfRangeException(nameof(alignment), alignment, "Unknown alignment.");
        }

        return DrawLines(TextLayout.Break(font, text, size, width), font, size, x, top, width, alignment, lineSpacing);
    }

    /// <summary>Draws lines broken by <see cref="TextLayout.Break"/>, as <see cref="DrawParagraph(string, PdfDrawingFont, double, double, double, double, PdfTextAlignment, double)"/> does; their height.</summary>
    internal double DrawLines(
        List<(string Text, bool EndsParagraph)> lines, PdfDrawingFont font, double size, double x, double top, double width,
        PdfTextAlignment alignment, double lineSpacing)
    {
        var placed = Place(lines, font, size, x, top, width, alignment, lineSpacing);
        _content.Append(ParagraphContent(placed, font, size));
        return lines.Count * lineSpacing * size;
    }

    /// <summary>A line of a paragraph where it is drawn, and the room left in it to share between its spaces (zero for none).</summary>
    private readonly record struct PlacedLine(string Text, double Left, double Y, double Spread);

    /// <summary>Checks the size and line spacing of a paragraph or table.</summary>
    private static void CheckLayout(double size, double lineSpacing)
    {
        if (Finite(size) <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(size), size, "The size must be positive.");
        }

        if (!double.IsFinite(lineSpacing) || lineSpacing <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(lineSpacing), lineSpacing, "The line spacing must be finite and positive.");
        }
    }

    /// <summary>Where each non-empty line goes; every coordinate checked, so that writing them cannot fail halfway.</summary>
    private static List<PlacedLine> Place(
        List<(string Text, bool EndsParagraph)> lines, PdfDrawingFont font, double size, double x, double top, double width,
        PdfTextAlignment alignment, double lineSpacing)
    {
        Finite(x);
        Finite(top);
        var box = Finite(lineSpacing * size);
        var ascent = font.Ascent * size / 1000;
        var baseline = top - ((box - ascent + (font.Descent * size / 1000)) / 2) - ascent;
        var placed = new List<PlacedLine>(lines.Count);
        for (var i = 0; i < lines.Count; i++)
        {
            var (line, endsParagraph) = lines[i];
            if (line.Length == 0)
            {
                continue;
            }

            // A character wider than the column overflows to the right, whatever the alignment.
            var spare = Math.Max(0, width - font.MeasureText(line, size));
            var spread = alignment == PdfTextAlignment.Justify && !endsParagraph && spare > 1e-9 && line.Contains(' ') ? spare : 0;
            var left = alignment switch
            {
                PdfTextAlignment.Center => x + (spare / 2),
                PdfTextAlignment.Right => x + spare,
                _ => x,
            };
            placed.Add(new(line, Finite(left), Finite(baseline - (i * box)), spread));
        }

        return placed;
    }

    /// <summary>
    /// The operators drawing <paramref name="placed"/>: one text object, each line placed by its own text matrix, a
    /// justified line's spaces widened by TJ adjustments (9.4.3). The glyphs are noted as drawn here, once all is checked.
    /// </summary>
    private string ParagraphContent(List<PlacedLine> placed, PdfDrawingFont font, double size)
    {
        if (placed.Count == 0)
        {
            return string.Empty;
        }

        var shown = placed.Select(line => font.Show(line.Text, _document)).ToArray();
        var space = placed.Any(line => line.Spread > 0) ? font.Show(" ", _document).Codes : null;
        var content = new StringBuilder("BT\n").Append(FontOperator(font, shown[0].Font, size));
        for (var i = 0; i < placed.Count; i++)
        {
            var (_, left, y, spread) = placed[i];
            var codes = shown[i].Codes;
            content.Append("1 0 0 1 ").AppendNumber(left, Decimals).Append(' ').AppendNumber(y, Decimals).Append(" Tm\n");

            // Spaces counted by their codes, which TJ widens: another character drawn with the space glyph is widened too.
            var spaces = space is null || spread == 0 ? 0 : Codes(codes, space.Length).Count(code => code == space);
            content.Append(spaces == 0 ? Shown(codes) : $"[{Spread(codes, space!, spread / spaces * -1000 / size)}] TJ\n");
        }

        return content.Append("ET\n").ToString();
    }

    /// <summary>
    /// The text-showing operator of <paramref name="codes"/>: <c>Tj</c>, or <c>TJ</c> when they hold kerning
    /// adjustments (<c>&gt; n &lt;</c>).
    /// </summary>
    internal static string Shown(string codes) => codes.Contains('>', StringComparison.Ordinal) ? $"[<{codes}>] TJ\n" : $"<{codes}> Tj\n";

    /// <summary>
    /// The codes of hexadecimal <paramref name="codes"/>, each <paramref name="width"/> digits (one font's codes all have
    /// one width); the kerning adjustments between them left out.
    /// </summary>
    private static IEnumerable<string> Codes(string codes, int width)
    {
        foreach (var (hex, _) in Pieces(codes))
        {
            for (var i = 0; i + width <= hex.Length; i += width)
            {
                yield return hex.Substring(i, width);
            }
        }
    }

    /// <summary>The runs of hexadecimal codes of <paramref name="codes"/>, each with the kerning adjustment after it, if any.</summary>
    private static IEnumerable<(string Hex, string? Adjustment)> Pieces(string codes)
    {
        var parts = codes.Split('>', '<');
        for (var i = 0; i < parts.Length; i += 2)
        {
            yield return (parts[i], i + 1 < parts.Length ? parts[i + 1].Trim() : null);
        }
    }

    /// <summary>The TJ operands of <paramref name="codes"/> with <paramref name="adjustment"/> after each space's codes, their kerning kept.</summary>
    private string Spread(string codes, string space, double adjustment)
    {
        var operands = new StringBuilder("<");
        foreach (var (hex, kerning) in Pieces(codes))
        {
            for (var i = 0; i + space.Length <= hex.Length; i += space.Length)
            {
                var code = hex.Substring(i, space.Length);
                operands.Append(code);
                if (code == space)
                {
                    operands.Append("> ").AppendNumber(adjustment, Decimals).Append(" <");
                }
            }

            if (kerning is not null)
            {
                operands.Append("> ").Append(kerning).Append(" <");
            }
        }

        return operands.Append('>').ToString();
    }

    /// <summary>The Tf operator selecting <paramref name="font"/>, named in the page's resources on first use.</summary>
    private string FontOperator(PdfDrawingFont font, Model.PdfReference reference, double size)
    {
        if (!_names.TryGetValue(font, out var name))
        {
            name = AddResource("Font", "F", reference);
            _names[font] = name;
        }

        return $"/{name} {new StringBuilder().AppendNumber(size, Decimals)} Tf\n";
    }
}
