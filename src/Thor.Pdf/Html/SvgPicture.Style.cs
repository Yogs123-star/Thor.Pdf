// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using Thor.Pdf.Drawing;

namespace Thor.Pdf.Html;

/// <summary>
/// The painting properties of an SVG element (SVG 2, 13): inherited from its parent unless it sets them, but for
/// <c>opacity</c>, which multiplies down the tree. Paints are kept as written, keywords in lower case.
/// </summary>
internal sealed record SvgStyle(
    string Fill, double FillOpacity, bool EvenOdd, string Stroke, double StrokeOpacity, double StrokeWidth,
    PdfLineCap Cap, PdfLineJoin Join, double MiterLimit, double[]? Dash, double DashOffset, PdfColor Color, bool Visible,
    double Opacity, IReadOnlyList<string> FontFamily, double FontSize, int FontWeight, string FontStyle, string TextAnchor)
{
    /// <summary>The initial style: <paramref name="color"/> for currentColor, the font of the element the drawing is in, its size in pixels.</summary>
    public static SvgStyle Initial(PdfColor color, IReadOnlyList<string> fontFamily, double fontSize, int fontWeight, string fontStyle) =>
        new("black", 1, false, "none", 1, 1, PdfLineCap.Butt, PdfLineJoin.Miter, 4, null, 0, color, true, 1, fontFamily, fontSize, fontWeight, fontStyle, "start");

    /// <summary>This style with the properties <paramref name="declarations"/> sets that are valid.</summary>
    public SvgStyle With(Dictionary<string, string> declarations)
    {
        if (declarations.Count == 0)
        {
            return this;
        }

        var style = this;
        foreach (var (name, value) in declarations)
        {
            if (value == "inherit")
            {
                continue;
            }

            style = name switch
            {
                "fill" when IsPaint(value) => style with { Fill = value },
                "stroke" when IsPaint(value) => style with { Stroke = value },
                "fill-opacity" when Fraction(value) is { } opacity => style with { FillOpacity = opacity },
                "stroke-opacity" when Fraction(value) is { } opacity => style with { StrokeOpacity = opacity },
                "opacity" when Fraction(value) is { } opacity => style with { Opacity = Opacity * opacity },
                "fill-rule" when value is "nonzero" or "evenodd" => style with { EvenOdd = value == "evenodd" },
                "stroke-width" when SvgPicture.Length(value, double.NaN, double.NaN) is >= 0 and var width && double.IsFinite(width) =>
                    style with { StrokeWidth = width },
                "stroke-linecap" when value is "butt" or "round" or "square" =>
                    style with { Cap = value == "butt" ? PdfLineCap.Butt : value == "round" ? PdfLineCap.Round : PdfLineCap.Square },
                "stroke-linejoin" when value is "miter" or "miter-clip" or "arcs" or "round" or "bevel" =>
                    style with { Join = value == "round" ? PdfLineJoin.Round : value == "bevel" ? PdfLineJoin.Bevel : PdfLineJoin.Miter },
                "stroke-miterlimit" when double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var limit) && limit >= 1 && limit <= 1e6 =>
                    style with { MiterLimit = limit },
                "stroke-dasharray" => style with { Dash = DashArray(value) },
                "stroke-dashoffset" when SvgPicture.Length(value, double.NaN, double.NaN) is var offset && double.IsFinite(offset) =>
                    style with { DashOffset = offset },
                "color" when value == "currentcolor" => style,
                "color" when CssValues.ParseColor(value) is PdfColor color => style with { Color = color },
                "visibility" when value is "visible" or "hidden" or "collapse" => style with { Visible = value == "visible" },
                "font-family" when CssProperties.Expand("font-family", value) is [(_, string[] families)] => style with { FontFamily = families },
                "font-size" when Size(value) is { } size => style with { FontSize = size },
                "font-weight" when Weight(value) is { } weight => style with { FontWeight = weight },
                "font-style" when value is "normal" or "italic" or "oblique" => style with { FontStyle = value },
                "text-anchor" when value is "start" or "middle" or "end" => style with { TextAnchor = value },
                "writing-mode" when value is "horizontal-tb" or "lr" or "lr-tb" or "rl" or "rl-tb" => style with { Vertical = false },
                "writing-mode" when value is "vertical-rl" or "vertical-lr" or "tb" or "tb-rl" or "sideways-rl" =>
                    style with { Vertical = true, Sideways = value == "sideways-rl" },
                "text-orientation" when value is "mixed" or "upright" or "sideways" or "sideways-right" => style with { TextOrientation = value == "sideways-right" ? "sideways" : value },
                _ => style,
            };
        }

        // After the loop, so that an em is the element's own font size whichever is written first.
        if (declarations.TryGetValue("letter-spacing", out var spacing) && Spacing(spacing, style.FontSize) is { } letterSpacing)
        {
            style = style with { LetterSpacing = letterSpacing };
        }

        if (declarations.TryGetValue("word-spacing", out var words) && Spacing(words, style.FontSize) is { } wordSpacing)
        {
            style = style with { WordSpacing = wordSpacing };
        }

        return style;
    }

    /// <summary>Whether text runs down (a vertical <c>writing-mode</c>), its lines' glyphs turned a quarter clockwise.</summary>
    public bool Vertical { get; init; }

    /// <summary>Whether every glyph of vertical text is turned (<c>sideways-rl</c>), whatever its text orientation.</summary>
    public bool Sideways { get; init; }

    /// <summary>How the glyphs of vertical text stand: <c>mixed</c>, <c>upright</c> or <c>sideways</c>.</summary>
    public string TextOrientation { get; init; } = "mixed";

    /// <summary>The space added after each glyph, in user units: <c>normal</c> is none; inherited as computed.</summary>
    public double LetterSpacing { get; init; }

    /// <summary>The space added after each space, in user units: <c>normal</c> is none; inherited as computed.</summary>
    public double WordSpacing { get; init; }

    // A letter-spacing in user units, an em being the font size; null when it is not one.
    private static double? Spacing(string value, double fontSize)
    {
        var spacing = value switch
        {
            "normal" => 0,
            _ when value.EndsWith("em", StringComparison.Ordinal) && !value.EndsWith("rem", StringComparison.Ordinal) =>
                SvgPicture.Length(value[..^2], double.NaN, double.NaN) * fontSize,
            _ => SvgPicture.Length(value, double.NaN, double.NaN),
        };
        return double.IsFinite(spacing) && Math.Abs(spacing) <= 1e6 ? spacing : null;
    }

    // A font size in pixels, an em or a percentage being the parent's; keywords as CSS gives them for a 16 pixel medium.
    private double? Size(string value)
    {
        var size = value switch
        {
            "xx-small" => 9, "x-small" => 10, "small" => 13, "medium" => 16, "large" => 18, "x-large" => 24, "xx-large" => 32,
            "larger" => FontSize * 1.2, "smaller" => FontSize / 1.2,
            _ when value.EndsWith("em", StringComparison.Ordinal) && !value.EndsWith("rem", StringComparison.Ordinal) =>
                SvgPicture.Length(value[..^2], double.NaN, double.NaN) * FontSize,
            _ => SvgPicture.Length(value, FontSize, double.NaN),
        };
        return size > 0 && size <= 1e6 ? size : null;
    }

    // A font weight from 1 to 1000; bolder and lighter as CSS Fonts 4, 2.2 gives them.
    private int? Weight(string value) => value switch
    {
        "normal" => 400,
        "bold" => 700,
        "bolder" => FontWeight switch { < 350 => 400, < 550 => 700, < 900 => 900, _ => FontWeight },
        "lighter" => FontWeight switch { < 100 => FontWeight, < 550 => 100, < 750 => 400, _ => 700 },
        _ => double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var weight) && weight is >= 1 and <= 1000 ? (int)Math.Round(weight) : null,
    };

    // An invalid paint is ignored, the inherited one kept.
    private static bool IsPaint(string value) =>
        value is "none" or "currentcolor" || value.StartsWith("url(", StringComparison.OrdinalIgnoreCase) || CssValues.ParseColor(value) is not null;

    // A number from 0 to 1, or a percentage, clamped.
    private static double? Fraction(string value)
    {
        var percent = value.EndsWith('%');
        return double.TryParse(percent ? value[..^1] : value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number)
            ? Math.Clamp(percent ? number / 100 : number, 0, 1)
            : null;
    }

    // The dashes and gaps, repeated once when their count is odd; null (a solid line) for none, or when one is negative or all are 0.
    private static double[]? DashArray(string value)
    {
        if (value == "none")
        {
            return null;
        }

        var lengths = new List<double>();
        foreach (var item in value.Split([',', ' ', '\t', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries))
        {
            var length = SvgPicture.Length(item, double.NaN, double.NaN);
            if (!(length >= 0 && length <= 1e9) || lengths.Count >= 64)
            {
                return null;
            }

            lengths.Add(length);
        }

        if (lengths.Count == 0 || lengths.All(length => length == 0))
        {
            return null;
        }

        return lengths.Count % 2 == 1 ? [.. lengths, .. lengths] : [.. lengths];
    }
}

