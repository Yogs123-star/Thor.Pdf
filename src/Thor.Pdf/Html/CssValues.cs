// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using Thor.Pdf.Drawing;

namespace Thor.Pdf.Html;

/// <summary>The unit of a <see cref="CssLength"/>.</summary>
internal enum CssUnit
{
    /// <summary>Points, the PDF unit; every absolute unit is converted to it.</summary>
    Point,

    /// <summary>A percentage of a length only the layout knows (the containing block's width).</summary>
    Percent,

    /// <summary>Times the element's font size; only in specified values.</summary>
    Em,

    /// <summary>Times the root element's font size; only in specified values.</summary>
    Rem,

    /// <summary>A plain number: a line height that is a multiple of the font size.</summary>
    Number,

    /// <summary>The keyword <c>auto</c>.</summary>
    Auto,
}

/// <summary>A CSS length, percentage, number or <c>auto</c>.</summary>
/// <param name="Value">The number; 0 for <c>auto</c>.</param>
/// <param name="Unit">The unit.</param>
internal readonly record struct CssLength(double Value, CssUnit Unit)
{
    /// <summary>The keyword <c>auto</c>.</summary>
    public static CssLength Auto { get; } = new(0, CssUnit.Auto);

    /// <summary>A length in points.</summary>
    /// <param name="points">The length.</param>
    /// <returns>The length.</returns>
    public static CssLength Points(double points) => new(points, CssUnit.Point);
}

/// <summary>The lines of <c>text-decoration</c>.</summary>
[Flags]
internal enum CssTextDecoration
{
    /// <summary>No line.</summary>
    None = 0,

    /// <summary>A line under the text.</summary>
    Underline = 1,

    /// <summary>A line over the text.</summary>
    Overline = 2,

    /// <summary>A line through the text.</summary>
    LineThrough = 4,
}

/// <summary>The four sides of a box, in the order CSS writes them.</summary>
/// <typeparam name="T">The value of a side.</typeparam>
internal readonly record struct CssSides<T>(T Top, T Right, T Bottom, T Left);

/// <summary>Reading of CSS component values: numbers, lengths, colours (CSS Values 4, CSS Color 4).</summary>
internal static class CssValues
{
    /// <summary>The keyword <c>transparent</c>: no colour is painted.</summary>
    public const string Transparent = "transparent";

    /// <summary>The keyword <c>currentcolor</c>: the element's <c>color</c>.</summary>
    public const string CurrentColor = "currentcolor";

    // Computed lengths are kept in a range a PDF can hold: nested em values must not overflow to infinity.
    private const double MaxPoints = 1e7;

    private static readonly Dictionary<string, PdfColor> NamedColors = ReadNamedColors();

    public static bool IsSpace(char c) => c is ' ' or '\t' or '\n' or '\r' or '\f';

    public static string Lower(string text) => HtmlTokenizer.AsciiLower(text);

    public static double Clamp(double points) => Math.Clamp(points, -MaxPoints, MaxPoints);

    /// <summary>
    /// Splits a value into its components: words, quoted strings and whole functions, with each <c>,</c> and
    /// <c>/</c> a component of its own.
    /// </summary>
    public static List<string> Split(string value)
    {
        var parts = new List<string>();
        var i = 0;
        while (i < value.Length)
        {
            var c = value[i];
            if (IsSpace(c))
            {
                i++;
            }
            else if (c is ',' or '/')
            {
                parts.Add(c.ToString());
                i++;
            }
            else
            {
                var start = i;
                var depth = 0;
                while (i < value.Length && (depth > 0 || (!IsSpace(value[i]) && value[i] is not ',' and not '/')))
                {
                    c = value[i];
                    if (c is '"' or '\'')
                    {
                        i = CssParser.SkipString(value, i);
                        continue;
                    }

                    if (c == '(')
                    {
                        depth++;
                    }
                    else if (c == ')' && depth > 0)
                    {
                        depth--;
                    }

                    i++;
                }

                parts.Add(value[start..i]);
            }
        }

        return parts;
    }

