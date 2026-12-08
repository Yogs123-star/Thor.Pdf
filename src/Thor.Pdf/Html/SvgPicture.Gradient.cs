// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Thor.Pdf.Drawing;
using Thor.Pdf.Model;

namespace Thor.Pdf.Html;

/// <summary>
/// Gradient paints: a <c>linearGradient</c> or <c>radialGradient</c> becomes an axial or radial shading (ISO 32000-1,
/// 8.7.4.5.3 and 8.7.4.5.4) painted inside the shape's outline, or through a soft mask of its stroke, its stops a
/// stitching of exponential functions. spreadMethod reflect and repeat copy them over the shape, flipped or not;
/// stop-opacity is a second, grey, shading of the same geometry, the luminosity of a soft mask.
/// </summary>
/// <remarks>
/// shortcut: the bounding box counts the control points of curves, repeats stop after 64 copies (padding beyond), and
/// a radial gradient whose focal circle is not inside its end circle pads; upgrade when real drawings need them.
/// </remarks>
internal sealed partial class SvgPicture
{
    private const int MaxRepeats = 64;

    /// <summary>
    /// A shading, the grey shading of its opacities when one is below 1, the matrix, from the shape's user space, their
    /// coordinates are in, and the box in that space they must paint.
    /// </summary>
    private sealed record SvgGradient(SvgMatrix Matrix, PdfDictionary Shading, PdfDictionary? Opacity, SvgBox Area);

