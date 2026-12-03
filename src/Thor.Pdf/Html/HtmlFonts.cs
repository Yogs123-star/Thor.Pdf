// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Text;
using Thor.Pdf.Drawing;

namespace Thor.Pdf.Html;

/// <summary>
/// A font of a fallback chain, and the characters it is used for: those of its face's <c>unicode-range</c>. The
/// fallback is the font a character no font shows is drawn in, as a question mark.
/// </summary>
internal readonly record struct HtmlFont(PdfDrawingFont Font, CssFontFace? Face = null, bool IsFallback = false)
{
    public bool Shows(int codePoint) => (Face is null || Face.Covers(codePoint)) && Font.CanShow(codePoint);
}

/// <summary>
/// The fonts an element's text is drawn in (CSS Fonts 4, 5): for each family of its <c>font-family</c> in order, the
/// <c>@font-face</c> rules of the style and weight closest to the element's (all of them, for their unicode ranges),
/// else the closest face of that family in the font directories, else for a generic or well-known family a standard
/// font; a character goes to the first of them that shows it, and is a question mark when none does. With font
/// directories, a standard font is replaced by a font of the same kind found there (Arial for Helvetica, and so on);
/// when <c>embeddedOnly</c> (PDF/A), a standard font with no replacement is left out, and is drawn, which fails, only
/// when no other font can draw the question mark.
/// </summary>
// shortcut: no synthetic bold or italic, one standard font stands for every generic family, and a character no font of the chain shows is not looked for in the font directories.
internal sealed class HtmlFonts(IReadOnlyList<CssFontFace> faces, HtmlResources resources, HtmlFontIndex directories, bool embeddedOnly)
{
    // A font's tables are expanded in memory: a few dozen faces are plenty for a document, and bound what it can cost.
    private const int MaxFaces = 256;
    private const int MaxFontFiles = 32;
    private const int MaxFileSize = 32 << 20;

    // Bytes of font directory files and unpacked WOFF files; linked files count in the budget of HtmlResources.
    private const long MaxFontBytes = 256L << 20;

    private static readonly string[] Generics = ["serif", "sans-serif", "monospace", "cursive", "fantasy", "system-ui", "math", "emoji", "fangsong"];

    // Families of Windows, macOS and Linux that have the metrics, or the look, of each kind of standard font.
    private static readonly string[] SerifFamilies = ["Times New Roman", "Times", "Liberation Serif", "Tinos", "Nimbus Roman", "DejaVu Serif", "Noto Serif"];
    private static readonly string[] SansSerifFamilies = ["Arial", "Helvetica", "Liberation Sans", "Arimo", "Nimbus Sans", "DejaVu Sans", "Noto Sans"];
    private static readonly string[] MonospaceFamilies = ["Courier New", "Courier", "Liberation Mono", "Cousine", "Nimbus Mono PS", "DejaVu Sans Mono", "Noto Sans Mono"];

    // Without font directories, a face with only local() sources cannot load: it is left out, as it was before they were read.
    private readonly IReadOnlyList<CssFontFace> _faces = [.. faces.Where(face => !directories.IsEmpty || face.Sources.Any(source => !source.IsLocal)).Take(MaxFaces)];
    private readonly Dictionary<string, PdfEmbeddedFont?> _files = [];
    private readonly Dictionary<CssFontFace, PdfEmbeddedFont?> _loaded = [];
    private readonly Dictionary<(string Families, int Weight, string Style), IReadOnlyList<HtmlFont>> _chains = [];
    private readonly Dictionary<(Family, int, string), HtmlFont?> _standards = [];
    private long _fontBytes;
    private int _fontFiles; // Files that loaded: those that did not are remembered but do not count.

    private enum Family
    {
        Serif,
        SansSerif,
        Monospace,
    }

