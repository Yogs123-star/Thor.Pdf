// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Thor.Pdf.Drawing;
using Thor.Pdf.Model;

namespace Thor.Pdf.Html;

/// <summary>
/// Gradient fills: a <c>linearGradient</c> or <c>radialGradient</c> becomes an axial or radial shading (ISO 32000-1,
/// 8.7.4.5.3 and 8.7.4.5.4) painted inside the shape's outline, its stops a stitching of exponential functions.
/// </summary>
/// <remarks>
/// shortcut: spreadMethod reflect and repeat pad as pad does, stop-opacity is left out, a stroke paints in the colour of
/// the first stop, and the bounding box counts the control points of curves; upgrade when real drawings need them.
/// </remarks>
internal sealed partial class SvgPicture
{
    /// <summary>A shading and the matrix, from the shape's user space, its coordinates are in.</summary>
    private sealed record SvgGradient(SvgMatrix Matrix, PdfDictionary Shading);

    /// <summary>The gradient <paramref name="paint"/> names, for <paramref name="outline"/>; null when it is no gradient of two stops or more.</summary>
    private SvgGradient? Gradient(string paint, SvgStyle style, List<SvgSegment> outline, (double Width, double Height) viewport)
    {
        if (Reference(paint) is not { } id)
        {
            return null;
        }

        // Its attributes and stops may come from the gradients its href names, the nearest first.
        var chain = new List<HtmlElement>();
        for (var element = _find(id); element is { IsSvg: true, Name: "lineargradient" or "radialgradient" } && chain.Count <= MaxUseDepth && !chain.Contains(element);)
        {
            chain.Add(element);
            var href = element.GetAttribute("href") ?? element.GetAttribute("xlink:href");
            element = href is ['#', .. var next] ? _find(next) : null;
        }

        string? Attribute(string name) => chain.Select(element => element.GetAttribute(name)).FirstOrDefault(value => value is not null);
        var stops = chain.Select(element => element.Children.OfType<HtmlElement>().Where(child => child.Name == "stop").ToList())
            .FirstOrDefault(list => list.Count > 0);
        if (chain.Count == 0 || stops is not { Count: > 1 })
        {
            return null;
        }

        SvgMatrix matrix;
        Func<string?, double, double, double> length;
        if (Attribute("gradientunits") == "userSpaceOnUse")
        {
            matrix = SvgMatrix.Identity;
            length = (value, reference, fallback) => Length(value, reference, fallback * reference);
        }
        else if (Bounds(outline) is { } box)
        {
            matrix = SvgMatrix.Translate(box.X, box.Y).Times(SvgMatrix.Scale(box.Width, box.Height));
            length = (value, _, fallback) => Fraction(value, fallback);
        }
        else
        {
            return null;
        }

        if (Transform(Attribute("gradienttransform")) is { } transform)
        {
            matrix = matrix.Times(transform);
        }

        var (width, height, diagonal) = (viewport.Width, viewport.Height, Diagonal(viewport));
        double[] coords;
        if (chain[0].Name == "lineargradient")
        {
            coords = [length(Attribute("x1"), width, 0), length(Attribute("y1"), height, 0), length(Attribute("x2"), width, 1), length(Attribute("y2"), height, 0)];
        }
        else
        {
            var (cx, cy, r) = (length(Attribute("cx"), width, 0.5), length(Attribute("cy"), height, 0.5), length(Attribute("r"), diagonal, 0.5));
            var (fx, fy) = (Attribute("fx") is { } x ? length(x, width, 0) : cx, Attribute("fy") is { } y ? length(y, height, 0) : cy);
            coords = [fx, fy, Math.Max(0, length(Attribute("fr"), diagonal, 0)), cx, cy, r];
            if (!(r > 0))
            {
                return null;
            }
        }

        if (!Drawable(matrix, []) || coords.Any(value => !double.IsFinite(value) || Math.Abs(value) > MaxCoordinate))
        {
            return null;
        }

        var shading = new PdfDictionary
        {
            ["ShadingType"] = new PdfNumber(coords.Length == 4 ? 2 : 3),
            ["ColorSpace"] = new PdfName("DeviceRGB"),
            ["Coords"] = Numbers(coords),
            ["Function"] = Function(Stops(stops, style)),
            ["Extend"] = new PdfArray([PdfBoolean.True, PdfBoolean.True]),
        };
        return new SvgGradient(matrix, shading);
    }

