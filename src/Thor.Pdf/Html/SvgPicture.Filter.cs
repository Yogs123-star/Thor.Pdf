// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Thor.Pdf.Drawing;

namespace Thor.Pdf.Html;

/// <summary>
/// Filters (Filter Effects 1, 15): of their primitives, an <c>feDropShadow</c> is drawn, as a sharp shadow: the
/// element's shapes and text again, moved by its <c>dx</c> and <c>dy</c> and filled with its <c>flood-color</c> and
/// <c>flood-opacity</c>, under the element. Every other primitive leaves the element drawn as it is.
/// </summary>
/// <remarks>
/// shortcut: the shadow is not blurred, PDF having no blur (stdDeviation is left out); it is the area of the shapes and
/// the text, whatever their fill, without their strokes; primitiveUnits objectBoundingBox, the filter region and every other
/// primitive (feGaussianBlur, feOffset, feColorMatrix...) are left out; upgrade when real drawings need them.
/// </remarks>
internal sealed partial class SvgPicture
{
    private void Shadow(PdfCanvas canvas, HtmlElement filter, HtmlElement element, SvgMatrix matrix, SvgStyle style, (double Width, double Height) viewport, int uses)
    {
        if (filter.Children.OfType<HtmlElement>().FirstOrDefault(child => child is { IsSvg: true, Name: "fedropshadow" }) is not { } shadow)
        {
            return;
        }

        var declarations = Declarations(shadow);
        var opacity = Fraction(declarations.GetValueOrDefault("flood-opacity"), 1);
        if (Color(declarations.GetValueOrDefault("flood-color", "black"), style) is not { } color || !(opacity > 0))
        {
            return;
        }

        var moved = matrix.Times(SvgMatrix.Translate(Length(shadow.GetAttribute("dx"), viewport.Width, 2), Length(shadow.GetAttribute("dy"), viewport.Height, 2)));
        canvas.SaveState();

        // The element's shapes drawn white make the soft mask the shadow's colour is painted through.
        var white = _white;
        _white = true;
        canvas.SetSoftMask(_frame.Left, _frame.Bottom, _frame.Right, _frame.Top, mask => Content(mask, element, moved, style, viewport, uses + 1));
        _white = white;
        canvas.SetFillColor(color);
        Opacity(canvas, opacity);
        canvas.Rectangle(_frame.Left, _frame.Bottom, _frame.Right - _frame.Left, _frame.Top - _frame.Bottom).Fill();
        canvas.RestoreState();
    }
}
