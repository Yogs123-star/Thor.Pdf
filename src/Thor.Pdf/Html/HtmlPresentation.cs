// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;

namespace Thor.Pdf.Html;

/// <summary>
/// The presentational hints of HTML attributes (HTML, 15.3 to 15.4): <c>width</c>, <c>height</c>, <c>bgcolor</c>,
/// <c>align</c>, <c>valign</c>, <c>nowrap</c>, a table's <c>border</c>, <c>cellspacing</c> and <c>cellpadding</c>, a
/// list's <c>type</c>. They weigh as author declarations of specificity zero placed before every author rule. Values
/// are read as numbers or colours and written back from those alone, so that an attribute cannot add a declaration.
/// </summary>
internal static class HtmlPresentation
{
    // Every cell of a table with a border takes this one: parsed once, its values shared (they are never changed).
    private static readonly CssDeclaration[] CellBorder =
        [.. CssProperties.Expand("border", "1px inset gray")!.Select(longhand => new CssDeclaration(longhand.Property, longhand.Value, Important: false))];

    /// <summary>The declarations the attributes of <paramref name="element"/> imply; empty when there are none.</summary>
    public static List<CssDeclaration> Hints(HtmlElement element)
    {
        var hints = new List<CssDeclaration>();
        if (element.Attributes.Count == 0 && element.Name is not ("td" or "th"))
        {
            return hints;
        }

        void Add(string property, string value)
        {
            foreach (var (longhand, specified) in CssProperties.Expand(property, value) ?? [])
            {
                hints.Add(new(longhand, specified, Important: false));
            }
        }

        var name = element.Name;
        if (name is "table" or "td" or "th" or "img" or "col" or "hr" or "iframe")
        {
            if (Dimension(element, "width", positive: name != "img") is { } width)
            {
                Add("width", width);
            }
        }

        if (name is "td" or "th" or "tr" or "img" or "table" or "iframe")
        {
            if (Dimension(element, "height", positive: true) is { } height)
            {
                Add("height", height);
            }
        }

        if (name is "body" or "table" or "thead" or "tbody" or "tfoot" or "tr" or "td" or "th" &&
            element.GetAttribute("bgcolor") is { } bgcolor && Color(bgcolor) is { } background)
        {
            hints.Add(new(CssProperty.BackgroundColor, background, Important: false));
        }

        if (element.GetAttribute("align") is { } align && CssValues.Lower(align.Trim()) is var alignment)
        {
            if (name == "table" && alignment == "center")
            {
                Add("margin-left", "auto");
                Add("margin-right", "auto");
            }
            else if (name is "thead" or "tbody" or "tfoot" or "tr" or "td" or "th" or "p" or "div" or "caption" or
                "h1" or "h2" or "h3" or "h4" or "h5" or "h6" && alignment is "left" or "right" or "center" or "justify")
            {
                Add("text-align", alignment);
            }
        }

        if (name is "thead" or "tbody" or "tfoot" or "tr" or "td" or "th" &&
            element.GetAttribute("valign") is { } valign && CssValues.Lower(valign.Trim()) is "top" or "middle" or "bottom" or "baseline")
        {
            Add("vertical-align", CssValues.Lower(valign.Trim()));
        }

        if (name is "td" or "th" && element.GetAttribute("nowrap") is not null)
        {
            Add("white-space", "nowrap");
        }

        if (name is "ol" or "ul" or "li" && element.GetAttribute("type") is { } type && ListType(type.Trim()) is { } listType)
        {
            Add("list-style-type", listType);
        }

        if (name == "table")
        {
            if (TableBorder(element) is { } border and > 0)
            {
                Add("border", Px(border) + " outset gray");
            }

            if (NonNegativeInteger(element.GetAttribute("cellspacing")) is { } spacing)
            {
                Add("border-spacing", Px(spacing));
            }
        }

        if (name is "td" or "th" && Table(element) is { } table)
        {
            if (TableBorder(table) is > 0)
            {
                hints.AddRange(CellBorder);
            }

            if (NonNegativeInteger(table.GetAttribute("cellpadding")) is { } padding)
            {
                Add("padding", Px(padding));
            }
        }

        return hints;
    }

    private static string Px(double value) => value.ToString(CultureInfo.InvariantCulture) + "px";

    /// <summary>The table a cell is in: the nearest table ancestor, through its row and row group.</summary>
    private static HtmlElement? Table(HtmlElement cell)
    {
        for (var ancestor = cell.Parent; ancestor is not null; ancestor = ancestor.Parent)
        {
            if (ancestor.Name == "table")
            {
                return ancestor;
            }

            if (ancestor.Name is "td" or "th")
            {
                return null;
            }
        }

        return null;
    }

    // An empty border attribute is a border of 1 pixel (HTML, 15.3.10).
    private static double? TableBorder(HtmlElement table) =>
        table.GetAttribute("border") is { } border ? (border.Trim().Length == 0 ? 1 : NonNegativeInteger(border) ?? 1) : null;

    private static string? ListType(string type) => type switch
    {
        "1" => "decimal",
        "a" => "lower-alpha",
        "A" => "upper-alpha",
        "i" => "lower-roman",
        "I" => "upper-roman",
        _ => CssValues.Lower(type) is "disc" or "circle" or "square" or "none" ? CssValues.Lower(type) : null,
    };

    /// <summary>A colour as the legacy rules read it, mostly: a CSS colour, else hexadecimal digits without <c>#</c>.</summary>
    private static object? Color(string value)
    {
        value = value.Trim();
        if (value.Length == 0 || value.Any(c => c is ';' or '{' or '}' or '!' or '(' or ')'))
        {
            return null;
        }

        return CssValues.ParseColor(value) is { } color and not CssValues.Transparent ? color
            : value.Length is 3 or 6 && value.All(char.IsAsciiHexDigit) ? CssValues.ParseColor("#" + value) : null;
    }

    /// <summary>The leading digits of a value (HTML, 2.3.4.1); null when it starts with none.</summary>
    private static double? NonNegativeInteger(string? value)
    {
        var text = (value ?? string.Empty).AsSpan().TrimStart(" \t\n\r\f");
        var length = 0;
        while (length < text.Length && length < 9 && char.IsAsciiDigit(text[length]))
        {
            length++;
        }

        return length == 0 ? null : int.Parse(text[..length], CultureInfo.InvariantCulture);
    }

    /// <summary>A length as the dimension rules read it (HTML, 2.3.4.4): pixels, or a percentage when <c>%</c> follows.</summary>
    private static string? Dimension(HtmlElement element, string attribute, bool positive)
    {
        var value = (element.GetAttribute(attribute) ?? string.Empty).TrimStart(' ', '\t', '\n', '\r', '\f');
        var end = 0;
        while (end < value.Length && (char.IsAsciiDigit(value[end]) || (value[end] == '.' && !value[..end].Contains('.'))))
        {
            end++;
        }

        if (end == 0 || !double.TryParse(value[..end], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number) ||
            (positive && number == 0))
        {
            return null;
        }

        return end < value.Length && value[end] == '%' ? number.ToString(CultureInfo.InvariantCulture) + "%" : Px(number);
    }
}
