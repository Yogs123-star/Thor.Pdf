// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

namespace Thor.Pdf.Drawing;

/// <summary>
/// An embedded font in vertical writing (ISO 32000-1, 9.7.4.3): the same glyphs, shown through an <c>Identity-V</c>
/// Type 0 font that shares the horizontal one's CIDFont, which carries <c>/W2</c> from the font's <c>vmtx</c>. Text
/// measures by vertical advances; ascent and descent stay the horizontal ones, which line boxes are built from.
/// </summary>
internal sealed class PdfVerticalFont(PdfEmbeddedFont font) : PdfDrawingFont
{
    /// <summary>The font it draws upright.</summary>
    public PdfEmbeddedFont Font { get; } = font;

    /// <inheritdoc/>
    public override string Name => Font.Name;

    /// <inheritdoc/>
    public override double Ascent => Font.Ascent;

    /// <inheritdoc/>
    public override double Descent => Font.Descent;

    /// <inheritdoc/>
    public override double MeasureText(string text, double size)
    {
        ArgumentNullException.ThrowIfNull(text);
        var units = 0.0;
        for (var i = 0; i < text.Length;)
        {
            i += Font.NextGlyph(text, i, out var glyph);
            units += Font.Height(glyph);
        }

        return units * size / 1000;
    }

    internal override (string Codes, Model.PdfReference Font) Show(string text, Document.PdfDocument document) =>
        (Font.Show(text, document).Codes, document.EmbeddedFontObject(Font, text, vertical: true));

    internal override bool CanShow(int codePoint) => Font.CanShow(codePoint);
}
