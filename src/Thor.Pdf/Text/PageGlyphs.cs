// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

namespace Thor.Pdf.Text;

/// <summary>
/// The glyphs of a page in reading order, kept as plain values. The public <see cref="PdfTextGlyph"/> objects are
/// created from them on first use, all at once, and then kept, so that every caller gets the same objects. Thread-safe.
/// </summary>
internal sealed class PageGlyphs
{
    /// <summary>One shared string per Latin-1 character, so that most glyph objects need no string of their own.</summary>
    private static readonly string[] Latin1 = CreateLatin1();

    private readonly GlyphRecordBlocks _records;
    private readonly string[] _fontNames;
    private readonly string _text;
    private readonly int[] _charToGlyph;
    private readonly object _sync = new();
    private PdfTextGlyph[]? _objects;

    /// <param name="records">The records of the glyphs, in reading order.</param>
    /// <param name="fontNames">The font names the records refer to by <see cref="GlyphRecord.FontIndex"/>.</param>
    /// <param name="text">The page text.</param>
    /// <param name="charToGlyph">
    /// The glyph of each character of <paramref name="text"/>, or -1. The characters of a glyph follow each other, and
    /// every glyph has at least one, since the layout drops glyphs without text.
    /// </param>
    public PageGlyphs(GlyphRecordBlocks records, string[] fontNames, string text, int[] charToGlyph)
    {
        _records = records;
        _fontNames = fontNames;
        _text = text;
        _charToGlyph = charToGlyph;
    }

    public int Count => _records.Count;

    /// <summary>The page text.</summary>
    public string Text => _text;

    public ref readonly GlyphRecord this[int index] => ref _records[index];

    /// <summary>The glyph objects of the page, created on first use. Every caller gets the same array.</summary>
    public PdfTextGlyph[] Objects => Volatile.Read(ref _objects) ?? CreateObjects();

    public string FontNameOf(int index) => _fontNames[this[index].FontIndex];

    /// <summary>Stores <paramref name="value"/> in <paramref name="field"/> unless another thread got there first, and returns what the field holds.</summary>
    public static T Publish<T>(ref T? field, T value)
        where T : class =>
        Interlocked.CompareExchange(ref field, value, null) ?? value;

    private PdfTextGlyph[] CreateObjects()
    {
        lock (_sync)
        {
            if (_objects is { } created)
            {
                return created;
            }

            // One pass over the characters: each run of characters of the same glyph is its text.
            var objects = new PdfTextGlyph[Count];
            var map = _charToGlyph;
            var start = 0;
            while (start < map.Length)
            {
                var glyph = map[start];
                var end = start + 1;
                while (end < map.Length && map[end] == glyph)
                {
                    end++;
                }

                if (glyph >= 0)
                {
                    objects[glyph] = new PdfTextGlyph(this, glyph, TextOf(start, end - start));
                }

                start = end;
            }

            Volatile.Write(ref _objects, objects);
            return objects;
        }
    }

    private string TextOf(int start, int length) =>
        length == 1 && _text[start] < Latin1.Length ? Latin1[_text[start]] : _text.Substring(start, length);

    private static string[] CreateLatin1()
    {
        var table = new string[256];
        for (var c = 0; c < table.Length; c++)
        {
            table[c] = ((char)c).ToString();
        }

        return table;
    }
}
