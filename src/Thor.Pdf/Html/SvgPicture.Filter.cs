// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Thor.Pdf.Drawing;

namespace Thor.Pdf.Html;

/// <summary>
/// Filters (Filter Effects 1, 15), approached, PDF having no blur. A shadow, written as an <c>feDropShadow</c> or as
/// an <c>feGaussianBlur</c> of the <c>SourceAlpha</c> merged under the <c>SourceGraphic</c> (moved by an
/// <c>feOffset</c>, coloured by an <c>feFlood</c>, its opacity by an <c>feFuncA</c> slope), is what the element
/// paints, its fills and strokes, moved by dx and dy and filled with the flood's colour and opacity, under the element;
/// its blur is nine copies spread over the standard deviation, through each of which a little of the colour shows. An
/// <c>feGaussianBlur</c> of the element itself draws eight faint copies around it, under it drawn sharp. Any other
/// filter that is a chain, each primitive taking the one before (or the element, for the first), of <c>feOffset</c>,
/// <c>feColorMatrix</c>, <c>feComponentTransfer</c>, an <c>feFlood</c> composited <c>in</c> or <c>atop</c> the element
/// by an <c>feComposite</c>, and an <c>feBlend</c> with the <c>BackgroundImage</c>, is drawn exactly: the element
/// moved, each of its colours (and gradient stops) mapped with its opacity, in linearRGB unless
/// <c>color-interpolation-filters</c> says sRGB, and painted in the PDF blend mode of the same name.
/// </summary>
/// <remarks>
/// shortcut: a blur is a few copies, not a Gaussian; a colour step maps each colour, so where shapes of a filtered group
/// overlap, their colours blend before it rather than after; any other primitive (feTurbulence, feMorphology, a flood
/// alone, which fills the filter region...), primitiveUnits objectBoundingBox and the filter region are left out, the
/// element drawn as it is; upgrade when real drawings need them.
/// </remarks>
internal sealed partial class SvgPicture
{
    // Each copy of a blurred shadow paints this much of it: nine of them over one another paint 99% of it.
    private const double ShadowCopyOpacity = 0.4;

    // Each faint copy around a blurred element paints this much of it.
    private const double HaloOpacity = 0.15;

    // How far the copies of a blur spread, in standard deviations.
    private const double BlurSpread = 1.5;

    // Drawing a shadow's mask: what is painted is white, at this opacity times its own.
    private double? _shadow;

    /// <summary>A shadow: its move, the standard deviation of its blur, and its colour, null for the element's own (a blur of it).</summary>
    private sealed record SvgShadow(double Dx, double Dy, double Deviation, PdfColor? Color, double Opacity);

    // The colour steps of the filters being drawn, the element's own first: null outside them.
    private List<SvgColorStep>? _tint;

    /// <summary>A step of a filter's colours, mapping red, green, blue and alpha from 0 to 1, in linearRGB or in sRGB.</summary>
    private sealed record SvgColorStep(Func<double[], double[]> Map, bool Linear);

    /// <summary>A filter drawn exactly: the element moved, its colours mapped, and painted in a blend mode.</summary>
    private sealed record SvgEffect(double Dx, double Dy, List<SvgColorStep> Colors, string? Blend);

