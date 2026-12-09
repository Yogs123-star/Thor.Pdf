// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Thor.Pdf.Drawing;

namespace Thor.Pdf.Html;

/// <summary>The longhand properties read. The four sides of a box come in the order top, right, bottom, left.</summary>
internal enum CssProperty
{
    Display,
    Color,
    BackgroundColor,
    FontFamily,
    FontSize,
    FontWeight,
    FontStyle,
    LineHeight,
    TextAlign,
    TextIndent,
    LetterSpacing,
    TextDecorationLine,
    WhiteSpace,
    BreakBefore,
    BreakAfter,
    Width,
    Height,
    MarginTop,
    MarginRight,
    MarginBottom,
    MarginLeft,
    PaddingTop,
    PaddingRight,
    PaddingBottom,
    PaddingLeft,
    BorderTopWidth,
    BorderRightWidth,
    BorderBottomWidth,
    BorderLeftWidth,
    BorderTopStyle,
    BorderRightStyle,
    BorderBottomStyle,
    BorderLeftStyle,
    BorderTopColor,
    BorderRightColor,
    BorderBottomColor,
    BorderLeftColor,
    ListStyleType,
    BorderCollapse,
    BorderSpacing,
    VerticalAlign,
    WritingMode,
    TextOrientation,
}

/// <summary>The CSS-wide keywords, valid for every property.</summary>
internal enum CssWideKeyword
{
    Inherit,
    Initial,
    Unset,
}

/// <summary>
/// What each property accepts, whether it is inherited and its initial value; shorthands expand into longhands.
/// Specified values are a <see cref="CssLength"/>, a <see cref="PdfColor"/>, a keyword in lower case, a font weight
/// (an <see cref="int"/>), a font family list (a <see cref="string"/> array), a <see cref="CssTextDecoration"/> or a
/// <see cref="CssWideKeyword"/>.
/// </summary>
internal static class CssProperties
{
    public const int Count = (int)CssProperty.TextOrientation + 1;

    private static readonly string[] BorderStyles =
        ["none", "hidden", "dotted", "dashed", "solid", "double", "groove", "ridge", "inset", "outset"];

    private static readonly string[] Breaks = ["auto", "avoid", "always", "all", "page", "left", "right", "recto", "verso", "avoid-page"];

    private static readonly string[] FontStyles = ["normal", "italic", "oblique"];

    private static readonly string[] ListStyleTypes =
    [
        "none", "disc", "circle", "square", "decimal", "decimal-leading-zero", "lower-roman", "upper-roman",
        "lower-alpha", "upper-alpha", "lower-latin", "upper-latin",
    ];

    private static readonly string[] Generics = ["serif", "sans-serif", "monospace", "cursive", "fantasy", "system-ui"];

    private static readonly Dictionary<CssProperty, Func<List<string>, object?>> Longhands = new()
    {
        [CssProperty.Display] = Keyword(
            "inline", "block", "inline-block", "list-item", "none", "contents", "table", "inline-table",
            "table-row-group", "table-header-group", "table-footer-group", "table-row", "table-column-group",
            "table-column", "table-cell", "table-caption"),
        [CssProperty.Color] = t => One(t) is { } c && CssValues.ParseColor(c) is { } color and not CssValues.Transparent ? color : null,
        [CssProperty.BackgroundColor] = Color,
        [CssProperty.FontFamily] = FontFamily,
        [CssProperty.FontSize] = FontSize,
        [CssProperty.FontWeight] = FontWeight,
        [CssProperty.FontStyle] = Keyword(FontStyles),
        [CssProperty.LineHeight] = LineHeight,
        [CssProperty.TextAlign] = Keyword("left", "right", "center", "justify", "start", "end"),
        [CssProperty.TextIndent] = t => Length(t, percent: true, negative: true, auto: false),
        [CssProperty.LetterSpacing] = t => One(t) == "normal" ? CssLength.Points(0) : Length(t, percent: false, negative: true, auto: false),
        [CssProperty.TextDecorationLine] = TextDecoration,
        [CssProperty.WhiteSpace] = Keyword("normal", "pre", "nowrap", "pre-wrap", "pre-line", "break-spaces"),
        [CssProperty.BreakBefore] = Keyword(Breaks),
        [CssProperty.BreakAfter] = Keyword(Breaks),
        [CssProperty.Width] = t => Length(t, percent: true, negative: false, auto: true),
        [CssProperty.Height] = t => Length(t, percent: true, negative: false, auto: true),
        [CssProperty.ListStyleType] = Keyword(ListStyleTypes),
        [CssProperty.BorderCollapse] = Keyword("separate", "collapse"),
        [CssProperty.BorderSpacing] = BorderSpacing,
        [CssProperty.VerticalAlign] = Keyword("baseline", "sub", "super", "text-top", "text-bottom", "middle", "top", "bottom"),
        // The SVG 1.1 values too, which CSS Writing Modes 3 keeps as aliases.
        [CssProperty.WritingMode] = Keyword("horizontal-tb", "vertical-rl", "vertical-lr", "sideways-rl", "sideways-lr", "lr", "lr-tb", "rl", "rl-tb", "tb", "tb-rl"),
        [CssProperty.TextOrientation] = Keyword("mixed", "upright", "sideways", "sideways-right"),
    };

