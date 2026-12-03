// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Text;

namespace Thor.Pdf.Html;

/// <summary>
/// Decodes character references (HTML Living Standard, 13.2.5.72 to 13.2.5.80): numeric ones, and the named ones of
/// HTML 4 (Latin-1, symbols, Greek, typography) plus <c>&amp;apos;</c>. A name outside that set is left as written.
/// </summary>
internal static class HtmlEntities
{
    // shortcut: the HTML 4 names instead of the 2,231 of the living standard; add names when real pages need them.
    internal static readonly string[] Latin1Names =
    [
        "nbsp", "iexcl", "cent", "pound", "curren", "yen", "brvbar", "sect", "uml", "copy", "ordf", "laquo", "not", "shy",
        "reg", "macr", "deg", "plusmn", "sup2", "sup3", "acute", "micro", "para", "middot", "cedil", "sup1", "ordm",
        "raquo", "frac14", "frac12", "frac34", "iquest", "Agrave", "Aacute", "Acirc", "Atilde", "Auml", "Aring", "AElig",
        "Ccedil", "Egrave", "Eacute", "Ecirc", "Euml", "Igrave", "Iacute", "Icirc", "Iuml", "ETH", "Ntilde", "Ograve",
        "Oacute", "Ocirc", "Otilde", "Ouml", "times", "Oslash", "Ugrave", "Uacute", "Ucirc", "Uuml", "Yacute", "THORN",
        "szlig", "agrave", "aacute", "acirc", "atilde", "auml", "aring", "aelig", "ccedil", "egrave", "eacute", "ecirc",
        "euml", "igrave", "iacute", "icirc", "iuml", "eth", "ntilde", "ograve", "oacute", "ocirc", "otilde", "ouml",
        "divide", "oslash", "ugrave", "uacute", "ucirc", "uuml", "yacute", "thorn", "yuml",
    ];

    private static readonly string[] GreekNames =
    [
        "Alpha", "Beta", "Gamma", "Delta", "Epsilon", "Zeta", "Eta", "Theta", "Iota", "Kappa", "Lambda", "Mu", "Nu", "Xi",
        "Omicron", "Pi", "Rho", "", "Sigma", "Tau", "Upsilon", "Phi", "Chi", "Psi", "Omega",
    ];

    private static readonly (string Name, int Code)[] OtherNames =
    [
        ("quot", 0x22), ("amp", 0x26), ("apos", 0x27), ("lt", 0x3C), ("gt", 0x3E), ("OElig", 0x152), ("oelig", 0x153),
        ("Scaron", 0x160), ("scaron", 0x161), ("Yuml", 0x178), ("fnof", 0x192), ("circ", 0x2C6), ("tilde", 0x2DC),
        ("thetasym", 0x3D1), ("upsih", 0x3D2), ("piv", 0x3D6), ("ensp", 0x2002), ("emsp", 0x2003), ("thinsp", 0x2009),
        ("zwnj", 0x200C), ("zwj", 0x200D), ("lrm", 0x200E), ("rlm", 0x200F), ("ndash", 0x2013), ("mdash", 0x2014),
        ("lsquo", 0x2018), ("rsquo", 0x2019), ("sbquo", 0x201A), ("ldquo", 0x201C), ("rdquo", 0x201D), ("bdquo", 0x201E),
        ("dagger", 0x2020), ("Dagger", 0x2021), ("bull", 0x2022), ("hellip", 0x2026), ("permil", 0x2030),
        ("prime", 0x2032), ("Prime", 0x2033), ("lsaquo", 0x2039), ("rsaquo", 0x203A), ("oline", 0x203E),
        ("frasl", 0x2044), ("euro", 0x20AC), ("image", 0x2111), ("weierp", 0x2118), ("real", 0x211C), ("trade", 0x2122),
        ("alefsym", 0x2135), ("larr", 0x2190), ("uarr", 0x2191), ("rarr", 0x2192), ("darr", 0x2193), ("harr", 0x2194),
        ("crarr", 0x21B5), ("lArr", 0x21D0), ("uArr", 0x21D1), ("rArr", 0x21D2), ("dArr", 0x21D3), ("hArr", 0x21D4),
        ("forall", 0x2200), ("part", 0x2202), ("exist", 0x2203), ("empty", 0x2205), ("nabla", 0x2207), ("isin", 0x2208),
        ("notin", 0x2209), ("ni", 0x220B), ("prod", 0x220F), ("sum", 0x2211), ("minus", 0x2212), ("lowast", 0x2217),
        ("radic", 0x221A), ("prop", 0x221D), ("infin", 0x221E), ("ang", 0x2220), ("and", 0x2227), ("or", 0x2228),
        ("cap", 0x2229), ("cup", 0x222A), ("int", 0x222B), ("there4", 0x2234), ("sim", 0x223C), ("cong", 0x2245),
        ("asymp", 0x2248), ("ne", 0x2260), ("equiv", 0x2261), ("le", 0x2264), ("ge", 0x2265), ("sub", 0x2282),
        ("sup", 0x2283), ("nsub", 0x2284), ("sube", 0x2286), ("supe", 0x2287), ("oplus", 0x2295), ("otimes", 0x2297),
        ("perp", 0x22A5), ("sdot", 0x22C5), ("lceil", 0x2308), ("rceil", 0x2309), ("lfloor", 0x230A),
        ("rfloor", 0x230B), ("lang", 0x27E8), ("rang", 0x27E9), ("loz", 0x25CA), ("spades", 0x2660), ("clubs", 0x2663),
        ("hearts", 0x2665), ("diams", 0x2666),
    ];

    // The names a browser still decodes without the closing semicolon (the legacy set of the standard).
    private static readonly string[] UpperCaseLegacy = ["AMP", "LT", "GT", "QUOT", "COPY", "REG"];

