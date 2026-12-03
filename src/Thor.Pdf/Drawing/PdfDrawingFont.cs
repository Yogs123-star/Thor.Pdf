// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Thor.Pdf.Document;
using Thor.Pdf.Model;

namespace Thor.Pdf.Drawing;

/// <summary>
/// A font that text can be drawn and measured with: one of the 14 standard fonts (<see cref="PdfStandardFont"/>) or an
/// embedded TrueType or OpenType font (<see cref="PdfEmbeddedFont"/>).
/// </summary>
public abstract class PdfDrawingFont
{
    private protected PdfDrawingFont()
    {
    }

    /// <summary>The PostScript name.</summary>
    public abstract string Name { get; }

    /// <summary>How far the font rises above the baseline, in thousandths of the font size.</summary>
    public abstract double Ascent { get; }

    /// <summary>How far the font goes below the baseline, in thousandths of the font size: zero or negative.</summary>
    public abstract double Descent { get; }

    /// <summary>The advance width of <paramref name="text"/> drawn at <paramref name="size"/>, in the same units as the size.</summary>
    /// <param name="text">The text.</param>
    /// <param name="size">The font size.</param>
    /// <returns>The sum of the glyph advances, times the size, divided by 1000.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is null.</exception>
    /// <exception cref="ArgumentException">The font cannot show a character of <paramref name="text"/>.</exception>
    public abstract double MeasureText(string text, double size);

    /// <summary>
    /// Breaks <paramref name="text"/> into lines no wider than <paramref name="width"/>, as
    /// <see cref="PdfCanvas.DrawParagraph(string, PdfDrawingFont, double, double, double, double, PdfTextAlignment, double)"/> draws them. A line break (<c>\n</c>, <c>\r\n</c> or <c>\r</c>) always ends a
    /// line; otherwise lines break between words, which runs of spaces separate and which keep one space between them. A
    /// word wider than the width alone is broken between characters, never inside a surrogate pair or before a
    /// combining mark.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="size">The font size.</param>
    /// <param name="width">The widest a line may be, in the same units as the size.</param>
    /// <returns>The lines, without the spaces where they were broken: an empty line for each empty one of the text.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is null.</exception>
    /// <exception cref="ArgumentException">The font cannot show a character of <paramref name="text"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The size or the width is not finite and positive.</exception>
    public IReadOnlyList<string> BreakLines(string text, double size, double width) => TextLayout.BreakLines(this, text, size, width);

    /// <summary>
    /// The codes that show <paramref name="text"/>, in hexadecimal, and the font dictionary in <paramref name="document"/>,
    /// added on first use (and, for an embedded font, noting the glyphs as drawn).
    /// </summary>
    /// <exception cref="ArgumentException">The font cannot show a character of <paramref name="text"/>.</exception>
    internal abstract (string Codes, PdfReference Font) Show(string text, PdfDocument document);

    /// <summary>Whether the font shows the character <paramref name="codePoint"/> (a control character never).</summary>
    internal abstract bool CanShow(int codePoint);
}
