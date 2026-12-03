// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

namespace Thor.Pdf.Html;

/// <summary>
/// An <c>@font-face</c> rule (CSS Fonts 4, 4): the family it adds a face to, its sources (font files, or fonts of the
/// font directories by name) in order of preference, the weights and the style it serves, and the directory its URLs
/// are relative to.
/// </summary>
internal sealed record CssFontFace(
    string Family, IReadOnlyList<CssFontSource> Sources, int MinWeight, int MaxWeight, string Style, string? Directory,
    IReadOnlyList<(int First, int Last)>? Ranges = null)
{
    private static readonly string[] Generics = ["serif", "sans-serif", "monospace", "cursive", "fantasy", "system-ui", "math", "emoji", "fangsong"];

    /// <summary>Whether the face is for <paramref name="codePoint"/>: its <c>unicode-range</c> holds it (any, without one).</summary>
    public bool Covers(int codePoint) => Ranges is null || Ranges.Any(range => codePoint >= range.First && codePoint <= range.Last);

    /// <summary>Reads the declarations of an <c>@font-face</c> block; null when it has no family or no source.</summary>
    /// <param name="block">The block's content.</param>
    /// <param name="directory">The directory of the sheet it is in; null for the document's.</param>
    public static CssFontFace? Parse(string block, string? directory)
    {
        string? family = null;
        var sources = new List<CssFontSource>();
        var (minWeight, maxWeight, style) = (400, 400, "normal");
        List<(int, int)>? ranges = null;
        foreach (var declaration in CssParser.SplitTopLevel(block, ';'))
        {
            var colon = declaration.IndexOf(':', StringComparison.Ordinal);
            if (colon < 0)
            {
                continue;
            }

            var value = declaration[(colon + 1)..].Trim();
            switch (CssValues.Lower(declaration[..colon].Trim()))
            {
                case "font-family":
                    family = FamilyName(value) ?? family;
                    break;
                case "src":
                    sources = [.. CssParser.SplitTopLevel(value, ',').Select(Source).OfType<CssFontSource>()];
                    break;
                case "font-weight" when Weights(value) is { } weights:
                    (minWeight, maxWeight) = weights;
                    break;
                case "unicode-range":
                    ranges = [.. CssParser.SplitTopLevel(value, ',').Select(UnicodeRange).OfType<(int, int)>()];
                    break;
                case "font-style":
                    var words = CssValues.Split(value).Select(CssValues.Lower).ToList();
                    style = words.Count > 0 && words[0] is "normal" or "italic" or "oblique" ? words[0] : style;
                    break;
            }
        }

        return family is null || sources.Count == 0 ? null : new(family, sources, minWeight, maxWeight, style, directory, ranges);
    }

    /// <summary>A range written <c>U+41</c>, <c>U+0-7F</c> or <c>U+4??</c>; null when invalid.</summary>
    private static (int, int)? UnicodeRange(string token)
    {
        var text = CssValues.Lower(token.Trim());
        if (!text.StartsWith("u+", StringComparison.Ordinal) || text.Length > 15)
        {
            return null;
        }

        var parts = text[2..].Split('-');
        var first = parts[0].Replace('?', '0');
        var last = parts.Length == 2 ? parts[1] : parts[0].Replace('?', 'f');
        if (parts.Length > 2 || first.Length is 0 or > 6 || last.Length is 0 or > 6 || (parts.Length == 2 && parts[0].Contains('?', StringComparison.Ordinal)) ||
            !int.TryParse(first, System.Globalization.NumberStyles.AllowHexSpecifier, null, out var from) ||
            !int.TryParse(last, System.Globalization.NumberStyles.AllowHexSpecifier, null, out var to) || from > to)
        {
            return null;
        }

        return (from, Math.Min(to, 0x10FFFF));
    }

    /// <summary>A family name: one string, or identifiers joined by single spaces; a generic family's keyword is not one.</summary>
    private static string? FamilyName(string value)
    {
        var tokens = CssValues.Split(value);
        if (tokens is [var only] && only.Length > 0 && only[0] is '"' or '\'')
        {
            return CssParser.Unquote(only);
        }

        return tokens.Count > 0 && tokens.All(token => token.Length > 0 && (char.IsLetter(token[0]) || token[0] is '-' or '_')) &&
            !(tokens.Count == 1 && Generics.Contains(CssValues.Lower(tokens[0])))
            ? string.Join(' ', tokens)
            : null;
    }

    /// <summary>A source written <c>url(…)</c>, its format hint ignored, or <c>local(…)</c>; null for anything else.</summary>
    private static CssFontSource? Source(string source)
    {
        var text = source.Trim();
        var local = text.StartsWith("local(", StringComparison.OrdinalIgnoreCase);
        if (!local && !text.StartsWith("url(", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var close = CssParser.SplitTopLevel(text[(local ? 6 : 4)..], ')').FirstOrDefault() ?? string.Empty;
        var inner = close.Trim();
        var value = inner.Length > 0 && inner[0] is '"' or '\'' ? CssParser.Unquote(inner) : local ? string.Join(' ', CssValues.Split(inner)) : inner;
        return value.Length > 0 ? new(value, local) : null;
    }

    /// <summary>A weight or a range of weights: <c>normal</c>, <c>bold</c> or numbers from 1 to 1000.</summary>
    private static (int, int)? Weights(string value)
    {
        var weights = new List<int>();
        foreach (var token in CssValues.Split(value).Select(CssValues.Lower))
        {
            if (token is "normal" or "bold")
            {
                weights.Add(token == "normal" ? 400 : 700);
            }
            else if (CssValues.TryNumber(token, out var number) && number is >= 1 and <= 1000)
            {
                weights.Add((int)Math.Round(number));
            }
            else
            {
                return null;
            }
        }

        return weights.Count switch
        {
            1 => (weights[0], weights[0]),
            2 => (Math.Min(weights[0], weights[1]), Math.Max(weights[0], weights[1])),
            _ => null,
        };
    }
}

/// <summary>A source of an <c>@font-face</c> rule: a URL, or the full or PostScript name of a <c>local()</c> font.</summary>
internal readonly record struct CssFontSource(string Value, bool IsLocal);