    private static readonly Dictionary<string, CssProperty[]> Shorthands = new(StringComparer.Ordinal)
    {
        ["margin"] = Sides(CssProperty.MarginTop),
        ["padding"] = Sides(CssProperty.PaddingTop),
        ["border-width"] = Sides(CssProperty.BorderTopWidth),
        ["border-style"] = Sides(CssProperty.BorderTopStyle),
        ["border-color"] = Sides(CssProperty.BorderTopColor),
        ["border"] = [.. Sides(CssProperty.BorderTopWidth), .. Sides(CssProperty.BorderTopStyle), .. Sides(CssProperty.BorderTopColor)],
        ["border-top"] = Border(0),
        ["border-right"] = Border(1),
        ["border-bottom"] = Border(2),
        ["border-left"] = Border(3),
        ["font"] = [CssProperty.FontStyle, CssProperty.FontWeight, CssProperty.FontSize, CssProperty.LineHeight, CssProperty.FontFamily],
        ["background"] = [CssProperty.BackgroundColor],
        ["text-decoration"] = [CssProperty.TextDecorationLine],
        ["page-break-before"] = [CssProperty.BreakBefore],
        ["page-break-after"] = [CssProperty.BreakAfter],
        ["list-style"] = [CssProperty.ListStyleType],
    };

    private static readonly Dictionary<string, CssProperty> Names = ReadNames();

    private static readonly bool[] Inherited = ReadInherited();

    private static readonly object[] Initial = ReadInitial();

    /// <summary>Whether a property's value passes to the children when they declare none.</summary>
    public static bool IsInherited(CssProperty property) => Inherited[(int)property];

    /// <summary>The initial value, as a specified value.</summary>
    public static object InitialValue(CssProperty property) => Initial[(int)property];

    /// <summary>Reads a declaration into the longhands it sets.</summary>
    /// <param name="name">The property name, in lower case.</param>
    /// <param name="value">The value, trimmed, without <c>!important</c>.</param>
    /// <returns>The longhands and their specified values, or null when the property is unknown or the value invalid.</returns>
    public static List<(CssProperty Property, object Value)>? Expand(string name, string value)
    {
        var tokens = CssValues.Split(value);
        if (tokens.Count == 0)
        {
            return null;
        }

        var keyword = tokens.Count == 1 ? CssValues.Lower(tokens[0]) switch
        {
            "inherit" => CssWideKeyword.Inherit,
            "initial" => CssWideKeyword.Initial,
            "unset" => CssWideKeyword.Unset,
            _ => (CssWideKeyword?)null,
        } : null;

        if (Names.TryGetValue(name, out var longhand))
        {
            return keyword is { } k ? [(longhand, k)]
                : ParseLonghand(longhand, tokens) is { } specified ? [(longhand, specified)] : null;
        }

        if (!Shorthands.TryGetValue(name, out var properties))
        {
            return null;
        }

        if (keyword is { } wide)
        {
            return [.. properties.Select(p => (p, (object)wide))];
        }

        return name switch
        {
            "margin" or "padding" or "border-width" or "border-style" or "border-color" => Box(properties, tokens),
            "border" or "border-top" or "border-right" or "border-bottom" or "border-left" => BorderShorthand(properties, tokens),
            "font" => Font(tokens),
            "background" => Background(tokens),
            "page-break-before" or "page-break-after" => PageBreak(properties[0], tokens),
            "list-style" => ListStyle(tokens),
            _ => TextDecoration(tokens) is { } line ? [(CssProperty.TextDecorationLine, line)] : null,
        };
    }