    /// <summary>Reads a number with an optional unit (or <c>%</c>) that follows it directly.</summary>
    public static bool TryDimension(string token, out double number, out string unit)
    {
        number = 0;
        unit = string.Empty;
        var i = 0;
        if (i < token.Length && token[i] is '+' or '-')
        {
            i++;
        }

        var digits = SkipDigits(token, ref i);
        if (i + 1 < token.Length && token[i] == '.' && char.IsAsciiDigit(token[i + 1]))
        {
            i++;
            digits += SkipDigits(token, ref i);
        }

        if (digits == 0)
        {
            return false;
        }

        if (i < token.Length && token[i] is 'e' or 'E')
        {
            var j = i + 1;
            if (j < token.Length && token[j] is '+' or '-')
            {
                j++;
            }

            if (j < token.Length && char.IsAsciiDigit(token[j]))
            {
                i = j;
                SkipDigits(token, ref i);
            }
        }

        if (!double.TryParse(token.AsSpan(0, i), NumberStyles.Float, CultureInfo.InvariantCulture, out number) ||
            !double.IsFinite(number))
        {
            return false;
        }

        unit = Lower(token[i..]);
        return unit.Length == 0 || unit == "%" || unit.All(char.IsAsciiLetter);
    }

    /// <summary>Reads a plain number.</summary>
    public static bool TryNumber(string token, out double number) =>
        TryDimension(token, out number, out var unit) && unit.Length == 0;

    /// <summary>
    /// Reads a length, with absolute units converted to points; a percentage only when allowed, and a bare zero.
    /// </summary>
    public static bool TryLength(string token, bool percentAllowed, out CssLength length)
    {
        length = default;
        if (!TryDimension(token, out var number, out var unit))
        {
            return false;
        }

        double? points = unit switch
        {
            "pt" => number,
            "px" => number * 0.75,
            "pc" => number * 12,
            "in" => number * 72,
            "cm" => number * 72 / 2.54,
            "mm" => number * 72 / 25.4,
            "q" => number * 72 / 101.6,
            "" when number == 0 => 0,
            _ => null,
        };

        if (points is { } value)
        {
            length = CssLength.Points(Clamp(value));
            return true;
        }

        length = unit switch
        {
            "em" => new CssLength(number, CssUnit.Em),
            "rem" => new CssLength(number, CssUnit.Rem),
            "%" when percentAllowed => new CssLength(number, CssUnit.Percent),
            _ => default,
        };

        return unit is "em" or "rem" || (unit == "%" && percentAllowed);
    }

    /// <summary>
    /// Reads a colour: a <see cref="PdfColor"/>, or the keyword <see cref="Transparent"/> or <see cref="CurrentColor"/>.
    /// </summary>
    /// <returns>The colour, or null when the token is not one.</returns>
    public static object? ParseColor(string token)
    {
        var lower = Lower(token);
        if (lower is Transparent or CurrentColor)
        {
            return lower;
        }

        if (NamedColors.TryGetValue(lower, out var named))
        {
            return named;
        }

        if (lower.StartsWith('#'))
        {
            return ParseHex(lower[1..]);
        }

        var open = lower.IndexOf('(', StringComparison.Ordinal);
        if (open < 0 || !lower.EndsWith(')'))
        {
            return null;
        }

        var name = lower[..open];
        var arguments = Split(lower[(open + 1)..^1]);
        return name switch
        {
            "rgb" or "rgba" => ParseFunction(arguments, Rgb),
            "hsl" or "hsla" => ParseFunction(arguments, Hsl),
            _ => null,
        };
    }

    private static int SkipDigits(string text, ref int i)
    {
        var start = i;
        while (i < text.Length && char.IsAsciiDigit(text[i]))
        {
            i++;
        }

        return i - start;
    }

    private static object? ParseHex(string hex)
    {
        if (hex.Length is not (3 or 4 or 6 or 8) || !hex.All(char.IsAsciiHexDigit))
        {
            return null;
        }

