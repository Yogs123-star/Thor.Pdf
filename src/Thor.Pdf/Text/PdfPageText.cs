// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Thor.Pdf.Geometry;

namespace Thor.Pdf.Text;

/// <summary>One line of text in reading order, with its glyphs.</summary>
public sealed class PdfTextLine
{
    private readonly PageGlyphs _page;
    private readonly int _textLength;
    private readonly int _firstGlyph;
    private readonly int _glyphCount;
    private string? _text;
    private ReadOnlyArraySegment<PdfTextGlyph>? _glyphs;

    internal PdfTextLine(int startIndex, int textLength, PdfRectangle bounds, PageGlyphs page, int firstGlyph, int glyphCount)
    {
        StartIndex = startIndex;
        Bounds = bounds;
        _page = page;
        _textLength = textLength;
        _firstGlyph = firstGlyph;
        _glyphCount = glyphCount;
    }

    /// <summary>
    /// The text of the line, with spaces inserted between words. It is taken from <see cref="PdfPageText.Text"/> on
    /// first read, and later reads return the same string.
    /// </summary>
    public string Text =>
        Volatile.Read(ref _text) ?? PageGlyphs.Publish(ref _text, _page.Text.Substring(StartIndex, _textLength));

    /// <summary>
    /// The glyphs of the line, from the start of the line to its end. The first read of the glyphs of a page, here or
    /// through <see cref="PdfPageText.Glyphs"/>, creates the glyph objects of the whole page.
    /// </summary>
    public IReadOnlyList<PdfTextGlyph> Glyphs =>
        Volatile.Read(ref _glyphs) ?? PageGlyphs.Publish(ref _glyphs, new ReadOnlyArraySegment<PdfTextGlyph>(_page.Objects, _firstGlyph, _glyphCount));

    /// <summary>The box enclosing every glyph of the line, in user space.</summary>
    public PdfRectangle Bounds { get; }

    /// <summary>Index of the first character of the line in <see cref="PdfPageText.Text"/>.</summary>
    public int StartIndex { get; }
}

/// <summary>The text of a page in reading order, with the position of every character.</summary>
public sealed class PdfPageText
{
    private readonly PageGlyphs _glyphData;
    private readonly int[] _charToGlyph;
    private readonly int[] _glyphToLine;
    private ReadOnlyArraySegment<PdfTextGlyph>? _glyphs;

    internal PdfPageText(int pageNumber, string text, IReadOnlyList<PdfTextLine> lines, PageGlyphs glyphs, int[] charToGlyph, int[] glyphToLine, IReadOnlyList<string> warnings)
    {
        PageNumber = pageNumber;
        Text = text;
        Lines = lines;
        _glyphData = glyphs;
        _charToGlyph = charToGlyph;
        _glyphToLine = glyphToLine;
        Warnings = warnings;
    }

    /// <summary>The 1-based number of the page.</summary>
    public int PageNumber { get; }

    /// <summary>The page text. Lines are separated by '\n'.</summary>
    public string Text { get; }

    /// <summary>The lines of the page in reading order.</summary>
    public IReadOnlyList<PdfTextLine> Lines { get; }

    /// <summary>
    /// All glyphs in reading order. The page keeps its glyphs as plain values: the first read of this property, or of
    /// <see cref="PdfTextLine.Glyphs"/>, creates the glyph objects of the whole page, and later reads return the same
    /// collection and the same objects.
    /// </summary>
    public IReadOnlyList<PdfTextGlyph> Glyphs =>
        Volatile.Read(ref _glyphs) ?? PageGlyphs.Publish(ref _glyphs, new ReadOnlyArraySegment<PdfTextGlyph>(_glyphData.Objects, 0, _glyphData.Count));

    /// <summary>Problems met while reading the page, such as unreadable fonts. The text is still as complete as possible.</summary>
    public IReadOnlyList<string> Warnings { get; }

    /// <summary>Index in <see cref="Glyphs"/> of the glyph that produced character <paramref name="index"/> of <see cref="Text"/>, or -1 for inserted spaces and line breaks.</summary>
    internal int GlyphIndexAt(int index) => _charToGlyph[index];

    /// <summary>Index in <see cref="Lines"/> of the line holding glyph <paramref name="glyphIndex"/>.</summary>
    internal int LineIndexOf(int glyphIndex) => _glyphToLine[glyphIndex];

    /// <summary>The quadrilateral of glyph <paramref name="glyphIndex"/>, read without creating the glyph objects.</summary>
    internal PdfQuad GlyphQuad(int glyphIndex) => _glyphData[glyphIndex].Quad;
}
