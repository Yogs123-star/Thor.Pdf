// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using Thor.Pdf.Text;

namespace Thor.Pdf.Search;

/// <summary>Normalized text and, for each of its characters, the index of the source character it came from.</summary>
internal sealed record NormalizedText(string Text, int[] SourceIndex);

/// <summary>
/// Brings page text and queries to a common form so that equivalent writings match: compatibility forms and ligatures
/// are expanded, typographic apostrophes and dashes are unified, whitespace runs become one space, and optionally case
/// and diacritics are dropped. Every output character keeps the index of its source character.
/// </summary>
internal sealed class SearchNormalizer
{
    private readonly bool _foldCase;
    private readonly bool _removeDiacritics;
    private readonly bool _joinHyphens;
    private readonly bool _lineBreaksAsSpaces;

    public SearchNormalizer(bool foldCase, bool removeDiacritics, bool joinHyphens, bool lineBreaksAsSpaces)
    {
        _foldCase = foldCase;
        _removeDiacritics = removeDiacritics;
        _joinHyphens = joinHyphens;
        _lineBreaksAsSpaces = lineBreaksAsSpaces;
    }

    private static readonly ConditionalWeakTable<PdfPageText, ConcurrentDictionary<int, NormalizedText>> PageCache = [];

    /// <summary>
    /// The fold of each character, once for the process: one table per combination of the two settings a fold depends
    /// on, in pages of 256 characters made on first use, so that a script costs a page or two of 2 KiB. Folding a
    /// character took about 150 ns and several strings; Cyrillic text normalized 17 times slower than Latin text.
    /// </summary>
    /// <remarks>shortcut: a document holding every character of the plane keeps up to about 4 MiB per table for the life of the process; bound the tables if that shows up.</remarks>
    private static readonly string?[]?[][] FoldTables = [new string?[]?[256], new string?[]?[256], new string?[]?[256], new string?[]?[256]];

    /// <summary>Normalizes the text of a page once per combination of settings, then serves it from a cache tied to the page.</summary>
    public NormalizedText Normalize(PdfPageText page)
    {
        var settings = (_foldCase ? 1 : 0) | (_removeDiacritics ? 2 : 0) | (_joinHyphens ? 4 : 0) | (_lineBreaksAsSpaces ? 8 : 0);
        return PageCache.GetOrCreateValue(page).GetOrAdd(settings, _ => Normalize(page.Text));
    }

    public NormalizedText Normalize(string source)
    {
        var text = new StringBuilder(source.Length);
        var map = new List<int>(source.Length);
        for (var i = 0; i < source.Length; i++)
        {
            var c = source[i];
            if (c == '\n')
            {
                if (_joinHyphens && TryJoinHyphenation(source, i, text, map, out var resume))
                {
                    i = resume;
                    continue;
                }

                if (!_lineBreaksAsSpaces)
                {
                    TrimTrailingSpace(text, map);
                    text.Append('\n');
                    map.Add(i);
                    continue;
                }
            }

            if (char.IsWhiteSpace(c))
            {
                if (text.Length > 0 && text[^1] is not (' ' or '\n'))
                {
                    text.Append(' ');
                    map.Add(i);
                }

                continue;
            }

            if (c < 0x80)
            {
                text.Append(_foldCase ? char.ToLowerInvariant(c) : c);
                map.Add(i);
                continue;
            }

            var pair = char.IsHighSurrogate(c) && i + 1 < source.Length && char.IsLowSurrogate(source[i + 1]);
            var folded = pair ? Fold(source.Substring(i, 2)) : FoldCached(char.IsSurrogate(c) ? (char)0xFFFD : c);
            foreach (var f in folded)
            {
                text.Append(f);
                map.Add(i);
            }

            i += pair ? 1 : 0;
        }

        return new NormalizedText(text.ToString(), [.. map]);
    }

    public string NormalizeQuery(string query) => Normalize(query).Text.Trim();

    /// <summary>Folds one character of the basic multilingual plane, from the table shared by every normalizer with the same case and diacritics settings.</summary>
    private string FoldCached(char c)
    {
        var pages = FoldTables[(_foldCase ? 1 : 0) | (_removeDiacritics ? 2 : 0)];
        var page = Volatile.Read(ref pages[c >> 8]) ?? AddPage(pages, c >> 8);
        if (Volatile.Read(ref page[c & 0xFF]) is { } cached)
        {
            return cached;
        }

        // Two threads may fold the same character at once: both get the same text, and either may stay in the table.
        var folded = Fold(c.ToString());
        Volatile.Write(ref page[c & 0xFF], folded);
        return folded;
    }

    private static string?[] AddPage(string?[]?[] pages, int index) =>
        Interlocked.CompareExchange(ref pages[index], new string?[256], null) ?? pages[index]!;

    /// <summary>Folds one character (or surrogate pair) to its search form.</summary>
    internal string Fold(string piece)
    {
        if (piece.Length == 1 && piece[0] < 0x80)
        {
            return _foldCase ? char.ToLowerInvariant(piece[0]).ToString() : piece;
        }

        if (piece.Length == 1 && UnifyPunctuation(piece[0]) is { } unified)
        {
            return unified.ToString();
        }

        var decomposed = piece.Normalize(NormalizationForm.FormKD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            var category = char.GetUnicodeCategory(c);
            if (c == ' ' || (_removeDiacritics && category is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark))
            {
                continue;
            }

            builder.Append(c);
        }

        var result = _removeDiacritics ? builder.ToString() : builder.ToString().Normalize(NormalizationForm.FormC);
        return _foldCase ? result.ToLowerInvariant() : result;
    }

    private static char? UnifyPunctuation(char c) => c switch
    {
        '\u2018' or '\u2019' or '\u201B' or '\u02BC' or '\u2032' => '\'',
        '\u201C' or '\u201D' or '\u201E' or '\u2033' => '"',
        '\u2010' or '\u2011' or '\u2012' or '\u2013' or '\u2014' or '\u2015' or '\u2212' => '-',
        '\u00AD' => '-',
        _ => null,
    };

    /// <summary>
    /// At a line break preceded by "letter + hyphen" and followed by a lowercase letter, removes the hyphen and the
    /// break so that "exam-\nple" normalizes to "example".
    /// </summary>
    private static bool TryJoinHyphenation(string source, int newline, StringBuilder text, List<int> map, out int resume)
    {
        resume = newline;
        var hyphen = newline - 1;
        while (hyphen >= 0 && source[hyphen] == ' ')
        {
            hyphen--;
        }

        var next = newline + 1;
        while (next < source.Length && source[next] == ' ')
        {
            next++;
        }

        if (hyphen < 1 || next >= source.Length || !IsHyphen(source[hyphen]) || !char.IsLetter(source[hyphen - 1]) || !char.IsLower(source[next]))
        {
            return false;
        }

        while (map.Count > 0 && map[^1] >= hyphen)
        {
            map.RemoveAt(map.Count - 1);
            text.Length--;
        }

        resume = next - 1;
        return true;
    }

    private static bool IsHyphen(char c) => c is '-' or '\u00AD' or '\u2010' or '\u2011';

    private static void TrimTrailingSpace(StringBuilder text, List<int> map)
    {
        if (text.Length > 0 && text[^1] == ' ')
        {
            text.Length--;
            map.RemoveAt(map.Count - 1);
        }
    }
}
