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
    Float,
    Clear,
    Position,
    Top,
    Right,
    Bottom,
    Left,
    FlexDirection,
    FlexWrap,
    FlexGrow,
    FlexShrink,
    FlexBasis,
    JustifyContent,
    AlignItems,
    RowGap,
    ColumnGap,
    GridTemplateColumns,
    GridColumn,
    MinWidth,
    MaxWidth,
    MinHeight,
    MaxHeight,
    AlignSelf,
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
    public const int Count = (int)CssProperty.AlignSelf + 1;

    /// <summary>
    /// The first of the float, position, flex and grid properties, which come last: none is inherited and few
    /// elements set any, so the computed styles that leave them all initial share one array of their values.
    /// </summary>
    public const CssProperty FirstRare = CssProperty.Float;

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
            "table-column", "table-cell", "table-caption", "flex", "inline-flex", "grid", "inline-grid", "flow-root"),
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
        [CssProperty.Float] = t => Keyword("none", "left", "right", "inline-start", "inline-end")(t) switch
        {
            "inline-start" => "left",
            "inline-end" => "right",
            var other => other,
        },
        [CssProperty.Clear] = Keyword("none", "left", "right", "both", "inline-start", "inline-end"),
        [CssProperty.Position] = Keyword("static", "relative", "absolute", "fixed", "sticky"),
        [CssProperty.Top] = t => Length(t, percent: true, negative: true, auto: true),
        [CssProperty.Right] = t => Length(t, percent: true, negative: true, auto: true),
        [CssProperty.Bottom] = t => Length(t, percent: true, negative: true, auto: true),
        [CssProperty.Left] = t => Length(t, percent: true, negative: true, auto: true),
        [CssProperty.FlexDirection] = Keyword("row", "row-reverse", "column", "column-reverse"),
        [CssProperty.FlexWrap] = Keyword("nowrap", "wrap", "wrap-reverse"),
        [CssProperty.FlexGrow] = t => Factor(t),
        [CssProperty.FlexShrink] = t => Factor(t),
        [CssProperty.FlexBasis] = t => One(t) is { } b && CssValues.Lower(b) == "content" ? CssLength.Auto : Length(t, percent: true, negative: false, auto: true),
        [CssProperty.JustifyContent] = Keyword("normal", "flex-start", "flex-end", "start", "end", "left", "right", "center", "space-between", "space-around", "space-evenly", "stretch"),
        [CssProperty.AlignItems] = Keyword("normal", "stretch", "flex-start", "flex-end", "start", "end", "self-start", "self-end", "center", "baseline"),
        [CssProperty.AlignSelf] = Keyword("auto", "normal", "stretch", "flex-start", "flex-end", "start", "end", "self-start", "self-end", "center", "baseline"),
        [CssProperty.RowGap] = Gap,
        [CssProperty.ColumnGap] = Gap,
        [CssProperty.GridTemplateColumns] = t => Tracks(t),
        [CssProperty.GridColumn] = t => GridSpan(t),
        [CssProperty.MinWidth] = t => Length(t, percent: true, negative: false, auto: true),
        [CssProperty.MinHeight] = t => Length(t, percent: true, negative: false, auto: true),
        // none, no limit, is held as auto.
        [CssProperty.MaxWidth] = t => t is [var none] && CssValues.Lower(none) == "none" ? CssLength.Auto : Length(t, percent: true, negative: false, auto: false),
        [CssProperty.MaxHeight] = t => t is [var none] && CssValues.Lower(none) == "none" ? CssLength.Auto : Length(t, percent: true, negative: false, auto: false),
    };

    /// <summary>A flex factor: a number of 0 or more, kept as a <see cref="CssUnit.Number"/> length.</summary>
    private static CssLength? Factor(List<string> tokens) =>
        One(tokens) is { } token && CssValues.TryNumber(token, out var n) && n >= 0 ? new CssLength(n, CssUnit.Number) : null;

    private static object? Gap(List<string> tokens) =>
        One(tokens) is { } token && CssValues.Lower(token) == "normal" ? CssLength.Points(0) : Length(tokens, percent: true, negative: false, auto: false);

    /// <summary>
    /// The column tracks of <c>grid-template-columns</c>: lengths, percentages, <c>auto</c>, and fractions as
    /// <see cref="CssUnit.Number"/> lengths; <c>repeat(n, …)</c> expanded, <c>minmax(a, b)</c> taken as b, <c>none</c> empty.
    /// </summary>
    // shortcut: repeat(auto-fill/auto-fit, …), line names and fit-content() are not read: the declaration is dropped.
    private static CssLength[]? Tracks(List<string> tokens)
    {
        var text = string.Join(' ', tokens);
        if (CssValues.Lower(text.Trim()) == "none")
        {
            return Array.Empty<CssLength>();
        }

        var tracks = new List<CssLength>();
        return ReadTracks(text, tracks, 0) && tracks.Count is > 0 and <= 1000 ? tracks.ToArray() : null;
    }

    private static bool ReadTracks(string text, List<CssLength> tracks, int depth)
    {
        var i = 0;
        while (i < text.Length)
        {
            if (char.IsWhiteSpace(text[i]))
            {
                i++;
                continue;
            }

            var start = i;
            var depthHere = 0;
            while (i < text.Length && (depthHere > 0 || !char.IsWhiteSpace(text[i])))
            {
                depthHere += text[i] == '(' ? 1 : text[i] == ')' ? -1 : 0;
                i++;
            }

            var token = text[start..i];
            var lower = CssValues.Lower(token);
            if (lower.StartsWith("repeat(", StringComparison.Ordinal) && lower.EndsWith(')') && depth == 0)
            {
                var inside = token[7..^1];
                var comma = inside.IndexOf(',', StringComparison.Ordinal);
                if (comma < 0 || !int.TryParse(inside[..comma].Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var count) || count is < 1 or > 1000)
                {
                    return false;
                }

                var unit = new List<CssLength>();
                if (!ReadTracks(inside[(comma + 1)..], unit, depth + 1))
                {
                    return false;
                }

                for (var n = 0; n < count && tracks.Count <= 1000; n++)
                {
                    tracks.AddRange(unit);
                }

                continue;
            }

            if (lower.StartsWith("minmax(", StringComparison.Ordinal) && lower.EndsWith(')'))
            {
                var inside = token[7..^1];
                var comma = inside.LastIndexOf(',');
                token = comma < 0 ? inside : inside[(comma + 1)..].Trim();
                lower = CssValues.Lower(token);
            }

            if (lower.EndsWith("fr", StringComparison.Ordinal) && CssValues.TryNumber(token[..^2], out var fraction) && fraction >= 0)
            {
                tracks.Add(new CssLength(fraction, CssUnit.Number));
            }
            else if (lower is "auto" or "min-content" or "max-content")
            {
                tracks.Add(CssLength.Auto);
            }
            else if (CssValues.TryLength(token, true, out var length) && length.Value >= 0)
            {
                tracks.Add(length);
            }
            else
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>How many columns an item spans: <c>span n</c>, <c>a / b</c> (b − a), <c>a / span n</c>; 1 for <c>auto</c> or a single line.</summary>
    private static CssLength? GridSpan(List<string> tokens)
    {
        var text = CssValues.Lower(string.Join(' ', tokens));
        var parts = text.Split('/', StringSplitOptions.TrimEntries);
        static int? Span(string part) => part.StartsWith("span ", StringComparison.Ordinal) && int.TryParse(part[5..].Trim(), out var n) && n is >= 1 and <= 1000 ? n : null;
        if (parts.Length == 1)
        {
            return parts[0] == "auto" || int.TryParse(parts[0], out _) ? new CssLength(1, CssUnit.Number)
                : Span(parts[0]) is { } span ? new CssLength(span, CssUnit.Number) : null;
        }

        if (parts.Length != 2)
        {
            return null;
        }

        if (Span(parts[1]) is { } after)
        {
            return new CssLength(after, CssUnit.Number);
        }

        return int.TryParse(parts[0], out var from) && int.TryParse(parts[1], out var to) && to > from
            ? new CssLength(Math.Min(to - from, 1000), CssUnit.Number)
            : new CssLength(1, CssUnit.Number);
    }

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
        ["flex"] = [CssProperty.FlexGrow, CssProperty.FlexShrink, CssProperty.FlexBasis],
        ["flex-flow"] = [CssProperty.FlexDirection, CssProperty.FlexWrap],
        ["gap"] = [CssProperty.RowGap, CssProperty.ColumnGap],
        ["grid-gap"] = [CssProperty.RowGap, CssProperty.ColumnGap],
        ["grid-row-gap"] = [CssProperty.RowGap],
        ["grid-column-gap"] = [CssProperty.ColumnGap],
        ["inset"] = [CssProperty.Top, CssProperty.Right, CssProperty.Bottom, CssProperty.Left],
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
            "flex" => Flex(tokens),
            "flex-flow" => FlexFlow(tokens),
            "gap" or "grid-gap" => Gap(tokens.Take(1).ToList()) is { } row && Gap(tokens.Count > 1 ? tokens.Skip(1).Take(1).ToList() : tokens.Take(1).ToList()) is { } column && tokens.Count <= 2
                ? [(CssProperty.RowGap, row), (CssProperty.ColumnGap, column)] : null,
            "grid-row-gap" or "grid-column-gap" => Gap(tokens) is { } one ? [(properties[0], one)] : null,
            "inset" => Box(properties, tokens),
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

    /// <summary><c>flex</c>: <c>none</c>, <c>auto</c>, or grow, shrink and basis in any of their usual forms (CSS Flexbox 1, 7.2).</summary>
    private static List<(CssProperty, object)>? Flex(List<string> tokens)
    {
        static (CssProperty, object)[] Of(double grow, double shrink, CssLength basis) =>
            [(CssProperty.FlexGrow, new CssLength(grow, CssUnit.Number)), (CssProperty.FlexShrink, new CssLength(shrink, CssUnit.Number)), (CssProperty.FlexBasis, basis)];
        if (tokens.Count == 1 && CssValues.Lower(tokens[0]) is "none" or "auto")
        {
            return [.. Of(CssValues.Lower(tokens[0]) == "auto" ? 1 : 0, CssValues.Lower(tokens[0]) == "auto" ? 1 : 0, CssLength.Auto)];
        }

        var numbers = new List<double>();
        CssLength? basis = null;
        foreach (var token in tokens)
        {
            if (CssValues.TryNumber(token, out var n) && n >= 0 && numbers.Count < 2 && basis is null)
            {
                numbers.Add(n);
            }
            else if (basis is null && (Length([token], percent: true, negative: false, auto: true) is { } b))
            {
                basis = b;
            }
            else
            {
                return null;
            }
        }

        // flex: 1 means 1 1 0%; a basis alone means 1 1 basis.
        return numbers.Count == 0 ? [.. Of(1, 1, basis ?? CssLength.Auto)]
            : [.. Of(numbers[0], numbers.Count > 1 ? numbers[1] : 1, basis ?? new CssLength(0, CssUnit.Percent))];
    }

    private static List<(CssProperty, object)>? FlexFlow(List<string> tokens)
    {
        object? direction = null, wrap = null;
        foreach (var token in tokens)
        {
            if (direction is null && Keyword("row", "row-reverse", "column", "column-reverse")([token]) is { } d)
            {
                direction = d;
            }
            else if (wrap is null && Keyword("nowrap", "wrap", "wrap-reverse")([token]) is { } w)
            {
                wrap = w;
            }
            else
            {
                return null;
            }
        }

        return [(CssProperty.FlexDirection, direction ?? "row"), (CssProperty.FlexWrap, wrap ?? "nowrap")];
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
        initial[(int)CssProperty.Float] = "none";
        initial[(int)CssProperty.Clear] = "none";
        initial[(int)CssProperty.Position] = "static";
        for (var p = CssProperty.Top; p <= CssProperty.Left; p++)
        {
            initial[(int)p] = CssLength.Auto;
        }

        initial[(int)CssProperty.FlexDirection] = "row";
        initial[(int)CssProperty.FlexWrap] = "nowrap";
        initial[(int)CssProperty.FlexGrow] = new CssLength(0, CssUnit.Number);
        initial[(int)CssProperty.FlexShrink] = new CssLength(1, CssUnit.Number);
        initial[(int)CssProperty.FlexBasis] = CssLength.Auto;
        initial[(int)CssProperty.JustifyContent] = "normal";
        initial[(int)CssProperty.AlignItems] = "normal";
        initial[(int)CssProperty.RowGap] = CssLength.Points(0);
        initial[(int)CssProperty.ColumnGap] = CssLength.Points(0);
        initial[(int)CssProperty.GridTemplateColumns] = Array.Empty<CssLength>();
        initial[(int)CssProperty.GridColumn] = new CssLength(1, CssUnit.Number);
        for (var p = CssProperty.MinWidth; p <= CssProperty.MaxHeight; p++)
        {
            initial[(int)p] = CssLength.Auto;
        }

        initial[(int)CssProperty.AlignSelf] = "auto";

        return initial;
    }
}