    // Numeric references 0x80 to 0x9F are read as windows-1252 (13.2.5.80); the five unassigned bytes stay as written.
    private static readonly int[] Windows1252 =
    [
        0x20AC, 0x81, 0x201A, 0x192, 0x201E, 0x2026, 0x2020, 0x2021, 0x2C6, 0x2030, 0x160, 0x2039, 0x152, 0x8D, 0x17D,
        0x8F, 0x90, 0x2018, 0x2019, 0x201C, 0x201D, 0x2022, 0x2013, 0x2014, 0x2DC, 0x2122, 0x161, 0x203A, 0x153, 0x9D,
        0x17E, 0x178,
    ];

    private static readonly Dictionary<string, (string Text, bool Legacy)> Named = BuildNames();

    private static readonly int LongestLegacyName = Named.Where(n => n.Value.Legacy).Max(n => n.Key.Length);

    /// <summary>Decodes the character references of a text or an attribute value.</summary>
    /// <param name="text">The raw text.</param>
    /// <param name="inAttribute">
    /// True in an attribute value, where a name without its semicolon followed by a letter, a digit or <c>=</c> stays as
    /// written (so that <c>?a=1&amp;copy=2</c> in a URL is kept).
    /// </param>
    /// <returns>The decoded text.</returns>
    public static string Decode(string text, bool inAttribute)
    {
        var first = text.IndexOf('&', StringComparison.Ordinal);
        if (first < 0)
        {
            return text;
        }

        var decoded = new StringBuilder(text.Length);
        decoded.Append(text, 0, first);
        for (var i = first; i < text.Length; i++)
        {
            var consumed = text[i] == '&' ? DecodeOne(text, i, inAttribute, decoded) : 0;
            if (consumed == 0)
            {
                decoded.Append(text[i]);
            }
            else
            {
                i += consumed - 1;
            }
        }

        return decoded.ToString();
    }

    // Appends the character of the reference at text[start] (an ampersand) and returns its length, or 0 for none.
    private static int DecodeOne(string text, int start, bool inAttribute, StringBuilder decoded)
    {
        var end = start + 1;
        if (end < text.Length && text[end] == '#')
        {
            return DecodeNumeric(text, start, decoded);
        }

        while (end < text.Length && char.IsAsciiLetterOrDigit(text[end]))
        {
            end++;
        }

        var name = text[(start + 1)..end];
        if (end < text.Length && text[end] == ';' && Named.TryGetValue(name, out var entry))
        {
            decoded.Append(entry.Text);
            return end + 1 - start;
        }

        // Without a semicolon, the longest legacy name that starts the run is taken (&copy2 gives ©2).
        for (var length = Math.Min(name.Length, LongestLegacyName); length >= 2; length--)
        {
            if (Named.TryGetValue(name[..length], out entry) && entry.Legacy)
            {
                var next = start + 1 + length;
                if (inAttribute && next < text.Length && (char.IsAsciiLetterOrDigit(text[next]) || text[next] == '='))
                {
                    return 0;
                }

                decoded.Append(entry.Text);
                return 1 + length;
            }
        }

        return 0;
    }

    private static int DecodeNumeric(string text, int start, StringBuilder decoded)
    {
        var position = start + 2;
        var hex = position < text.Length && (text[position] is 'x' or 'X');
        if (hex)
        {
            position++;
        }

        var digitsStart = position;
        var value = 0;
        while (position < text.Length && (hex ? char.IsAsciiHexDigit(text[position]) : char.IsAsciiDigit(text[position])))
        {
            // Saturate past the last code point: the value is then replaced, and never overflows.
            var c = text[position];
            var digit = c <= '9' ? c - '0' : (c | 0x20) - 'a' + 10;
            value = Math.Min(0x110000, (value * (hex ? 16 : 10)) + digit);
            position++;
        }

        if (position == digitsStart)
        {
            return 0;
        }

        if (position < text.Length && text[position] == ';')
        {
            position++;
        }

        decoded.Append(CodePoint(value));
        return position - start;
    }

    /// <summary>The character windows-1252 gives a byte from 0x80 to 0x9F; an unassigned byte gives the control character of its value.</summary>
    internal static char Windows1252Character(byte value) => (char)Windows1252[value - 0x80];

    private static string CodePoint(int value) => value switch
    {
        0 or > 0x10FFFF or (>= 0xD800 and <= 0xDFFF) => "�",
        >= 0x80 and <= 0x9F => char.ConvertFromUtf32(Windows1252[value - 0x80]),
        _ => char.ConvertFromUtf32(value),
    };

    private static Dictionary<string, (string Text, bool Legacy)> BuildNames()
    {
        var names = new Dictionary<string, (string, bool)>(StringComparer.Ordinal);
        for (var i = 0; i < Latin1Names.Length; i++)
        {
            names[Latin1Names[i]] = (char.ConvertFromUtf32(0xA0 + i), true);
        }

        for (var i = 0; i < GreekNames.Length; i++)
        {
            if (GreekNames[i].Length > 0)
            {
                names[GreekNames[i]] = (char.ConvertFromUtf32(0x391 + i), false);
                names[GreekNames[i].ToLowerInvariant()] = (char.ConvertFromUtf32(0x3B1 + i), false);
            }
        }

        names["sigmaf"] = ("ς", false);
        foreach (var (name, code) in OtherNames)
        {
            names[name] = (char.ConvertFromUtf32(code), name is "quot" or "amp" or "lt" or "gt");
        }

        foreach (var name in UpperCaseLegacy)
        {
            names[name] = (names[name.ToLowerInvariant()].Item1, true);
        }

        return names;
    }
}