/// <summary>The properties an SVG element sets, from its presentation attributes and its <c>style</c> attribute.</summary>
internal sealed partial class SvgPicture
{
    private static readonly HashSet<string> Properties =
    [
        "fill", "fill-opacity", "fill-rule", "stroke", "stroke-opacity", "stroke-width", "stroke-linecap", "stroke-linejoin",
        "stroke-miterlimit", "stroke-dasharray", "stroke-dashoffset", "color", "visibility", "display", "opacity", "mix-blend-mode", "stop-color",
        "stop-opacity", "font-family", "font-size", "font-weight", "font-style", "text-anchor", "letter-spacing", "word-spacing", "clip-path", "clip-rule", "mask",
        "filter", "flood-color", "flood-opacity", "writing-mode", "text-orientation", "color-interpolation-filters",
    ];

    /// <summary>
    /// The properties <paramref name="element"/> sets, by name: its presentation attributes, then the declarations of its
    /// <c>style</c> attribute, which win; values trimmed, keywords to be compared in lower case.
    /// </summary>
    private Dictionary<string, string> Declarations(HtmlElement element)
    {
        var declarations = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var attribute in element.Attributes)
        {
            if (Properties.Contains(attribute.Name))
            {
                declarations[attribute.Name] = Value(attribute.Value);
            }
        }