    /// <summary>The fonts for the style, in order of preference: at least one, and always one fallback.</summary>
    public IReadOnlyList<HtmlFont> Chain(CssComputedStyle style)
    {
        var (weight, fontStyle) = (style.FontWeight, style.FontStyle);
        var key = (string.Join('\0', style.FontFamily), weight, fontStyle);
        if (_chains.TryGetValue(key, out var cached))
        {
            return cached;
        }

        var chain = new List<HtmlFont>();
        foreach (var family in style.FontFamily)
        {
            var generic = Generics.Contains(family, StringComparer.Ordinal);
            var found = generic ? [] : Faces(family, weight, fontStyle);
            found = found.Count > 0 || generic ? found : DirectoryFace(family, weight, fontStyle);
            if (found.Count > 0)
            {
                chain.AddRange(found.Where(font => !chain.Contains(font)));
            }
            else if (Classify(family) is { } kind && StandardFont(kind, weight, fontStyle) is { } standard && !chain.Contains(standard))
            {
                chain.Add(standard);
            }
        }

        if (!chain.Any(font => font.IsFallback))
        {
            var index = embeddedOnly ? chain.FindIndex(font => font.Font.CanShow('?')) : -1;
            if (StandardFont(Family.Serif, weight, fontStyle) is { } standard)
            {
                chain.Add(standard);
            }
            else if (index >= 0)
            {
                chain[index] = chain[index] with { IsFallback = true };
            }
            else
            {
                chain.Add(new(Standard(Family.Serif, weight >= 600, fontStyle != "normal"), IsFallback: true)); // Drawing it fails under PDF/A.
            }
        }

        _chains[key] = chain;
        return chain;
    }

    /// <summary>
    /// Cuts <paramref name="text"/> into pieces each drawn in one font of <paramref name="chain"/>: a character in the
    /// first that shows it, a space in the font before it when it can, a character none shows as a question mark in
    /// the first font that shows one, else the fallback. Invisible format characters (soft hyphen, zero-width spaces and joiners, byte order
    /// mark) are dropped.
    /// </summary>
    public static List<(string Text, PdfDrawingFont Font)> Split(string text, IReadOnlyList<HtmlFont> chain)
    {
        var pieces = new List<(string, PdfDrawingFont)>();
        var mark = chain.FirstOrDefault(font => font.Shows('?')) is { Font: not null } shows ? shows : chain.First(font => font.IsFallback);
        var piece = new StringBuilder();
        HtmlFont? font = null;
        foreach (var rune in text.EnumerateRunes())
        {
            var c = rune.Value;
            if (c is 0xAD or (>= 0x200B and <= 0x200D) or 0x2060 or 0xFEFF)
            {
                continue;
            }

            var shown = rune.ToString();
            var chosen = c == '\n' ? font ?? chain[0]
                : font is { } current && c is ' ' or 0xA0 && current.Font.CanShow(c) ? current
                : chain.FirstOrDefault(candidate => candidate.Shows(c)) is { Font: not null } first ? first : (HtmlFont?)null;
            if (chosen is null)
            {
                (chosen, shown) = (mark, "?");
            }

            if (chosen.Value.Font != font?.Font && piece.Length > 0)
            {
                pieces.Add((piece.ToString(), font!.Value.Font));
                piece.Clear();
            }

            font = chosen;
            piece.Append(shown);
        }

        if (piece.Length > 0)
        {
            pieces.Add((piece.ToString(), font!.Value.Font));
        }

        return pieces;
    }

    /// <summary>
    /// The font that stands for a standard font of <paramref name="family"/>: a font directory face of a family of
    /// that kind when there is one that draws a question mark, else the standard font, unless only embedded fonts
    /// may be drawn.
    /// </summary>
    private HtmlFont? StandardFont(Family family, int weight, string style)
    {
        if (_standards.TryGetValue((family, weight, style), out var cached))
        {
            return cached;
        }

        var names = family switch
        {
            Family.SansSerif => SansSerifFamilies,
            Family.Monospace => MonospaceFamilies,
            _ => SerifFamilies,
        };
        HtmlFont? font = names.Select(name => DirectoryFace(name, weight, style)).FirstOrDefault(found => found is [var only] && only.Font.CanShow('?')) is [var replacement]
            ? replacement with { IsFallback = true }
            : embeddedOnly ? null : new(Standard(family, weight >= 600, style != "normal"), IsFallback: true);
        _standards[(family, weight, style)] = font;
        return font;
    }