        var shortForm = hex.Length < 6;
        int Channel(int index) => shortForm
            ? Convert.ToInt32(new string(hex[index], 2), 16)
            : Convert.ToInt32(hex.Substring(index * 2, 2), 16);

        var hasAlpha = hex.Length is 4 or 8;
        return Opaque(Channel(0) / 255.0, Channel(1) / 255.0, Channel(2) / 255.0, hasAlpha ? Channel(3) / 255.0 : 1);
    }

    // The arguments, comma-separated (legacy) or space-separated with "/ alpha", are three channels and an alpha.
    private static object? ParseFunction(List<string> arguments, Func<string[], object?> channels)
    {
        var values = arguments.Where(a => a != ",").ToList();
        var commas = arguments.Count(a => a == ",");
        string alpha = "1";
        if (commas > 0)
        {
            if (commas != values.Count - 1 || values.Count is not (3 or 4) || arguments.Contains("/"))
            {
                return null;
            }
        }
        else
        {
            var slash = values.IndexOf("/");
            if (slash >= 0)
            {
                if (slash != 3 || values.Count != 5)
                {
                    return null;
                }

                values.RemoveAt(3);
            }
            else if (values.Count != 3)
            {
                return null;
            }
        }

        if (values.Count == 4)
        {
            alpha = values[3];
        }

        if (!TryDimension(alpha, out var a, out var unit) || unit is not ("" or "%"))
        {
            return null;
        }

        var color = channels([values[0], values[1], values[2]]);
        if (color is not PdfColor opaque)
        {
            return null;
        }

        return Math.Clamp(unit == "%" ? a / 100 : a, 0, 1) == 0 ? Transparent : opaque;
    }

    private static object? Rgb(string[] channels)
    {
        var rgb = new double[3];
        for (var i = 0; i < 3; i++)
        {
            if (!TryDimension(channels[i], out var value, out var unit) || unit is not ("" or "%"))
            {
                return null;
            }

            rgb[i] = Math.Clamp(unit == "%" ? value / 100 : value / 255, 0, 1);
        }

        return PdfColor.Rgb(rgb[0], rgb[1], rgb[2]);
    }

    private static object? Hsl(string[] channels)
    {
        if (!TryDimension(channels[0], out var hue, out var hueUnit) ||
            !TryDimension(channels[1], out var saturation, out var sUnit) ||
            !TryDimension(channels[2], out var lightness, out var lUnit) ||
            sUnit is not ("%" or "") || lUnit is not ("%" or ""))
        {
            return null;
        }

        hue = hueUnit switch
        {
            "" or "deg" => hue,
            "turn" => hue * 360,
            "rad" => hue * 180 / Math.PI,
            "grad" => hue * 0.9,
            _ => double.NaN,
        };

        if (double.IsNaN(hue))
        {
            return null;
        }

        // CSS Color 4, 7.1: the reference conversion from HSL to sRGB.
        var s = Math.Clamp(saturation / 100, 0, 1);
        var l = Math.Clamp(lightness / 100, 0, 1);
        hue = ((hue % 360) + 360) % 360;
        double F(int n)
        {
            var k = (n + (hue / 30)) % 12;
            return Math.Clamp(l - (s * Math.Min(l, 1 - l) * Math.Max(-1, Math.Min(k - 3, Math.Min(9 - k, 1)))), 0, 1);
        }

        return PdfColor.Rgb(F(0), F(8), F(4));
    }

    // shortcut: any alpha above zero paints opaque; transparency groups would come with a later lot if needed.
    private static object Opaque(double red, double green, double blue, double alpha) =>
        alpha == 0 ? Transparent : PdfColor.Rgb(red, green, blue);

