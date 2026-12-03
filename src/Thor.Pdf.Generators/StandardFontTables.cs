// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System;
using System.Collections.Generic;

namespace Thor.Pdf.Generators;

/// <summary>The per-font tables of the standard fonts, concatenated font after font, with a start index per font.</summary>
internal sealed class StandardFontTables
{
    private readonly string _path;
    private readonly Dictionary<string, int[]> _glyphList;
    private readonly Dictionary<string, int> _ids;
    private readonly List<GeneratorError> _errors;

    public StandardFontTables(string path, Dictionary<string, int[]> glyphList, Dictionary<string, int> ids, List<GeneratorError> errors)
    {
        _path = path;
        _glyphList = glyphList;
        _ids = ids;
        _errors = errors;
    }

    public List<int> GlyphStart { get; } = new List<int> { 0 };

    public List<int> GlyphNameIds { get; } = new List<int>();

    public List<int> GlyphWidths { get; } = new List<int>();

    public List<int> UnicodeStart { get; } = new List<int> { 0 };

    public List<int> UnicodeKeys { get; } = new List<int>();

    public List<int> UnicodeWidths { get; } = new List<int>();

    public List<int> BuiltInEncoding { get; } = new List<int>();

    /// <summary>
    /// Adds one font. As at runtime before the tables were compiled: the first definition wins for a name and for a
    /// Unicode value, and the last one wins for a code of the built-in encoding.
    /// </summary>
    public void Add(StandardFont font)
    {
        var byName = new SortedDictionary<int, int>();
        var byUnicode = new SortedDictionary<int, int>();
        var codes = new int[256];
        foreach (var glyph in font.Glyphs)
        {
            var id = _ids[glyph.Name];
            if (!byName.ContainsKey(id))
            {
                byName[id] = glyph.Width;
            }

            AddUnicode(font, glyph, byUnicode);
            if (glyph.Code >= 0 && glyph.Code < 256)
            {
                codes[glyph.Code] = id + 1;
            }
        }

        GlyphNameIds.AddRange(byName.Keys);
        GlyphWidths.AddRange(byName.Values);
        GlyphStart.Add(GlyphNameIds.Count);
        UnicodeKeys.AddRange(byUnicode.Keys);
        UnicodeWidths.AddRange(byUnicode.Values);
        UnicodeStart.Add(UnicodeKeys.Count);
        BuiltInEncoding.AddRange(codes);
    }

    private void AddUnicode(StandardFont font, StandardGlyph glyph, SortedDictionary<int, int> byUnicode)
    {
        if (!_glyphList.TryGetValue(glyph.Name, out var codePoints))
        {
            // The runtime resolves such names algorithmically (suffixes, ligatures, uniXXXX); the compiled
            // Unicode table would silently miss them, so refuse them instead.
            if (IsAlgorithmicName(glyph.Name))
            {
                _errors.Add(new GeneratorError(_path, glyph.Line, font.Name + ": the glyph name " + glyph.Name
                    + " is not in the Adobe Glyph List. Add it to the list or extend Thor.Pdf.Generators."));
            }

            return;
        }

        var units = new List<int>();
        GlyphListSource.AppendUtf16(codePoints, units);
        if (units.Count != 1)
        {
            _errors.Add(new GeneratorError(_path, glyph.Line, font.Name + ": the glyph " + glyph.Name + " maps to more than one UTF-16 code unit."));
            return;
        }

        if (!byUnicode.ContainsKey(units[0]))
        {
            byUnicode[units[0]] = glyph.Width;
        }
    }

    private static bool IsAlgorithmicName(string name) =>
        name.IndexOf('.') >= 0 || name.IndexOf('_') >= 0 || name.StartsWith("uni", StringComparison.Ordinal)
        || (name.Length >= 5 && name.Length <= 7 && name[0] == 'u' && IsHex(name.Substring(1)));

    private static bool IsHex(string text)
    {
        foreach (var c in text)
        {
            if (!((c >= '0' && c <= '9') || (c >= 'A' && c <= 'F') || (c >= 'a' && c <= 'f')))
            {
                return false;
            }
        }

        return true;
    }
}
