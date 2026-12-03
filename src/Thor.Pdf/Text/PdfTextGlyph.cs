// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Thor.Pdf.Geometry;

namespace Thor.Pdf.Text;

/// <summary>One character, or one ligature, drawn on a page, with where it was drawn.</summary>
/// <remarks>
/// A page keeps its glyphs as plain values, and a glyph object reads them from its page. The glyph objects of a page
/// are created the first time its glyphs are read, through <see cref="PdfPageText.Glyphs"/> or
/// <see cref="PdfTextLine.Glyphs"/>, and then kept with the page text.
/// </remarks>
public sealed class PdfTextGlyph
{
    private readonly PageGlyphs _page;
    private readonly int _index;

    internal PdfTextGlyph(PageGlyphs page, int index, string text)
    {
        _page = page;
        _index = index;
        Text = text;
    }

    /// <summary>The Unicode text of the glyph. A ligature such as "ﬁ" may hold more than one character.</summary>
    public string Text { get; }

    /// <summary>The glyph box from descent to ascent, in user space. It follows the text direction.</summary>
    public PdfQuad Quad => _page[_index].Quad;

    /// <summary>The axis-aligned box enclosing <see cref="Quad"/>.</summary>
    public PdfRectangle Bounds => Quad.BoundingBox;

    /// <summary>The font's base name, without its subset prefix.</summary>
    public string FontName => _page.FontNameOf(_index);

    /// <summary>The font size as drawn on the page, in points, after all transformations.</summary>
    public double FontSize => _page[_index].FontSize;

    /// <summary>True when the glyph is a space or another whitespace character.</summary>
    public bool IsWhitespace => string.IsNullOrWhiteSpace(Text);

    /// <summary>Position of the glyph in the order the content stream drew it.</summary>
    internal int ContentOrder => _page[_index].ContentOrder;
}