    private static object? ParseLonghand(CssProperty property, List<string> tokens) => property switch
    {
        >= CssProperty.MarginTop and <= CssProperty.MarginLeft => Length(tokens, percent: true, negative: true, auto: true),
        >= CssProperty.PaddingTop and <= CssProperty.PaddingLeft => Length(tokens, percent: true, negative: false, auto: false),
        >= CssProperty.BorderTopWidth and <= CssProperty.BorderLeftWidth => BorderWidth(tokens),
        >= CssProperty.BorderTopStyle and <= CssProperty.BorderLeftStyle => Keyword(BorderStyles)(tokens),
        >= CssProperty.BorderTopColor and <= CssProperty.BorderLeftColor => Color(tokens),
        _ => Longhands[property](tokens),
    };

    // The legacy page-break-* properties: always is page (CSS Fragmentation 3, 3.4).
    private static List<(CssProperty, object)>? PageBreak(CssProperty property, List<string> tokens) =>
        Keyword("auto", "always", "avoid", "left", "right")(tokens) is string value ? [(property, value == "always" ? "page" : value)] : null;

    private static string? One(List<string> tokens) => tokens.Count == 1 ? tokens[0] : null;

    private static Func<List<string>, object?> Keyword(params string[] allowed) =>
        tokens => One(tokens) is { } token && CssValues.Lower(token) is var lower && allowed.Contains(lower) ? lower : null;

    private static object? Color(List<string> tokens) => One(tokens) is { } token ? CssValues.ParseColor(token) : null;

    private static CssLength? Length(List<string> tokens, bool percent, bool negative, bool auto)
    {
        if (One(tokens) is not { } token)
        {
            return null;
        }

        if (auto && CssValues.Lower(token) == "auto")
        {
            return CssLength.Auto;
        }

        return CssValues.TryLength(token, percent, out var length) && (negative || length.Value >= 0) ? length : null;
    }

    private static object? BorderWidth(List<string> tokens) =>
        One(tokens) is { } token && CssValues.Lower(token) is "thin" or "medium" or "thick"
            ? CssValues.Lower(token)
            : Length(tokens, percent: false, negative: false, auto: false);

    private static object? FontSize(List<string> tokens) =>
        Keyword("xx-small", "x-small", "small", "medium", "large", "x-large", "xx-large", "xxx-large", "larger", "smaller")(tokens)
        ?? Length(tokens, percent: true, negative: false, auto: false);

    private static object? FontWeight(List<string> tokens) =>
        One(tokens) is not { } token ? null
        : CssValues.Lower(token) switch
        {
            "normal" => 400,
            "bold" => 700,
            "bolder" or "lighter" => CssValues.Lower(token),
            _ => CssValues.TryNumber(token, out var weight) && weight is >= 1 and <= 1000 ? (int)Math.Round(weight) : null,
        };

    private static object? LineHeight(List<string> tokens)
    {
        if (One(tokens) is not { } token)
        {
            return null;
        }

        if (CssValues.Lower(token) == "normal")
        {
            return "normal";
        }

        if (CssValues.TryNumber(token, out var number))
        {
            return number >= 0 ? new CssLength(number, CssUnit.Number) : null;
        }

        return Length(tokens, percent: true, negative: false, auto: false);
    }

