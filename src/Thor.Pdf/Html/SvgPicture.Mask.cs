// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Thor.Pdf.Drawing;

namespace Thor.Pdf.Html;

/// <summary>How a shape or a text is painted: as PDF paints a path, or the glyphs of a text object.</summary>
internal enum SvgPainting
{
    Fill,
    Stroke,
    FillAndStroke,
    Clip,
}

/// <summary>The fonts, in order of preference, for a list of families, a weight and a style.</summary>
internal delegate IReadOnlyList<HtmlFont> SvgFonts(IReadOnlyList<string> families, int weight, string style);

/// <summary>
/// Clipping paths and masks (CSS Masking 1, 6 and 7). A <c>clipPath</c> of shapes, perhaps through <c>use</c>, is their
/// outlines as one clip, mapped into the page's space; one that holds text is drawn white in a soft mask. A
/// <c>mask</c> is its content drawn in a soft mask, whose luminosity is the opacity of what it masks.
/// </summary>
/// <remarks>
/// shortcut: a clip of several shapes is their union only when they wind the same way (one fill rule for all, the
/// nonzero one unless all of them are evenodd); a clipPath or mask of objectBoundingBox units counts only for a shape or
/// a text, and is left out for a group or a use; the mask region (x, y, width, height) is left out, and a mask is
/// luminance in sRGB, as mask-type: luminance with color-interpolation: sRGB; upgrade when real drawings need them.
/// </remarks>
internal sealed partial class SvgPicture
{
    // The clipping paths and masks being drawn: one that uses itself, at any depth, is left out there.
    private readonly HashSet<HtmlElement> _active = [];

    // The box the picture is drawn in, in the page's space: soft masks cover it.
    private (double Left, double Bottom, double Right, double Top) _frame;

    // Drawing a clipping path in a soft mask: shapes and text fill white, and nothing else is painted.
    private bool _white;

    /// <summary>The <paramref name="kind"/> element the <c>url()</c> of <paramref name="property"/> names, now in use; null when none.</summary>
    private HtmlElement? Target(Dictionary<string, string> declarations, string property, string kind)
    {
        if (!declarations.TryGetValue(property, out var value) || Reference(value) is not { } id || _find(id) is not { IsSvg: true } target
            || target.Name != kind || !_active.Add(target))
        {
            return null;
        }

        return target;
    }

    /// <summary>
    /// Clips to <paramref name="clipPath"/> what <paramref name="element"/> draws through <paramref name="matrix"/>;
    /// false when it clips everything away.
    /// </summary>
    private bool Clip(PdfCanvas canvas, HtmlElement clipPath, HtmlElement element, SvgMatrix matrix, (double Width, double Height) viewport, int uses)
    {
        if (Units(clipPath, "clippathunits", element, matrix, viewport) is not { } space)
        {
            return true;
        }

        var declarations = Declarations(clipPath);
        var style = _initial.With(declarations);
        var outline = new List<SvgSegment>();
        var text = false;
        var evenOdd = true;
        foreach (var child in clipPath.Children.OfType<HtmlElement>())
        {
            if (!child.IsSvg || !_budget.Take(SvgBudget.Shape))
            {
                continue;
            }

            var own = Declarations(child);
            if (own.GetValueOrDefault("display") == "none" || own.GetValueOrDefault("visibility") is "hidden" or "collapse")
            {
                continue;
            }

            var (shape, at) = (child, space.Times(Transform(child.GetAttribute("transform")) ?? SvgMatrix.Identity));
            if (child.Name == "use" && (child.GetAttribute("href") ?? child.GetAttribute("xlink:href")) is ['#', .. var id] && _find(id) is { IsSvg: true } used)
            {
                at = at.Times(SvgMatrix.Translate(Length(child.GetAttribute("x"), viewport.Width, 0), Length(child.GetAttribute("y"), viewport.Height, 0)))
                    .Times(Transform(used.GetAttribute("transform")) ?? SvgMatrix.Identity);
                (shape, own) = (used, Declarations(used));
            }

            text |= shape.Name == "text";
            if (Shapes.Contains(shape.Name) && shape.Name != "line")
            {
                var rule = own.GetValueOrDefault("clip-rule") ?? declarations.GetValueOrDefault("clip-rule");
                evenOdd &= rule == "evenodd";
                outline.AddRange(Outline(shape, viewport).Select(s => Map(s, at)));
            }
        }

        if (text)
        {
            // Glyphs and paths cannot make one clip: the clipPath is drawn white, as a mask.
            _white = true;
            canvas.SetSoftMask(_frame.Left, _frame.Bottom, _frame.Right, _frame.Top, mask => Children(mask, clipPath, space, style, viewport, uses + 1));
            _white = false;
            return true;
        }

        if (outline.Count == 0)
        {
            return false;
        }

        if (!Drawable(SvgMatrix.Identity, outline))
        {
            return true;
        }

        Trace(canvas, outline);
        canvas.Clip(evenOdd);
        return true;
    }

    /// <summary>Masks with <paramref name="mask"/> what <paramref name="element"/> draws through <paramref name="matrix"/>.</summary>
    private bool Mask(PdfCanvas canvas, HtmlElement mask, HtmlElement element, SvgMatrix matrix, (double Width, double Height) viewport, int uses)
    {
        if (Units(mask, "maskcontentunits", element, matrix, viewport) is { } space)
        {
            var white = _white;
            _white = false;
            canvas.SetSoftMask(_frame.Left, _frame.Bottom, _frame.Right, _frame.Top,
                content => Children(content, mask, space, _initial.With(Declarations(mask)), viewport, uses + 1));
            _white = white;
        }

        return true;
    }

    /// <summary>
    /// The space the content of a clipPath or mask is in: the element's user space, perhaps transformed, or its
    /// bounding box when <paramref name="units"/> says objectBoundingBox; null when it has none.
    /// </summary>
    private SvgMatrix? Units(HtmlElement target, string units, HtmlElement element, SvgMatrix matrix, (double Width, double Height) viewport)
    {
        if (target.GetAttribute(units) == "objectBoundingBox")
        {
            var box = element.Name == "text" ? TextExtent(element, _initial.With(Declarations(element)), viewport)
                : Shapes.Contains(element.Name) ? Extent(Outline(element, viewport)) : null;
            if (box is not { Width: > 0, Height: > 0 } b)
            {
                return null;
            }

            matrix = matrix.Times(SvgMatrix.Translate(b.Left, b.Top)).Times(SvgMatrix.Scale(b.Width, b.Height));
        }

        // A clipPath's own transform applies; a mask has none.
        return target.Name == "clippath" && Transform(target.GetAttribute("transform")) is { } own ? matrix.Times(own) : matrix;
    }

    private static SvgSegment Map(SvgSegment s, SvgMatrix m)
    {
        var (x1, y1) = m.Apply(s.X1, s.Y1);
        var (x2, y2) = m.Apply(s.X2, s.Y2);
        var (x3, y3) = m.Apply(s.X3, s.Y3);
        return s with { X1 = x1, Y1 = y1, X2 = x2, Y2 = y2, X3 = x3, Y3 = y3 };
    }
}
