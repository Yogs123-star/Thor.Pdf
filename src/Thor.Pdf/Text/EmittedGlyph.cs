// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Buffers;
using Thor.Pdf.Geometry;

namespace Thor.Pdf.Text;

/// <summary>
/// A glyph as the interpreter emits it, before layout: what the page keeps, and what only the layout needs (the
/// baseline, the writing direction and the width of a space).
/// </summary>
/// <param name="Text">The Unicode text of the glyph.</param>
/// <param name="Quad">The glyph box from descent to ascent, in user space.</param>
/// <param name="FontIndex">Index of the font's base name in the font names of the page.</param>
/// <param name="FontSize">The font size as drawn on the page, in points.</param>
/// <param name="BaselineStart">Start of the baseline in user space, ignoring any text rise.</param>
/// <param name="BaselineEnd">End of the baseline in user space.</param>
/// <param name="Direction">Unit vector of the writing direction in user space.</param>
/// <param name="SpaceWidth">Width of a space in this font at this size, in user space.</param>
/// <param name="ContentOrder">Position of the glyph in the order the content stream drew it.</param>
internal readonly record struct EmittedGlyph(
    string Text,
    PdfQuad Quad,
    int FontIndex,
    double FontSize,
    PdfPoint BaselineStart,
    PdfPoint BaselineEnd,
    PdfPoint Direction,
    double SpaceWidth,
    int ContentOrder)
{
    /// <summary>
    /// True when the glyph is a space or another whitespace character. Worked out once, when the glyph is created,
    /// since the layout asks it up to three times per glyph; do not change <see cref="Text"/> with a <c>with</c> expression.
    /// </summary>
    public bool IsWhitespace { get; } = string.IsNullOrWhiteSpace(Text);

    /// <summary>Merges the run of glyphs from <paramref name="first"/> to <paramref name="last"/> into one, as <c>/ActualText</c> requires.</summary>
    public static EmittedGlyph Merge(in EmittedGlyph first, in EmittedGlyph last, string text) =>
        new(text, new PdfQuad(first.Quad.BottomLeft, last.Quad.BottomRight, last.Quad.TopRight, first.Quad.TopLeft), first.FontIndex, first.FontSize, first.BaselineStart, last.BaselineEnd, first.Direction, first.SpaceWidth, first.ContentOrder);
}

/// <summary>
/// The glyphs a page interpreter emits, in an array rented from the shared pool, so that reading a page allocates
/// nothing per glyph here. Dispose it to give the array back.
/// </summary>
internal sealed class GlyphBuffer : IDisposable
{
    private const int MinimumCapacity = 256;

    /// <summary>A larger guess is not reserved up front: 8,192 glyphs already take 1.2 MB.</summary>
    private const int MaximumReserve = 8192;

    private EmittedGlyph[] _items = [];

    public int Count { get; private set; }

    public ReadOnlySpan<EmittedGlyph> Items => _items.AsSpan(0, Count);

    public ref readonly EmittedGlyph this[int index] => ref Items[index];

    /// <summary>
    /// Rents room for about <paramref name="expected"/> glyphs before the first one comes, so that the buffer does not
    /// grow, and copy its glyphs, several times on each page. Ignored once the buffer holds an array.
    /// </summary>
    public void Reserve(int expected)
    {
        if (_items.Length == 0)
        {
            _items = ArrayPool<EmittedGlyph>.Shared.Rent(Math.Clamp(expected, MinimumCapacity, MaximumReserve));
        }
    }

    public void Add(in EmittedGlyph glyph)
    {
        if (Count == _items.Length)
        {
            Grow();
        }

        _items[Count++] = glyph;
    }

    /// <summary>Drops the glyphs from index <paramref name="count"/> on.</summary>
    public void Truncate(int count)
    {
        _items.AsSpan(count, Count - count).Clear();
        Count = count;
    }

    public void Dispose()
    {
        Release();
        _items = [];
        Count = 0;
    }

    private void Grow()
    {
        var larger = ArrayPool<EmittedGlyph>.Shared.Rent(Math.Max(MinimumCapacity, _items.Length * 2));
        _items.AsSpan(0, Count).CopyTo(larger);
        Release();
        _items = larger;
    }

    /// <summary>Gives the array back to the pool, after clearing the texts its glyphs refer to so that the pool does not keep them alive.</summary>
    private void Release()
    {
        if (_items.Length > 0)
        {
            _items.AsSpan(0, Count).Clear();
            ArrayPool<EmittedGlyph>.Shared.Return(_items);
        }
    }
}