    /// <summary>
    /// Draws under <paramref name="element"/> the shadow or the blur <paramref name="filter"/> makes of it, if any;
    /// else returns the effect it has, if it can be drawn, for the element to be drawn with.
    /// </summary>
    private SvgEffect? Shadow(PdfCanvas canvas, HtmlElement filter, HtmlElement element, SvgMatrix matrix, SvgStyle style, (double Width, double Height) viewport, int uses)
    {
        if (ShadowOf(filter, style, viewport) is not { } shadow)
        {
            return EffectOf(filter, style, viewport);
        }

        var spread = shadow.Deviation * BlurSpread;
        List<(double X, double Y)> copies = spread > 0
            ? [.. from i in new[] { -1, 0, 1 } from j in new[] { -1, 0, 1 } select (shadow.Dx + (i * spread), shadow.Dy + (j * spread))]
            : [(shadow.Dx, shadow.Dy)];
        if (shadow.Color is not { } color)
        {
            foreach (var (x, y) in copies.Where(copy => copy != (shadow.Dx, shadow.Dy)))
            {
                Content(canvas, element, matrix.Times(SvgMatrix.Translate(x, y)), style with { Opacity = style.Opacity * HaloOpacity }, viewport, uses + 1);
            }

            return null;
        }

        canvas.SaveState();

        // What the element paints, white, makes the soft mask the shadow's colour is painted through.
        var (white, previous) = (_white, _shadow);
        (_white, _shadow) = (false, copies.Count > 1 ? ShadowCopyOpacity : 1);
        canvas.SetSoftMask(_frame.Left, _frame.Bottom, _frame.Right, _frame.Top, mask =>
        {
            foreach (var (x, y) in copies)
            {
                Content(mask, element, matrix.Times(SvgMatrix.Translate(x, y)), style, viewport, uses + 1);
            }
        });
        (_white, _shadow) = (white, previous);
        canvas.SetFillColor(color);
        Opacity(canvas, shadow.Opacity);
        canvas.Rectangle(_frame.Left, _frame.Bottom, _frame.Right - _frame.Left, _frame.Top - _frame.Bottom).Fill();
        canvas.RestoreState();
        return null;
    }

    /// <summary>Draws <paramref name="element"/> through <paramref name="effect"/>, inside a saved state.</summary>
    private void Effect(PdfCanvas canvas, SvgEffect effect, HtmlElement element, SvgMatrix matrix, SvgStyle style, (double Width, double Height) viewport, int uses)
    {
        if (effect.Blend is { } blend)
        {
            canvas.SetBlendMode(blend);
        }

        var outer = _tint;
        _tint = effect.Colors.Count == 0 ? outer : [.. effect.Colors, .. outer ?? []];
        Content(canvas, element, matrix.Times(SvgMatrix.Translate(effect.Dx, effect.Dy)), style, viewport, uses);
        _tint = outer;
    }

    /// <summary>A colour and opacity through the colour steps of the filters being drawn.</summary>
    private (PdfColor Color, double Opacity) Tint(PdfColor color, double opacity)
    {
        var (rgb, alpha) = Tint(Rgb(color), opacity);
        return (PdfColor.Rgb(rgb[0], rgb[1], rgb[2]), alpha);
    }

    private (double[] Rgb, double Alpha) Tint(double[] rgb, double alpha)
    {
        double[] rgba = [.. rgb, alpha];
        foreach (var step in _tint ?? [])
        {
            var input = step.Linear ? [Linear(rgba[0]), Linear(rgba[1]), Linear(rgba[2]), rgba[3]] : rgba;
            var output = step.Map(input).Select(value => double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0).ToArray();
            rgba = step.Linear ? [Gamma(output[0]), Gamma(output[1]), Gamma(output[2]), output[3]] : output;
        }

        // Rounded, so that a channel the steps keep whole is written whole.
        return ([Math.Round(rgba[0], 4), Math.Round(rgba[1], 4), Math.Round(rgba[2], 4)], Math.Round(rgba[3], 4));
    }

