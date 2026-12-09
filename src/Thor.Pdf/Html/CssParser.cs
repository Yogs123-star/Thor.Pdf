// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Text;

namespace Thor.Pdf.Html;

/// <summary>
/// A declaration of a longhand property, its value already read; or, with <see cref="Property"/> unused, a custom
/// property (<see cref="CssCustom"/>) or a declaration that uses <c>var()</c> (<see cref="CssUnresolved"/>).
/// </summary>
/// <param name="Property">The property.</param>
/// <param name="Value">The specified value, as <see cref="CssProperties"/> reads it.</param>
/// <param name="Important">Whether it is marked <c>!important</c>.</param>
internal readonly record struct CssDeclaration(CssProperty Property, object Value, bool Important);

/// <summary>A style rule: selectors and the declarations they apply.</summary>
/// <param name="Selectors">The selectors.</param>
/// <param name="Declarations">The declarations, shorthands expanded, in the order written.</param>
internal sealed record CssRule(IReadOnlyList<CssSelector> Selectors, IReadOnlyList<CssDeclaration> Declarations);

/// <summary>
/// What the at-rules of a document's sheets declare besides style rules, in the order written: <c>@page</c> rules
/// without a selector (CSS Paged Media 3) and <c>@font-face</c> rules.
/// </summary>
internal sealed class CssAtRules
{
    /// <summary>The declarations of known properties in <c>@page</c>: the margins.</summary>
    public List<CssDeclaration> PageDeclarations { get; } = [];

    /// <summary>The font faces.</summary>
    public List<CssFontFace> FontFaces { get; } = [];

    /// <summary>The values of <c>size</c>, as written, in order: the last valid one applies.</summary>
    public List<string> Sizes { get; } = [];
}

/// <summary>
/// Reads style sheets and declaration lists with the error recovery of CSS Syntax 3: a rule with an invalid selector
/// is dropped whole, a declaration with an unknown property or an invalid value is dropped alone, an unclosed block
/// or string ends with the input. At-rules are skipped, except <c>@media</c> for the media types print and all.
/// </summary>
internal static class CssParser
{
    // Nested @media blocks deeper than this are skipped, so that hostile input cannot exhaust the stack.
    private const int MaxMediaDepth = 16;

    /// <summary>Reads a style sheet.</summary>
    /// <param name="css">The sheet's text.</param>
    /// <param name="atRules">Where its <c>@page</c> and <c>@font-face</c> rules go; null to skip them.</param>
    /// <param name="import">
    /// The rules of the sheet an <c>@import</c> names by its URL, null when it cannot be read; null to skip imports.
    /// </param>
    /// <param name="directory">The directory the sheet is in, which its font URLs are relative to; null for the document's.</param>
    /// <returns>
    /// Its style rules, in the order written; those of <c>@media</c>, <c>@supports</c> and <c>@layer</c> blocks, and of
    /// the sheets imported for print before any other rule, in place.
    /// </returns>
    public static List<CssRule> ParseStyleSheet(
        string css, CssAtRules? atRules = null, Func<string, List<CssRule>?>? import = null, string? directory = null)
    {
        var rules = new List<CssRule>();
        ParseRules(StripComments(css), rules, 0, new Hooks(atRules, import, directory));
        return rules;
    }

    /// <summary>The parts of <paramref name="text"/> between the <paramref name="separator"/> characters outside strings and brackets.</summary>
    internal static IEnumerable<string> SplitTopLevel(string text, char separator)
    {
        var stops = separator.ToString();
        for (var i = 0; i <= text.Length;)
        {
            var end = ScanTo(text, i, stops);
            yield return text[i..end];
            i = end + 1;
        }
    }

    /// <summary>Reads a declaration list, the content of a block or of a <c>style</c> attribute.</summary>
    /// <param name="css">The declarations.</param>
    /// <returns>The declarations of longhands, in the order written.</returns>
    public static List<CssDeclaration> ParseDeclarations(string css) => ReadDeclarations(StripComments(css));

    /// <summary>Whether a media query list (of <c>@media</c> or a <c>media</c> attribute) applies to print.</summary>
    /// <param name="queries">The list.</param>
    /// <returns>True when one query is the type print or all, or the list is empty.</returns>
    // shortcut: media features such as (min-width: 600px) are not evaluated; a query holding one does not apply.
    public static bool AppliesToPrint(string queries) =>
        string.IsNullOrWhiteSpace(queries) || queries.Split(',').Any(query =>
        {
            var words = CssValues.Lower(query).Split((char[])[' ', '\t', '\n', '\r', '\f'], StringSplitOptions.RemoveEmptyEntries);
            var type = words.Length == 2 && words[0] == "only" ? words[1] : words.Length == 1 ? words[0] : null;
            return type is "print" or "all";
        });

