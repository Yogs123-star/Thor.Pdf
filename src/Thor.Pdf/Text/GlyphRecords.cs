// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Thor.Pdf.Geometry;

namespace Thor.Pdf.Text;

/// <summary>
/// What a page keeps of one glyph, in 80 bytes. It holds no reference, so that the GC has nothing to trace in the
/// glyphs of the pages a document keeps. Where the text of the glyph lies in the page text is not kept: the map from
/// characters to glyphs gives it, in the one pass that creates the glyph objects.
/// </summary>
/// <param name="Quad">The glyph box from descent to ascent, in user space.</param>
/// <param name="FontSize">The font size as drawn on the page, in points.</param>
/// <param name="FontIndex">Index of the font's base name in the font names of the page.</param>
/// <param name="ContentOrder">Position of the glyph in the order the content stream drew it.</param>
internal readonly record struct GlyphRecord(PdfQuad Quad, double FontSize, int FontIndex, int ContentOrder);

/// <summary>
/// The glyph records of a page: in blocks for a page read without the cache, in a slice of a shared array for a page
/// the cache keeps.
/// </summary>
/// <remarks>
/// <para>
/// A page read without the cache usually dies young. Its records go in blocks of 512 (40,960 bytes), under the 85,000
/// bytes of the large object heap: a large array would only be freed by a full collection, and reading a document
/// would trigger one every few pages.
/// </para>
/// <para>
/// A page the page cache keeps lives as long as its document. Its records take a slice of an array of the document's
/// <see cref="GlyphRecordArena"/>, which lies on the large object heap, where the GC never copies it. Each page in an
/// array of its own would make the GC copy the records of every small page from generation to generation.
/// </para>
/// </remarks>
internal readonly struct GlyphRecordBlocks
{
    private const int BlockShift = 9;

    /// <summary>One block holds every record: a page has at most 2^30 glyphs, far above any glyph limit.</summary>
    private const int SingleBlockShift = 30;

    private readonly GlyphRecord[][] _blocks;
    private readonly int _offset;
    private readonly int _shift;
    private readonly int _mask;

    /// <param name="count">The number of records.</param>
    /// <param name="arena">Where a page kept for the life of its document takes its records; null for a page read without the cache.</param>
    public GlyphRecordBlocks(int count, GlyphRecordArena? arena)
    {
        Count = count;
        if (arena is not null)
        {
            var slice = arena.Take(count);
            (_blocks, _offset, _shift, _mask) = ([slice.Array!], slice.Offset, SingleBlockShift, (1 << SingleBlockShift) - 1);
            return;
        }

        _shift = BlockShift;
        _mask = (1 << _shift) - 1;
        _blocks = new GlyphRecord[(int)(((long)count + _mask) >> _shift)][];
        for (var i = 0; i < _blocks.Length; i++)
        {
            _blocks[i] = new GlyphRecord[Math.Min(_mask + 1, count - (i << _shift))];
        }
    }

    public int Count { get; }

    public ref GlyphRecord this[int index] => ref _blocks[index >> _shift][_offset + (index & _mask)];
}

/// <summary>
/// The records of the pages a document keeps, packed in shared arrays. Each new array doubles the last, from the size
/// of the first page up to 4,096 records: from 1,063 records on, an array lies on the large object heap, where the GC
/// never copies it, and a document of a few small pages takes no large array. A page of 1,063 glyphs or more gets an
/// array of its own, which lands there too. Thread-safe.
/// </summary>
// shortcut: a shared array is freed only with the last page in it; revisit if the page cache starts evicting pages (OPT-12).
internal sealed class GlyphRecordArena
{
    /// <summary>The fewest records whose array, header included, reaches the 85,000 bytes of the large object heap.</summary>
    private const int LargeObjectRecords = 1063;

    /// <summary>327,680 bytes at most per shared array: a page that does not fit leaves at most 1,061 records unused.</summary>
    private const int MaxArrayLength = 4096;

    private readonly object _sync = new();
    private GlyphRecord[] _array = [];
    private int _used;

    /// <summary>A slice of <paramref name="count"/> records that no other page uses.</summary>
    public ArraySegment<GlyphRecord> Take(int count)
    {
        if (count >= LargeObjectRecords)
        {
            return new GlyphRecord[count];
        }

        lock (_sync)
        {
            if (_array.Length - _used < count)
            {
                (_array, _used) = (new GlyphRecord[Math.Clamp(2 * _array.Length, count, MaxArrayLength)], 0);
            }

            var slice = new ArraySegment<GlyphRecord>(_array, _used, count);
            _used += count;
            return slice;
        }
    }
}