    // CSS Color 4, 6.1: the named colours.
    private static Dictionary<string, PdfColor> ReadNamedColors()
    {
        const string Table =
            "aliceblue f0f8ff antiquewhite faebd7 aqua 00ffff aquamarine 7fffd4 azure f0ffff beige f5f5dc bisque ffe4c4 " +
            "black 000000 blanchedalmond ffebcd blue 0000ff blueviolet 8a2be2 brown a52a2a burlywood deb887 " +
            "cadetblue 5f9ea0 chartreuse 7fff00 chocolate d2691e coral ff7f50 cornflowerblue 6495ed cornsilk fff8dc " +
            "crimson dc143c cyan 00ffff darkblue 00008b darkcyan 008b8b darkgoldenrod b8860b darkgray a9a9a9 " +
            "darkgreen 006400 darkgrey a9a9a9 darkkhaki bdb76b darkmagenta 8b008b darkolivegreen 556b2f " +
            "darkorange ff8c00 darkorchid 9932cc darkred 8b0000 darksalmon e9967a darkseagreen 8fbc8f " +
            "darkslateblue 483d8b darkslategray 2f4f4f darkslategrey 2f4f4f darkturquoise 00ced1 darkviolet 9400d3 " +
            "deeppink ff1493 deepskyblue 00bfff dimgray 696969 dimgrey 696969 dodgerblue 1e90ff firebrick b22222 " +
            "floralwhite fffaf0 forestgreen 228b22 fuchsia ff00ff gainsboro dcdcdc ghostwhite f8f8ff gold ffd700 " +
            "goldenrod daa520 gray 808080 green 008000 greenyellow adff2f grey 808080 honeydew f0fff0 hotpink ff69b4 " +
            "indianred cd5c5c indigo 4b0082 ivory fffff0 khaki f0e68c lavender e6e6fa lavenderblush fff0f5 " +
            "lawngreen 7cfc00 lemonchiffon fffacd lightblue add8e6 lightcoral f08080 lightcyan e0ffff " +
            "lightgoldenrodyellow fafad2 lightgray d3d3d3 lightgreen 90ee90 lightgrey d3d3d3 lightpink ffb6c1 " +
            "lightsalmon ffa07a lightseagreen 20b2aa lightskyblue 87cefa lightslategray 778899 lightslategrey 778899 " +
            "lightsteelblue b0c4de lightyellow ffffe0 lime 00ff00 limegreen 32cd32 linen faf0e6 magenta ff00ff " +
            "maroon 800000 mediumaquamarine 66cdaa mediumblue 0000cd mediumorchid ba55d3 mediumpurple 9370db " +
            "mediumseagreen 3cb371 mediumslateblue 7b68ee mediumspringgreen 00fa9a mediumturquoise 48d1cc " +
            "mediumvioletred c71585 midnightblue 191970 mintcream f5fffa mistyrose ffe4e1 moccasin ffe4b5 " +
            "navajowhite ffdead navy 000080 oldlace fdf5e6 olive 808000 olivedrab 6b8e23 orange ffa500 " +
            "orangered ff4500 orchid da70d6 palegoldenrod eee8aa palegreen 98fb98 paleturquoise afeeee " +
            "palevioletred db7093 papayawhip ffefd5 peachpuff ffdab9 peru cd853f pink ffc0cb plum dda0dd " +
            "powderblue b0e0e6 purple 800080 rebeccapurple 663399 red ff0000 rosybrown bc8f8f royalblue 4169e1 " +
            "saddlebrown 8b4513 salmon fa8072 sandybrown f4a460 seagreen 2e8b57 seashell fff5ee sienna a0522d " +
            "silver c0c0c0 skyblue 87ceeb slateblue 6a5acd slategray 708090 slategrey 708090 snow fffafa " +
            "springgreen 00ff7f steelblue 4682b4 tan d2b48c teal 008080 thistle d8bfd8 tomato ff6347 " +
            "turquoise 40e0d0 violet ee82ee wheat f5deb3 white ffffff whitesmoke f5f5f5 yellow ffff00 yellowgreen 9acd32";

        var words = Table.Split(' ');
        var colors = new Dictionary<string, PdfColor>(words.Length / 2, StringComparer.Ordinal);
        for (var i = 0; i < words.Length; i += 2)
        {
            colors.Add(words[i], (PdfColor)ParseHex(words[i + 1])!);
        }

        return colors;
    }

    internal static int NamedColorCount => NamedColors.Count;
}