    /// <summary>The index just after a quoted string starting at <paramref name="start"/>.</summary>
    internal static int SkipString(string text, int start)
    {
        var quote = text[start];
        var i = start + 1;
        while (i < text.Length && text[i] != quote && text[i] != '\n')
        {
            i += text[i] == '\\' ? 2 : 1;
        }

        return Math.Min(i + 1, text.Length);
    }

    /// <summary>Removes the quotes of a string and its escapes.</summary>
    internal static string Unquote(string token)
    {
        var end = token.Length > 1 && token[^1] == token[0] ? token.Length - 1 : token.Length;
        var text = new StringBuilder();
        for (var i = 1; i < end; i++)
        {
            if (token[i] != '\\' || i + 1 >= end)
            {
                text.Append(token[i]);
                continue;
            }

            i++;
            var hexEnd = i;
            while (hexEnd < end && hexEnd - i < 6 && char.IsAsciiHexDigit(token[hexEnd]))
            {
                hexEnd++;
            }

            if (hexEnd == i)
            {
                if (token[i] != '\n')
                {
                    text.Append(token[i]);
                }

                continue;
            }

            var code = Convert.ToInt32(token[i..hexEnd], 16);
            text.Append(code is 0 or > 0x10FFFF or (>= 0xD800 and <= 0xDFFF) ? "�" : char.ConvertFromUtf32(code));
            i = hexEnd < end && CssValues.IsSpace(token[hexEnd]) ? hexEnd : hexEnd - 1;
        }

        return text.ToString();
    }

    /// <summary>Where <c>@page</c> goes, how <c>@import</c> is read, and whether imports are still allowed: only before any other rule.</summary>
    private sealed class Hooks(CssAtRules? atRules, Func<string, List<CssRule>?>? import, string? directory)
    {
        public CssAtRules? AtRules { get; } = atRules;

        public string? Directory { get; } = directory;

        public Func<string, List<CssRule>?>? Import { get; } = import;

        public bool ImportsAllowed { get; set; } = true;
    }

    private static void ParseRules(string css, List<CssRule> rules, int mediaDepth, Hooks hooks)
    {
        var i = 0;
        while (i < css.Length)
        {
            if (CssValues.IsSpace(css[i]))
            {
                i++;
            }
            else if (string.CompareOrdinal(css, i, "<!--", 0, 4) == 0)
            {
                i += 4;
            }
            else if (string.CompareOrdinal(css, i, "-->", 0, 3) == 0)
            {
                i += 3;
            }
            else if (css[i] == '@')
            {
                i = ParseAtRule(css, i, rules, mediaDepth, hooks);
            }
            else
            {
                var open = ScanTo(css, i, "{");
                if (open == css.Length)
                {
                    return;
                }

                var close = ScanTo(css, open + 1, "}");
                hooks.ImportsAllowed = false;
                var selectors = CssSelector.ParseList(css[i..open]);
                if (selectors is not null)
                {
                    rules.Add(new CssRule(selectors, ReadDeclarations(css[(open + 1)..close])));
                }

                i = close + 1;
            }
        }
    }

    private static int ParseAtRule(string css, int start, List<CssRule> rules, int mediaDepth, Hooks hooks)
    {
        var end = ScanTo(css, start, "{;");
        var prelude = css[(start + 1)..end];
        var nameEnd = 0;
        while (nameEnd < prelude.Length && (char.IsAsciiLetterOrDigit(prelude[nameEnd]) || prelude[nameEnd] == '-'))
        {
            nameEnd++;
        }

        var name = CssValues.Lower(prelude[..nameEnd]);
        if (end == css.Length || css[end] == ';')
        {
            if (name == "import" && hooks.ImportsAllowed && mediaDepth == 0)
            {
                Import(prelude[nameEnd..], rules, hooks);
            }
            else if (name is not ("charset" or "layer"))
            {
                hooks.ImportsAllowed = false;
            }

            return end + 1;
        }

        hooks.ImportsAllowed = false;
        var close = ScanTo(css, end + 1, "}");
        if (name == "font-face" && hooks.AtRules is { } fonts && CssFontFace.Parse(css[(end + 1)..close], hooks.Directory) is { } face)
        {
            fonts.FontFaces.Add(face);
            return close + 1;
        }

        if (name == "page" && hooks.AtRules is { } page && prelude[nameEnd..].Trim().Length == 0)
        {
            // shortcut: @page with a selector (:first, :left, a page name) is skipped, as are margin boxes.
            foreach (var declaration in css[(end + 1)..close].Split(';'))
            {
                var colon = declaration.IndexOf(':', StringComparison.Ordinal);
                if (colon > 0 && CssValues.Lower(declaration[..colon].Trim()) == "size")
                {
                    page.Sizes.Add(declaration[(colon + 1)..].Trim());
                }
            }

            page.PageDeclarations.AddRange(ReadDeclarations(css[(end + 1)..close]));
            return close + 1;
        }

        // shortcut: @supports conditions are taken as true and @layer order is ignored: their rules read as unlayered.
        if (mediaDepth < MaxMediaDepth &&
            ((name == "media" && AppliesToPrint(prelude[nameEnd..])) || name is "supports" or "layer"))
        {
            ParseRules(css[(end + 1)..close], rules, mediaDepth + 1, hooks);
        }

        return close + 1;
    }

