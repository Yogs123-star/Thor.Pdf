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
/// <c>feGaussianBlur</c> of the element itself draws eight faint copies around it, under it drawn sharp.
/// </summary>
/// <remarks>
/// shortcut: a blur is a few copies, not a Gaussian, and any other primitive (feColorMatrix, feTurbulence,
/// feComposite...), primitiveUnits objectBoundingBox and the filter region are left out, the element drawn as it is;
/// upgrade when real drawings need them.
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

    /// <summary>Draws under <paramref name="element"/> the shadow or the blur <paramref name="filter"/> makes of it, if any.</summary>
    private void Shadow(PdfCanvas canvas, HtmlElement filter, HtmlElement element, SvgMatrix matrix, SvgStyle style, (double Width, double Height) viewport, int uses)
    {
        if (ShadowOf(filter, style, viewport) is not { } shadow)
        {
            return;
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

            return;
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