    /// <summary>The id a <c>url(#id)</c> paint names; null for other paints.</summary>
    private static string? Reference(string paint)
    {
        var close = paint.IndexOf(')', StringComparison.Ordinal);
        return paint.StartsWith("url(", StringComparison.OrdinalIgnoreCase) && close > 0 && paint[4..close].Trim().Trim('"', '\'') is ['#', .. var id]
            ? id : null;
    }

    /// <summary>The box around the points of <paramref name="outline"/>; null when it has no width or no height.</summary>
    private static (double X, double Y, double Width, double Height)? Bounds(List<SvgSegment> outline)
    {
        var points = outline.Where(s => s.Kind != SvgSegmentKind.Close)
            .SelectMany(s => s.Kind == SvgSegmentKind.Curve ? new[] { (s.X1, s.Y1), (s.X2, s.Y2), (s.X3, s.Y3) } : [(s.X3, s.Y3)])
            .ToList();
        if (points.Count == 0)
        {
            return null;
        }

        var (left, top) = (points.Min(p => p.Item1), points.Min(p => p.Item2));
        var (width, height) = (points.Max(p => p.Item1) - left, points.Max(p => p.Item2) - top);
        return width > 0 && height > 0 ? (left, top, width, height) : null;
    }

    /// <summary>A number or percentage of the bounding box, as a fraction of it.</summary>
    private static double Fraction(string? value, double fallback)
    {
        var text = value.AsSpan().Trim();
        var numbers = new SvgNumbers(text);
        if (value is null || !numbers.Number(out var number))
        {
            return fallback;
        }

        return text[numbers.Position..] switch
        {
            "" => number,
            "%" => number / 100,
            _ => fallback,
        };
    }

    /// <summary>The stops, their offsets clamped to 0 to 1 and never below the one before, from 0 to 1 at least.</summary>
    private static List<(double Offset, double[] Rgb)> Stops(List<HtmlElement> stops, SvgStyle style)
    {
        var result = new List<(double Offset, double[] Rgb)>();
        foreach (var stop in stops)
        {
            var offset = Math.Clamp(Fraction(stop.GetAttribute("offset"), 0), 0, 1);
            offset = result.Count > 0 ? Math.Max(offset, result[^1].Offset) : offset;
            var color = Declarations(stop).GetValueOrDefault("stop-color", "black");
            result.Add((offset, Rgb(color == "currentcolor" ? style.Color : CssValues.ParseColor(color) as PdfColor? ?? PdfColor.Gray(0))));
        }

        if (result[0].Offset > 0)
        {
            result.Insert(0, (0, result[0].Rgb));
        }

        if (result[^1].Offset < 1)
        {
            result.Add((1, result[^1].Rgb));
        }

        return result;
    }

    private static double[] Rgb(PdfColor color) => color.Space switch
    {
        PdfColorSpace.Gray => [color.Components[0], color.Components[0], color.Components[0]],
        PdfColorSpace.Rgb => [.. color.Components],
        _ => [.. color.Components.Take(3).Select(c => (1 - c) * (1 - color.Components[3]))],
    };

    /// <summary>
    /// The colour from 0 to 1: one exponential function from each stop to the next, stitched at their offsets; two stops at
    /// the same offset make a sharp edge there, with no function between them.
    /// </summary>
    private static PdfDictionary Function(List<(double Offset, double[] Rgb)> stops)
    {
        var parts = new List<PdfDictionary>();
        var bounds = new List<double>();
        for (var i = 0; i + 1 < stops.Count; i++)
        {
            if (stops[i + 1].Offset > stops[i].Offset)
            {
                if (parts.Count > 0)
                {
                    bounds.Add(stops[i].Offset);
                }

                parts.Add(new PdfDictionary
                {
                    ["FunctionType"] = new PdfNumber(2),
                    ["Domain"] = Numbers([0, 1]),
                    ["C0"] = Numbers(stops[i].Rgb),
                    ["C1"] = Numbers(stops[i + 1].Rgb),
                    ["N"] = new PdfNumber(1),
                });
            }
        }

        if (parts.Count == 1)
        {
            return parts[0];
        }

        return new PdfDictionary
        {
            ["FunctionType"] = new PdfNumber(3),
            ["Domain"] = Numbers([0, 1]),
            ["Functions"] = new PdfArray(parts),
            ["Bounds"] = Numbers([.. bounds]),
            ["Encode"] = Numbers([.. parts.SelectMany(_ => new double[] { 0, 1 })]),
        };
    }

    private static PdfArray Numbers(double[] values) =>
        new(values.Select(value => new PdfNumber(Math.Round(value, 6, MidpointRounding.AwayFromZero))));
}