        // Style sheet rules come over presentation attributes, the style attribute over both (SVG 2, 6.2).
        if (_sheet.Count > 0)
        {
            foreach (var (name, value) in SheetValues(element))
            {
                declarations[name] = value;
            }
        }

        if (element.GetAttribute("style") is { } style)
        {
            foreach (var declaration in style.Split(';'))
            {
                var colon = declaration.IndexOf(':', StringComparison.Ordinal);
                var name = colon < 0 ? string.Empty : declaration[..colon].Trim().ToLowerInvariant();
                if (Properties.Contains(name))
                {
                    var value = declaration[(colon + 1)..];
                    var important = value.IndexOf("!important", StringComparison.OrdinalIgnoreCase);
                    declarations[name] = Value(important < 0 ? value : value[..important]);
                }
            }
        }

        return declarations;
    }

    /// <summary>
    /// The rules of the <c>style</c> elements of the tree the drawing is in (the HTML page's too, for a drawing written
    /// in it): each selector, its place, and its declarations of the properties read here.
    /// </summary>
    // shortcut: at-rules (@media and the like) are skipped whole, and !important only orders a sheet's own declarations.
    private static List<(CssSelector Selector, int Order, bool Important, string Name, string Value)> ReadSheet(HtmlElement root)
    {
        var top = root;
        while (top.Parent is { } parent)
        {
            top = parent;
        }

        var rules = new List<(CssSelector, int, bool, string, string)>();
        var order = 0;
        foreach (var style in top.Descendants().Where(element => element.Name == "style"))
        {
            var text = System.Text.RegularExpressions.Regex.Replace(style.TextContent, @"/\*.*?\*/", " ", System.Text.RegularExpressions.RegexOptions.Singleline, TimeSpan.FromSeconds(1));
            var depth = 0;
            var start = 0;
            for (var i = 0; i < text.Length; i++)
            {
                if (text[i] == '{')
                {
                    depth++;
                }
                else if (text[i] == '}' && --depth <= 0)
                {
                    depth = 0;
                    var block = text[start..i];
                    start = i + 1;
                    var open = block.IndexOf('{', StringComparison.Ordinal);
                    var prelude = open < 0 ? string.Empty : block[..open].Trim();
                    if (prelude.Length == 0 || prelude.StartsWith('@') || CssSelector.ParseList(prelude) is not { } selectors)
                    {
                        continue;
                    }

                    foreach (var declaration in block[(open + 1)..].Split(';'))
                    {
                        var colon = declaration.IndexOf(':', StringComparison.Ordinal);
                        var name = colon < 0 ? string.Empty : declaration[..colon].Trim().ToLowerInvariant();
                        if (!Properties.Contains(name))
                        {
                            continue;
                        }

                        var value = declaration[(colon + 1)..];
                        var important = value.IndexOf("!important", StringComparison.OrdinalIgnoreCase);
                        foreach (var selector in selectors)
                        {
                            rules.Add((selector, order++, important >= 0, name, Value(important < 0 ? value : value[..important])));
                        }
                    }
                }
            }
        }

        return rules;
    }

    /// <summary>The values the style sheet rules give <paramref name="element"/>, in cascade order: the last of a property wins.</summary>
    private List<(string Name, string Value)> SheetValues(HtmlElement element)
    {
        if (!_sheetCache.TryGetValue(element, out var values))
        {
            values = [.. _sheet.Where(rule => rule.Selector.Matches(element))
                .OrderBy(rule => rule.Important).ThenBy(rule => rule.Selector.Specificity).ThenBy(rule => rule.Order)
                .Select(rule => (rule.Name, rule.Value))];
            _sheetCache[element] = values;
        }

        return values;
    }

    // A url() keeps its case, ids being case-sensitive.
    private static string Value(string value)
    {
        var trimmed = value.Trim();
        return trimmed.StartsWith("url(", StringComparison.OrdinalIgnoreCase) ? trimmed : trimmed.ToLowerInvariant();
    }
}