    // A comma-separated list of family names: each a string, or identifiers joined by single spaces.
    private static string[]? FontFamily(List<string> tokens)
    {
        var families = new List<string>();
        var words = new List<string>();
        foreach (var token in tokens.Append(","))
        {
            if (token != ",")
            {
                words.Add(token);
                continue;
            }

            if (words.Count == 0)
            {
                return null;
            }

            if (words[0][0] is '"' or '\'')
            {
                if (words.Count > 1)
                {
                    return null;
                }

                families.Add(CssParser.Unquote(words[0]));
            }
            else
            {
                if (words.Any(w => !w.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' || c >= 0x80)))
                {
                    return null;
                }

                var name = string.Join(' ', words);
                families.Add(words.Count == 1 && Generics.Contains(CssValues.Lower(name)) ? CssValues.Lower(name) : name);
            }

            words.Clear();
        }

        return families.ToArray();
    }

    private static object? TextDecoration(List<string> tokens)
    {
        if (tokens.Count == 1 && CssValues.Lower(tokens[0]) == "none")
        {
            return CssTextDecoration.None;
        }

        // shortcut: the colour, style and thickness of the line are read and dropped; the line takes the text colour.
        var lines = CssTextDecoration.None;
        foreach (var token in tokens)
        {
            var line = CssValues.Lower(token) switch
            {
                "underline" => CssTextDecoration.Underline,
                "overline" => CssTextDecoration.Overline,
                "line-through" => CssTextDecoration.LineThrough,
                _ => CssTextDecoration.None,
            };

            if (line == CssTextDecoration.None)
            {
                if (CssValues.ParseColor(token) is null && Keyword("solid", "double", "dotted", "dashed", "wavy", "auto")([token]) is null &&
                    !CssValues.TryLength(token, true, out _))
                {
                    return null;
                }
            }
            else if (lines.HasFlag(line))
            {
                return null;
            }

            lines |= line;
        }

        return lines;
    }

    private static List<(CssProperty, object)>? Box(CssProperty[] properties, List<string> tokens)
    {
        if (tokens.Count > 4)
        {
            return null;
        }

        var values = new object[tokens.Count];
        for (var i = 0; i < tokens.Count; i++)
        {
            if (ParseLonghand(properties[0], [tokens[i]]) is not { } value)
            {
                return null;
            }

            values[i] = value;
        }

        // CSS Backgrounds 3: one value for all sides, two for vertical and horizontal, three for top, sides, bottom.
        int[] index = tokens.Count switch
        {
            1 => [0, 0, 0, 0],
            2 => [0, 1, 0, 1],
            3 => [0, 1, 2, 1],
            _ => [0, 1, 2, 3],
        };

        return [.. properties.Select((p, side) => (p, values[index[side]]))];
    }

    // Width, style and colour in any order, each at most once; those left out are reset to their initial value.
    private static List<(CssProperty, object)>? BorderShorthand(CssProperty[] properties, List<string> tokens)
    {
        if (tokens.Count > 3)
        {
            return null;
        }

        object? width = null, style = null, color = null;
        foreach (var token in tokens)
        {
            if (width is null && BorderWidth([token]) is { } w)
            {
                width = w;
            }
            else if (style is null && Keyword(BorderStyles)([token]) is { } s)
            {
                style = s;
            }
            else if (color is null && CssValues.ParseColor(token) is { } c)
            {
                color = c;
            }
            else
            {
                return null;
            }
        }

        var sides = properties.Length / 3;
        return
        [
            .. properties.Select((p, i) => (p, (i / sides) switch
            {
                0 => width ?? InitialValue(p),
                1 => style ?? InitialValue(p),
                _ => color ?? InitialValue(p),
            })),
        ];
    }

    // [style || variant || weight || stretch]? size [/ line-height]? family; what is left out is reset.
    private static List<(CssProperty, object)>? Font(List<string> tokens)
    {
        object? style = null, weight = null;
        var i = 0;
        for (; i < tokens.Count && i < 4; i++)
        {
            var lower = CssValues.Lower(tokens[i]);
            if (lower == "normal" || lower == "small-caps" || lower.EndsWith("condensed", StringComparison.Ordinal) ||
                lower.EndsWith("expanded", StringComparison.Ordinal))
            {
                // shortcut: font-variant and font-stretch are read and dropped; no font of ours has those faces.
                continue;
            }

            if (style is null && FontStyles.Contains(lower))
            {
                style = lower;
            }
            else if (weight is null && (lower is "bold" or "bolder" or "lighter" || CssValues.TryNumber(lower, out _)) &&
                FontWeight([lower]) is { } w)
            {
                weight = w;
            }
            else
            {
                break;
            }
        }

        if (i >= tokens.Count || FontSize([tokens[i]]) is not { } size)
        {
            return null;
        }

        i++;
        object lineHeight = "normal";
        if (i < tokens.Count && tokens[i] == "/")
        {
            if (i + 1 >= tokens.Count || LineHeight([tokens[i + 1]]) is not { } height)
            {
                return null;
            }

            lineHeight = height;
            i += 2;
        }

        if (i >= tokens.Count || FontFamily(tokens[i..]) is not { } family)
        {
            return null;
        }

        return
        [
            (CssProperty.FontStyle, style ?? "normal"),
            (CssProperty.FontWeight, weight ?? 400),
            (CssProperty.FontSize, size),
            (CssProperty.LineHeight, lineHeight),
            (CssProperty.FontFamily, family),
        ];
    }

    // shortcut: only the colour of the background shorthand is kept; images, positions and repeats are dropped.
    private static List<(CssProperty, object)> Background(List<string> tokens)
    {
        object color = CssValues.Transparent;
        foreach (var token in tokens)
        {
            if (CssValues.ParseColor(token) is { } c)
            {
                color = c;
            }
        }

        return [(CssProperty.BackgroundColor, color)];
    }

    // shortcut: list-style keeps its type; the position and image are read and dropped.
    private static List<(CssProperty, object)>? ListStyle(List<string> tokens)
    {
        object? type = null;
        var nones = 0;
        foreach (var token in tokens.Select(CssValues.Lower))
        {
            if (token == "none")
            {
                nones++;
            }
            else if (ListStyleTypes.Contains(token) && type is null)
            {
                type = token;
            }
            else if (token is not ("inside" or "outside") && !token.StartsWith("url(", StringComparison.Ordinal))
            {
                return null;
            }
        }

        return nones > (type is null ? 2 : 1) ? null : [(CssProperty.ListStyleType, type ?? (nones > 0 ? "none" : "disc"))];
    }

    // One length for both directions, or the horizontal then the vertical one.
    private static CssLength[]? BorderSpacing(List<string> tokens)
    {
        if (tokens.Count is 0 or > 2)
        {
            return null;
        }

        var lengths = new CssLength[2];
        for (var i = 0; i < tokens.Count; i++)
        {
            if (Length([tokens[i]], percent: false, negative: false, auto: false) is not { } length)
            {
                return null;
            }

            lengths[i] = length;
        }

        lengths[1] = tokens.Count == 1 ? lengths[0] : lengths[1];
        return lengths;
    }

    private static CssProperty[] Sides(CssProperty top) => [top, top + 1, top + 2, top + 3];

    private static CssProperty[] Border(int side) =>
        [CssProperty.BorderTopWidth + side, CssProperty.BorderTopStyle + side, CssProperty.BorderTopColor + side];

    private static Dictionary<string, CssProperty> ReadNames()
    {
        var names = new Dictionary<string, CssProperty>(StringComparer.Ordinal);
        foreach (var property in Enum.GetValues<CssProperty>())
        {
            // BorderTopWidth gives "border-top-width": a dash before each capital, then lower case.
            var name = string.Concat(property.ToString().Select((c, i) => char.IsAsciiLetterUpper(c) && i > 0 ? "-" + c : c.ToString()));
            names.Add(CssValues.Lower(name), property);
        }

        return names;
    }

    private static bool[] ReadInherited()
    {
        var inherited = new bool[Count];
        foreach (var property in (CssProperty[])[CssProperty.Color, CssProperty.FontFamily, CssProperty.FontSize,
            CssProperty.FontWeight, CssProperty.FontStyle, CssProperty.LineHeight, CssProperty.TextAlign,
            CssProperty.TextIndent, CssProperty.LetterSpacing, CssProperty.WhiteSpace, CssProperty.ListStyleType, CssProperty.BorderCollapse,
            CssProperty.BorderSpacing, CssProperty.WritingMode, CssProperty.TextOrientation])
        {
            inherited[(int)property] = true;
        }

        return inherited;
    }

    private static object[] ReadInitial()
    {
        var initial = new object[Count];
        for (var p = CssProperty.MarginTop; p <= CssProperty.PaddingLeft; p++)
        {
            initial[(int)p] = CssLength.Points(0);
        }

        for (var side = 0; side < 4; side++)
        {
            initial[(int)CssProperty.BorderTopWidth + side] = "medium";
            initial[(int)CssProperty.BorderTopStyle + side] = "none";
            initial[(int)CssProperty.BorderTopColor + side] = CssValues.CurrentColor;
        }

        initial[(int)CssProperty.Display] = "inline";
        initial[(int)CssProperty.Color] = PdfColor.Rgb(0, 0, 0);
        initial[(int)CssProperty.BackgroundColor] = CssValues.Transparent;
        initial[(int)CssProperty.FontFamily] = (string[])["serif"];
        initial[(int)CssProperty.FontSize] = "medium";
        initial[(int)CssProperty.FontWeight] = 400;
        initial[(int)CssProperty.FontStyle] = "normal";
        initial[(int)CssProperty.LineHeight] = "normal";
        initial[(int)CssProperty.TextAlign] = "start";
        initial[(int)CssProperty.TextIndent] = CssLength.Points(0);
        initial[(int)CssProperty.LetterSpacing] = CssLength.Points(0);
        initial[(int)CssProperty.TextDecorationLine] = CssTextDecoration.None;
        initial[(int)CssProperty.WhiteSpace] = "normal";
        initial[(int)CssProperty.BreakBefore] = "auto";
        initial[(int)CssProperty.BreakAfter] = "auto";
        initial[(int)CssProperty.Width] = CssLength.Auto;
        initial[(int)CssProperty.Height] = CssLength.Auto;
        initial[(int)CssProperty.ListStyleType] = "disc";
        initial[(int)CssProperty.BorderCollapse] = "separate";
        initial[(int)CssProperty.BorderSpacing] = (CssLength[])[CssLength.Points(0), CssLength.Points(0)];
        initial[(int)CssProperty.VerticalAlign] = "baseline";
        initial[(int)CssProperty.WritingMode] = "horizontal-tb";
        initial[(int)CssProperty.TextOrientation] = "mixed";
        return initial;
    }
}