    private static PdfStandardFont Standard(Family family, bool bold, bool italic) => (family, bold, italic) switch
    {
        (Family.Monospace, false, false) => PdfStandardFont.Courier,
        (Family.Monospace, true, false) => PdfStandardFont.CourierBold,
        (Family.Monospace, false, true) => PdfStandardFont.CourierOblique,
        (Family.Monospace, true, true) => PdfStandardFont.CourierBoldOblique,
        (Family.SansSerif, false, false) => PdfStandardFont.Helvetica,
        (Family.SansSerif, true, false) => PdfStandardFont.HelveticaBold,
        (Family.SansSerif, false, true) => PdfStandardFont.HelveticaOblique,
        (Family.SansSerif, true, true) => PdfStandardFont.HelveticaBoldOblique,
        (_, false, false) => PdfStandardFont.TimesRoman,
        (_, true, false) => PdfStandardFont.TimesBold,
        (_, false, true) => PdfStandardFont.TimesItalic,
        _ => PdfStandardFont.TimesBoldItalic,
    };

    private static Family? Classify(string name)
    {
        var lower = CssValues.Lower(name);
        return lower switch
        {
            "monospace" or "consolas" or "menlo" or "monaco" => Family.Monospace,
            _ when lower.Contains("mono", StringComparison.Ordinal) || lower.Contains("courier", StringComparison.Ordinal) => Family.Monospace,
            "serif" or "georgia" or "garamond" or "cambria" or "palatino" or "cursive" or "fantasy" => Family.Serif,
            _ when lower.Contains("times", StringComparison.Ordinal) => Family.Serif,
            "sans-serif" or "system-ui" or "arial" or "helvetica" or "verdana" or "tahoma" or "calibri" or "segoe ui" or "roboto"
                or "-apple-system" or "trebuchet ms" => Family.SansSerif,
            _ when lower.Contains("sans", StringComparison.Ordinal) || lower.Contains("helvetica", StringComparison.Ordinal)
                || lower.Contains("arial", StringComparison.Ordinal) => Family.SansSerif,
            _ => null,
        };
    }

    // How well a face's style serves the one wanted: italic then oblique then normal for italic, oblique then italic for oblique, normal then oblique for normal (5.2).
    private static int StyleRank(string face, string wanted) => (wanted, face) switch
    {
        _ when face == wanted => 0,
        ("italic", "oblique") or ("oblique", "italic") or ("normal", "oblique") => 1,
        _ => 2,
    };

    // How well a face's weights serve the one wanted, lower is better (CSS Fonts 4, 5.2, font-weight).
    private static int WeightRank(int min, int max, int weight)
    {
        if (weight >= min && weight <= max)
        {
            return 0;
        }

        var above = min > weight;
        var distance = above ? min - weight : weight - max;
        var group = weight switch
        {
            >= 400 and <= 500 => above ? (min <= 500 ? 1 : 3) : 2,
            < 400 => above ? 2 : 1,
            _ => above ? 1 : 2,
        };
        return (group * 1000) + distance;
    }