    /// <summary>Adds the rules of the sheet <c>@import</c> names, when its media apply to print.</summary>
    private static void Import(string prelude, List<CssRule> rules, Hooks hooks)
    {
        if (hooks.Import is null)
        {
            return;
        }

        var text = prelude.TrimStart();
        string url;
        int after;
        if (text.Length > 0 && text[0] is '"' or '\'')
        {
            after = SkipString(text, 0);
            url = Unquote(text[..after]);
        }
        else if (text.StartsWith("url(", StringComparison.OrdinalIgnoreCase))
        {
            var close = ScanTo(text, 4, ")");
            var inner = text[4..close].Trim();
            url = inner.Length > 0 && inner[0] is '"' or '\'' ? Unquote(inner) : inner;
            after = Math.Min(close + 1, text.Length);
        }
        else
        {
            return;
        }

        if (AppliesToPrint(text[after..]) && hooks.Import(url) is { } imported)
        {
            rules.AddRange(imported);
        }
    }

    private static List<CssDeclaration> ReadDeclarations(string block)
    {
        var declarations = new List<CssDeclaration>();
        var i = 0;
        while (i < block.Length)
        {
            var end = ScanTo(block, i, ";");
            ReadDeclaration(block[i..end], declarations);
            i = end + 1;
        }

        return declarations;
    }

    private static void ReadDeclaration(string text, List<CssDeclaration> declarations)
    {
        var colon = text.IndexOf(':', StringComparison.Ordinal);
        if (colon < 0)
        {
            return;
        }

        var written = text[..colon].Trim();
        var name = CssValues.Lower(written);
        var value = text[(colon + 1)..].Trim();
        var important = false;
        var bang = value.LastIndexOf('!');
        if (bang >= 0 && CssValues.Lower(value[(bang + 1)..].Trim()) == "important")
        {
            important = true;
            value = value[..bang].TrimEnd();
        }

        if (written.StartsWith("--", StringComparison.Ordinal))
        {
            declarations.Add(new CssDeclaration(default, new CssCustom(written, value), important));
            return;
        }

        if (CssVariables.UsesVariables(value))
        {
            declarations.Add(new CssDeclaration(default, new CssUnresolved(name, value), important));
            return;
        }

        if (value.Length == 0 || CssProperties.Expand(name, value) is not { } longhands)
        {
            return;
        }

        foreach (var (property, specified) in longhands)
        {
            declarations.Add(new CssDeclaration(property, specified, important));
        }
    }

    // The index of the first of the stop characters outside strings and brackets, or the length of the text.
    private static int ScanTo(string text, int i, string stops)
    {
        var depth = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (c is '"' or '\'')
            {
                i = SkipString(text, i);
                continue;
            }

            if (c == '\\')
            {
                i += 2;
                continue;
            }

            if (depth == 0 && stops.Contains(c, StringComparison.Ordinal))
            {
                return i;
            }

            if (c is '(' or '[' or '{')
            {
                depth++;
            }
            else if (c is ')' or ']' or '}' && depth > 0)
            {
                depth--;
            }

            i++;
        }

        return text.Length;
    }

    // Comments go before anything else; each leaves a space, strings keep theirs.
    private static string StripComments(string css)
    {
        if (!css.Contains("/*", StringComparison.Ordinal))
        {
            return css;
        }

        var text = new StringBuilder(css.Length);
        var i = 0;
        while (i < css.Length)
        {
            var c = css[i];
            if (c is '"' or '\'')
            {
                var end = SkipString(css, i);
                text.Append(css, i, end - i);
                i = end;
            }
            else if (c == '/' && i + 1 < css.Length && css[i + 1] == '*')
            {
                var close = css.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = close < 0 ? css.Length : close + 2;
                text.Append(' ');
            }
            else
            {
                text.Append(c);
                i++;
            }
        }

        return text.ToString();
    }
}