    // sRGB to linear light and back (IEC 61966-2-1).
    private static double Linear(double c) => c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);

    private static double Gamma(double c) => c <= 0.0031308 ? c * 12.92 : (1.055 * Math.Pow(c, 1 / 2.4)) - 0.055;

    /// <summary>
    /// The effect of <paramref name="filter"/> when its primitives make a chain that can be drawn exactly; null otherwise,
    /// and for an empty filter, which draws nothing in browsers but is left out here.
    /// </summary>
    private static SvgEffect? EffectOf(HtmlElement filter, SvgStyle style, (double Width, double Height) viewport)
    {
        if (filter.GetAttribute("primitiveunits") == "objectBoundingBox")
        {
            return null;
        }

        var filterSpace = Declarations(filter).GetValueOrDefault("color-interpolation-filters");
        var (dx, dy, colors, blend) = (0.0, 0.0, new List<SvgColorStep>(), (string?)null);
        string? previous = null;
        (PdfColor Color, double Opacity)? flood = null;
        var first = true;
        foreach (var primitive in filter.Children.OfType<HtmlElement>().Where(child => child.IsSvg))
        {
            var declarations = Declarations(primitive);
            var linear = (declarations.GetValueOrDefault("color-interpolation-filters") ?? filterSpace) is not ("srgb" or "auto");
            var input = primitive.GetAttribute("in");
            bool Takes(string? name) => string.IsNullOrEmpty(name) || name == previous || (first && name == "SourceGraphic");

            if (flood is { } paint)
            {
                // A flood is only drawn composited with the element: in it (its colour, the element's alpha), or atop it.
                var op = primitive.GetAttribute("operator") ?? "over";
                if (primitive.Name != "fecomposite" || !Takes(input) || primitive.GetAttribute("in2") is not ("SourceGraphic" or "SourceAlpha") || op is not ("in" or "atop"))
                {
                    return null;
                }

                var (color, opacity) = (Rgb(paint.Color), paint.Opacity);
                var linearColor = linear ? color.Select(Linear).ToArray() : color;
                colors.Add(op == "in"
                    ? new SvgColorStep(c => [linearColor[0], linearColor[1], linearColor[2], c[3] * opacity], linear)
                    : new SvgColorStep(c => [.. Enumerable.Range(0, 3).Select(i => (opacity * linearColor[i]) + ((1 - opacity) * c[i])), c[3]], linear));
                flood = null;
            }
            else if (primitive.Name == "feflood" && first)
            {
                if (Color(declarations.GetValueOrDefault("flood-color", "black"), style) is not { } color)
                {
                    return null;
                }

                flood = (color, Math.Clamp(Fraction(declarations.GetValueOrDefault("flood-opacity"), 1), 0, 1));
            }
            else if (!Takes(input))
            {
                return null;
            }
            else
            {
                switch (primitive.Name)
                {
                    case "feoffset":
                        (dx, dy) = (dx + Length(primitive.GetAttribute("dx"), viewport.Width, 0), dy + Length(primitive.GetAttribute("dy"), viewport.Height, 0));
                        break;
                    case "fecolormatrix" when ColorMatrix(primitive) is { } map:
                        colors.Add(new SvgColorStep(map, linear));
                        break;
                    case "fecomponenttransfer" when Transfer(primitive) is { } map:
                        colors.Add(new SvgColorStep(map, linear));
                        break;
                    case "feblend" when primitive.GetAttribute("in2") == "BackgroundImage" && BlendMode(primitive.GetAttribute("mode")) is { } mode:
                        blend = mode == "Normal" ? blend : mode;
                        break;
                    default:
                        return null;
                }
            }

            previous = primitive.GetAttribute("result");
            first = false;
        }

        return first || flood is not null || !double.IsFinite(dx) || !double.IsFinite(dy) ? null : new SvgEffect(dx, dy, colors, blend);
    }

    /// <summary>The PDF blend mode of an feBlend mode (Compositing and Blending 1, 5.3), null for an unknown one.</summary>
    private static string? BlendMode(string? mode) => (mode ?? "normal") switch
    {
        "normal" => "Normal", "multiply" => "Multiply", "screen" => "Screen", "overlay" => "Overlay", "darken" => "Darken",
        "lighten" => "Lighten", "color-dodge" => "ColorDodge", "color-burn" => "ColorBurn", "hard-light" => "HardLight",
        "soft-light" => "SoftLight", "difference" => "Difference", "exclusion" => "Exclusion", "hue" => "Hue",
        "saturation" => "Saturation", "color" => "Color", "luminosity" => "Luminosity",
        _ => null,
    };

    /// <summary>The map of an feColorMatrix (Filter Effects 1, 15.10): a 4 by 5 matrix, or the one its type gives; null when it is not valid.</summary>
    private static Func<double[], double[]>? ColorMatrix(HtmlElement primitive)
    {
        var type = primitive.GetAttribute("type") ?? "matrix";
        var written = primitive.GetAttribute("values");
        var values = written is null ? null : Lengths(written, 0);
        if (written is not null && values is [])
        {
            return null;
        }

        double[] m;
        switch (type)
        {
            case "matrix":
                m = values is null ? [1, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 1, 0] : values.Length == 20 ? values : [];
                break;
            case "saturate":
                var s = values is [var v] ? v : values is null ? 1 : double.NaN;
                m = [0.213 + (0.787 * s), 0.715 - (0.715 * s), 0.072 - (0.072 * s), 0, 0,
                     0.213 - (0.213 * s), 0.715 + (0.285 * s), 0.072 - (0.072 * s), 0, 0,
                     0.213 - (0.213 * s), 0.715 - (0.715 * s), 0.072 + (0.928 * s), 0, 0,
                     0, 0, 0, 1, 0];
                break;
            case "hueRotate":
                var angle = (values is [var degrees] ? degrees : values is null ? 0 : double.NaN) * Math.PI / 180;
                var (cos, sin) = (Math.Cos(angle), Math.Sin(angle));
                m = [0.213 + (cos * 0.787) - (sin * 0.213), 0.715 - (cos * 0.715) - (sin * 0.715), 0.072 - (cos * 0.072) + (sin * 0.928), 0, 0,
                     0.213 - (cos * 0.213) + (sin * 0.143), 0.715 + (cos * 0.285) + (sin * 0.140), 0.072 - (cos * 0.072) - (sin * 0.283), 0, 0,
                     0.213 - (cos * 0.213) - (sin * 0.787), 0.715 - (cos * 0.715) + (sin * 0.715), 0.072 + (cos * 0.928) + (sin * 0.072), 0, 0,
                     0, 0, 0, 1, 0];
                break;
            case "luminanceToAlpha":
                m = [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0.2125, 0.7154, 0.0721, 0, 0];
                break;
            default:
                return null;
        }

        if (m.Length != 20 || m.Any(value => !double.IsFinite(value)))
        {
            return null;
        }

        return c => [.. Enumerable.Range(0, 4).Select(row => (m[5 * row] * c[0]) + (m[(5 * row) + 1] * c[1]) + (m[(5 * row) + 2] * c[2]) + (m[(5 * row) + 3] * c[3]) + m[(5 * row) + 4])];
    }

    /// <summary>
    /// The map of an feComponentTransfer (Filter Effects 1, 15.11): each channel through the function of its
    /// feFuncR, feFuncG, feFuncB or feFuncA, the identity when it has none; null when one is not valid.
    /// </summary>
    private static Func<double[], double[]>? Transfer(HtmlElement primitive)
    {
        var functions = new Func<double, double>[4];
        string[] names = ["fefuncr", "fefuncg", "fefuncb", "fefunca"];
        for (var i = 0; i < 4; i++)
        {
            var node = primitive.Children.OfType<HtmlElement>().LastOrDefault(child => child.IsSvg && child.Name == names[i]);
            if (Function(node) is not { } function)
            {
                return null;
            }

            functions[i] = function;
        }

        return c => [functions[0](c[0]), functions[1](c[1]), functions[2](c[2]), functions[3](c[3])];
    }

    private static Func<double, double>? Function(HtmlElement? node)
    {
        double Number(string name, double fallback) => Length(node!.GetAttribute(name), 0, fallback);
        if (node is null)
        {
            return c => c;
        }

        var table = Lengths(node.GetAttribute("tablevalues"), 0);
        switch (node.GetAttribute("type"))
        {
            case "identity" or null:
                return c => c;
            case "linear":
                var (slope, intercept) = (Number("slope", 1), Number("intercept", 0));
                return double.IsFinite(slope) && double.IsFinite(intercept) ? c => (slope * c) + intercept : null;
            case "gamma":
                var (amplitude, exponent, offset) = (Number("amplitude", 1), Number("exponent", 1), Number("offset", 0));
                return double.IsFinite(amplitude) && double.IsFinite(exponent) && double.IsFinite(offset) ? c => (amplitude * Math.Pow(c, exponent)) + offset : null;
            case "table" when table.Length > 0:
                return c =>
                {
                    // n values make n - 1 pieces, interpolated linearly.
                    var n = table.Length - 1;
                    var k = Math.Min((int)Math.Floor(c * n), Math.Max(n - 1, 0));
                    return n == 0 ? table[0] : table[k] + (((c * n) - k) * (table[k + 1] - table[k]));
                };
            case "discrete" when table.Length > 0:
                return c => table[Math.Min((int)Math.Floor(c * table.Length), table.Length - 1)];
            case "table" or "discrete":
                return c => c; // An empty table is the identity.
            default:
                return null;
        }
    }

    private static SvgShadow? ShadowOf(HtmlElement filter, SvgStyle style, (double Width, double Height) viewport)
    {
        List<HtmlElement> primitives = [.. filter.Children.OfType<HtmlElement>().Where(child => child.IsSvg)];
        HtmlElement? Find(string name) => primitives.FirstOrDefault(primitive => primitive.Name == name);
        double Deviation(HtmlElement? primitive, double fallback) =>
            Lengths(primitive?.GetAttribute("stddeviation"), viewport.Width) is [var deviation, ..] ? Math.Max(deviation, 0) : fallback;

        if (Find("fedropshadow") is { } drop)
        {
            var declarations = Declarations(drop);
            var color = Color(declarations.GetValueOrDefault("flood-color", "black"), style);
            var opacity = Fraction(declarations.GetValueOrDefault("flood-opacity"), 1);
            return color is null || !(opacity > 0) ? null : new SvgShadow(
                Length(drop.GetAttribute("dx"), viewport.Width, 2), Length(drop.GetAttribute("dy"), viewport.Height, 2), Deviation(drop, 2), color, opacity);
        }

        if (Find("fegaussianblur") is not { } blur)
        {
            return null;
        }

        var merged = primitives.Any(primitive => primitive.Name == "femerge"
            && primitive.Children.OfType<HtmlElement>().Any(node => string.Equals(node.GetAttribute("in"), "SourceGraphic", StringComparison.OrdinalIgnoreCase)));
        if (!string.Equals(blur.GetAttribute("in"), "SourceAlpha", StringComparison.OrdinalIgnoreCase))
        {
            // A blur of the element itself, unless something else is merged with it.
            return merged ? null : new SvgShadow(0, 0, Deviation(blur, 0), null, 1);
        }

        if (!merged)
        {
            return null;
        }

        var offset = Find("feoffset");
        var flood = Find("feflood") is { } f ? Declarations(f) : [];
        var slope = primitives.SelectMany(primitive => primitive.Children.OfType<HtmlElement>()).FirstOrDefault(node => node.Name == "fefunca")?.GetAttribute("slope");
        var shadowColor = Color(flood.GetValueOrDefault("flood-color", "black"), style);
        var shadowOpacity = Fraction(flood.GetValueOrDefault("flood-opacity"), 1) * Math.Clamp(Fraction(slope, 1), 0, 1);
        return shadowColor is null || !(shadowOpacity > 0) ? null : new SvgShadow(
            Length(offset?.GetAttribute("dx"), viewport.Width, 0), Length(offset?.GetAttribute("dy"), viewport.Height, 0), Deviation(blur, 0), shadowColor, shadowOpacity);
    }
}