    /// <summary>
    /// The faces of <paramref name="family"/> whose style and weight come closest, the last written first, those that
    /// load; none when the family has none, or none of the closest loads (the family is then unavailable).
    /// </summary>
    private List<HtmlFont> Faces(string family, int weight, string style)
    {
        var matching = _faces.Select((face, order) => (face, order))
            .Where(item => string.Equals(item.face.Family, family, StringComparison.OrdinalIgnoreCase))
            .Select(item => (item.face, item.order, Rank: (StyleRank(item.face.Style, style) * 10_000) + WeightRank(item.face.MinWeight, item.face.MaxWeight, weight)))
            .ToList();
        if (matching.Count == 0)
        {
            return [];
        }

        var best = matching.Min(item => item.Rank);
        return [.. matching.Where(item => item.Rank == best).OrderByDescending(item => item.order)
            .Select(item => (item.face, Font: Load(item.face))).Where(item => item.Font is not null)
            .Select(item => new HtmlFont(item.Font!, item.face))];
    }

    /// <summary>
    /// The face of <paramref name="family"/> in the font directories whose style and weight come closest, of those
    /// that load; none when the family has none there.
    /// </summary>
    private List<HtmlFont> DirectoryFace(string family, int weight, string style)
    {
        var font = directories.Family(family)
            .OrderBy(face => (StyleRank(face.Style, style) * 10_000) + WeightRank(face.Weight, face.Weight, weight))
            .ThenBy(face => Math.Abs(face.Width - 5)).ThenBy(face => face.Path, StringComparer.Ordinal) // Normal width first, then the same on every machine.
            .Select(face => LoadFile(face.Path)).FirstOrDefault(loaded => loaded is not null);
        return font is null ? [] : [new(font)];
    }

    /// <summary>
    /// The font of the first source of <paramref name="face"/> that is a TrueType, OpenType or WOFF file, or a font of
    /// the font directories by name; each face and file read once.
    /// </summary>
    private PdfEmbeddedFont? Load(CssFontFace face)
    {
        if (_loaded.TryGetValue(face, out var loaded))
        {
            return loaded;
        }

        PdfEmbeddedFont? font = null;
        foreach (var source in face.Sources)
        {
            if (source.IsLocal)
            {
                font = directories.Local(source.Value) is { } local ? LoadFile(local.Path) : null;
            }
            else if (resources.Resolve(source.Value, face.Directory) is not { } path)
            {
                font = null;
            }
            else if (!_files.TryGetValue(path, out font) && _fontFiles < MaxFontFiles)
            {
                font = resources.ReadFont(source.Value, face.Directory) is { } file ? FromBytes(file.Data) : null;
                Remember(path, font);
            }

            if (font is not null)
            {
                break;
            }
        }

        _loaded[face] = font;
        return font;
    }

    /// <summary>The font of a font directory file, read once, within the file and byte budgets; null when it cannot be read.</summary>
    private PdfEmbeddedFont? LoadFile(string path)
    {
        if (_files.TryGetValue(path, out var font) || _fontFiles >= MaxFontFiles)
        {
            return font;
        }

        try
        {
            var length = new FileInfo(path).Length;
            font = length <= MaxFileSize && _fontBytes + length <= MaxFontBytes ? FromBytes(File.ReadAllBytes(path)) : null;
            _fontBytes += font is null ? 0 : length;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            font = null;
        }

        Remember(path, font);
        return font;
    }

    private void Remember(string path, PdfEmbeddedFont? font)
    {
        _files[path] = font;
        _fontFiles += font is null ? 0 : 1;
    }

    /// <summary>The font of a TrueType, OpenType or WOFF file; null when it is none of them, or forbids embedding.</summary>
    private PdfEmbeddedFont? FromBytes(byte[] data)
    {
        try
        {
            if (!WoffFont.IsWoff(data))
            {
                return PdfEmbeddedFont.FromBytes(data);
            }

            var font = WoffFont.Unpack(data, (int)Math.Min(MaxFileSize, MaxFontBytes - _fontBytes));
            _fontBytes += font?.Length ?? 0;
            return font is null ? null : PdfEmbeddedFont.FromBytes(font);
        }
        catch (ArgumentException)
        {
            return null; // WOFF2 and fonts that forbid embedding are not drawn.
        }
    }
}