    /// <summary>
    /// The gradient <paramref name="paint"/> names, for a shape within <paramref name="extent"/> that paints within
    /// <paramref name="area"/>; null when it is no gradient of two stops or more.
    /// </summary>
    private SvgGradient? Gradient(string paint, SvgStyle style, SvgBox? extent, SvgBox? area, (double Width, double Height) viewport)
    {
        if (Reference(paint) is not { } id || area is not { } painted)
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
        else if (extent is { Width: > 0, Height: > 0 } box)
        {
            matrix = SvgMatrix.Translate(box.Left, box.Top).Times(SvgMatrix.Scale(box.Width, box.Height));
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

        if (!Drawable(matrix, []) || coords.Any(value => !double.IsFinite(value) || Math.Abs(value) > MaxCoordinate)
            || Inverse(matrix) is not { } inverse)
        {
            return null;
        }

        var corners = new[] { inverse.Apply(painted.Left, painted.Top), inverse.Apply(painted.Right, painted.Top), inverse.Apply(painted.Left, painted.Bottom), inverse.Apply(painted.Right, painted.Bottom) };
        var space = new SvgBox(corners.Min(c => c.X), corners.Min(c => c.Y), corners.Max(c => c.X), corners.Max(c => c.Y));
        space = space.Inflate(Math.Max(space.Width, space.Height) / 100);
        var spread = Attribute("spreadmethod") is "reflect" or "repeat" ? Attribute("spreadmethod") : null;
        var (from, to) = spread is null ? (0, 1) : Periods(coords, corners);
        coords = Stretch(coords, from, to);
        if (coords.Any(value => !double.IsFinite(value) || Math.Abs(value) > MaxCoordinate))
        {
            return null;
        }

        var list = Stops(stops, style);
        PdfDictionary Shading(string colorSpace, PdfDictionary function)
        {
            var shading = new PdfDictionary
            {
                ["ShadingType"] = new PdfNumber(coords.Length == 4 ? 2 : 3),
                ["ColorSpace"] = new PdfName(colorSpace),
                ["Coords"] = Numbers(coords),
                ["Function"] = Repeat(function, from, to, spread == "reflect"),
                ["Extend"] = new PdfArray([PdfBoolean.True, PdfBoolean.True]),
            };
            if ((from, to) != (0, 1))
            {
                shading["Domain"] = Numbers([from, to]);
            }

            return shading;
        }

        var opacity = list.Any(stop => stop.Alpha < 1) ? Shading("DeviceGray", Function([.. list.Select(stop => (stop.Offset, new[] { stop.Alpha }))])) : null;
        return new SvgGradient(matrix, Shading("DeviceRGB", Function([.. list.Select(stop => (stop.Offset, stop.Rgb))])), opacity, space);
    }

    /// <summary>
    /// The copies of the gradient, from <c>from</c> to <c>to</c> times its vector, that cover <paramref name="corners"/>
    /// (in its space): along the axis of a linear one, outwards from the focal circle of a radial one; at most
    /// <see cref="MaxRepeats"/>.
    /// </summary>
    private static (int From, int To) Periods(double[] coords, (double X, double Y)[] corners)
    {
        double low, high;
        if (coords.Length == 4)
        {
            var (dx, dy) = (coords[2] - coords[0], coords[3] - coords[1]);
            var length = (dx * dx) + (dy * dy);
            if (!(length > 0))
            {
                return (0, 1);
            }

            var along = corners.Select(c => (((c.X - coords[0]) * dx) + ((c.Y - coords[1]) * dy)) / length).ToList();
            (low, high) = (along.Min(), along.Max());
        }
        else
        {
            // Circle t has centre f + t (c - f) and radius fr + t (r - fr): it holds a point p once |p - f| + t |c - f| <= fr + t (r - fr).
            var (vx, vy, grow) = (coords[3] - coords[0], coords[4] - coords[1], coords[5] - coords[2]);
            var drift = Math.Sqrt((vx * vx) + (vy * vy));
            if (!(grow > drift))
            {
                return (0, 1);
            }

            (low, high) = (0, corners.Max(c => (Math.Sqrt(Math.Pow(c.X - coords[0], 2) + Math.Pow(c.Y - coords[1], 2)) - coords[2]) / (grow - drift)));
        }

        var from = (int)Math.Max(-MaxRepeats, Math.Min(0, Math.Floor(low)));
        var to = (int)Math.Min(from + MaxRepeats, Math.Max(1, Math.Ceiling(high)));
        return (from, to);
    }

    // The coordinates of the gradient at from and to times its vector, as Domain [from to] reads them.
    private static double[] Stretch(double[] c, int from, int to)
    {
        double At(int i, int j, double t) => c[i] + (t * (c[j] - c[i]));
        return c.Length == 4
            ? [At(0, 2, from), At(1, 3, from), At(0, 2, to), At(1, 3, to)]
            : [At(0, 3, from), At(1, 4, from), Math.Max(0, At(2, 5, from)), At(0, 3, to), At(1, 4, to), At(2, 5, to)];
    }

    // The function over [from to]: one copy of it each unit, every other one flipped when reflecting.
    private static PdfDictionary Repeat(PdfDictionary function, int from, int to, bool reflect)
    {
        if ((from, to) == (0, 1))
        {
            return function;
        }

        var copies = Enumerable.Range(from, to - from).ToList();
        return new PdfDictionary
        {
            ["FunctionType"] = new PdfNumber(3),
            ["Domain"] = Numbers([from, to]),
            ["Functions"] = new PdfArray(copies.Select(_ => function)),
            ["Bounds"] = Numbers([.. copies.Skip(1).Select(k => (double)k)]),
            ["Encode"] = Numbers([.. copies.SelectMany(k => reflect && ((k % 2) + 2) % 2 == 1 ? new double[] { 1, 0 } : [0, 1])]),
        };
    }

    /// <summary>The id a <c>url(#id)</c> paint names; null for other paints.</summary>
    private static string? Reference(string paint)
    {
        var close = paint.IndexOf(')', StringComparison.Ordinal);
        return paint.StartsWith("url(", StringComparison.OrdinalIgnoreCase) && close > 0 && paint[4..close].Trim().Trim('"', '\'') is ['#', .. var id]
            ? id : null;
    }

    /// <summary>The box around the points of <paramref name="outline"/>; null when it has none.</summary>
    private static SvgBox? Extent(List<SvgSegment> outline)
    {
        var points = outline.Where(s => s.Kind != SvgSegmentKind.Close)
            .SelectMany(s => s.Kind == SvgSegmentKind.Curve ? new[] { (s.X1, s.Y1), (s.X2, s.Y2), (s.X3, s.Y3) } : [(s.X3, s.Y3)])
            .ToList();
        return points.Count == 0 ? null
            : new SvgBox(points.Min(p => p.Item1), points.Min(p => p.Item2), points.Max(p => p.Item1), points.Max(p => p.Item2));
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
    private static List<(double Offset, double[] Rgb, double Alpha)> Stops(List<HtmlElement> stops, SvgStyle style)
    {
        var result = new List<(double Offset, double[] Rgb, double Alpha)>();
        foreach (var stop in stops)
        {
            var offset = Math.Clamp(Fraction(stop.GetAttribute("offset"), 0), 0, 1);
            offset = result.Count > 0 ? Math.Max(offset, result[^1].Offset) : offset;
            var declarations = Declarations(stop);
            var color = declarations.GetValueOrDefault("stop-color", "black");
            var alpha = Math.Clamp(Fraction(declarations.GetValueOrDefault("stop-opacity"), 1), 0, 1);
            result.Add((offset, Rgb(color == "currentcolor" ? style.Color : CssValues.ParseColor(color) as PdfColor? ?? PdfColor.Gray(0)), alpha));
        }

        if (result[0].Offset > 0)
        {
            result.Insert(0, (0, result[0].Rgb, result[0].Alpha));
        }

        if (result[^1].Offset < 1)
        {
            result.Add((1, result[^1].Rgb, result[^1].Alpha));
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
    private static PdfDictionary Function(List<(double Offset, double[] Values)> stops)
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
                    ["C0"] = Numbers(stops[i].Values),
                    ["C1"] = Numbers(stops[i + 1].Values),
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
