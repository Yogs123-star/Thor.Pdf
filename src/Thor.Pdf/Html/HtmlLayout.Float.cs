// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Thor.Pdf.Drawing;

namespace Thor.Pdf.Html;

/// <summary>
/// Floats (CSS 2.1, 9.5) and absolutely positioned boxes (9.6). A float is laid at the current line, against the left
/// or right edge, and the blocks and lines that start beside it are narrowed until its bottom. An absolutely
/// positioned box is laid out once its containing block is: the nearest positioned ancestor's padding box, or the page.
/// </summary>
// shortcut: lines are narrowed block by block, not line by line, so a paragraph that starts beside a float keeps the
// narrow width below it; a float's margins are dropped; relative positioning moves nothing (it only makes a
// containing block); a bottom-only absolute box stays at its static place; fixed is taken as absolute on the first page.
internal sealed partial class HtmlLayout
{
    private readonly List<Absolute> _absolutes = [];
    private readonly List<Box> _positioned = [];
    private bool _measuring;

    /// <summary>What floats take from a container's left and right edges, down to <see cref="Bottom"/>.</summary>
    private sealed record FloatBand(double Left = 0, double Right = 0, double Bottom = double.MinValue);

    /// <summary>
    /// An absolutely positioned box waiting for its <c>Container</c> (the positioned box it is placed in; null for the
    /// page), with <c>Static</c> and <c>StaticLeft</c>, where it would have started in the flow.
    /// </summary>
    private sealed record Absolute(HtmlElement Element, CssComputedStyle Style, double Static, double StaticLeft, double StaticWidth,
        TextLines Lines, string? Link, Box? Container);

    private FloatBand LayoutFloat(HtmlElement child, CssComputedStyle style, double left, double width, FloatBand band, InlineContext context)
    {
        var available = Math.Max(1, width - band.Left - band.Right);
        var floatWidth = Math.Min(available, OuterWidth(child, style, width, available));
        var x = style.Float == "left" ? left + band.Left : left + width - band.Right - floatWidth;
        var top = _y;
        var bottom = LayoutOutOfFlow(child, style, x, floatWidth, top, context.Lines, context.Link);
        // A float that comes after one still beside the lines goes on the same band; else a new band starts at it.
        var current = band.Bottom > top + Epsilon ? band : new FloatBand(Bottom: top);
        return style.Float == "left"
            ? current with { Left = x + floatWidth - left, Bottom = Math.Max(current.Bottom, bottom) }
            : current with { Right = left + width - x, Bottom = Math.Max(current.Bottom, bottom) };
    }

    /// <summary>A box's border-box width: as asked, or as wide as its content wants within <paramref name="available"/>.</summary>
    private double OuterWidth(HtmlElement element, CssComputedStyle style, double containingWidth, double available)
    {
        var horizontal = Resolve(style.Padding.Left, containingWidth) + Resolve(style.Padding.Right, containingWidth) + style.BorderWidth.Left + style.BorderWidth.Right;
        if (style.Width.Unit is CssUnit.Point or CssUnit.Percent)
        {
            return Resolve(style.Width, containingWidth) + horizontal;
        }

        var (_, max) = element.Name is "img" || (element.Name == "svg" && element.IsSvg) ? (0.0, ImageWidth(element, style, containingWidth) + horizontal)
            : MeasureBox(element, style, margins: false);
        return Math.Min(Math.Max(1, available), max);
    }

    /// <summary>The width an image is drawn at: what its run takes.</summary>
    private double ImageWidth(HtmlElement element, CssComputedStyle style, double containingWidth)
    {
        var inline = new InlineContent(_vertical);
        AddImage(element, style, default, inline, containingWidth);
        return inline.Runs.Where(run => run.IsObject).Select(run => run.ImageWidth).DefaultIfEmpty(0).Max();
    }

    /// <summary>Lays out a box outside the flow at (<paramref name="x"/>, <paramref name="top"/>); the flow is left as it was. Its bottom.</summary>
    private double LayoutOutOfFlow(HtmlElement element, CssComputedStyle style, double x, double width, double top, TextLines lines, string? link)
    {
        var (y, positive, negative, breakPending) = (_y, _positiveMargin, _negativeMargin, _breakPending);
        var awaiting = _awaitingTop.ToList();
        _awaitingTop.Clear();
        (_y, _positiveMargin, _negativeMargin, _breakPending) = (top, 0, 0, false);
        double bottom;
        if (element.Name is "img" || (element.Name == "svg" && element.IsSvg))
        {
            var inline = new InlineContent(_vertical);
            AddImage(element, style, new InlineContext(lines, null, link), inline, width);
            if (inline.Runs.Count > 0)
            {
                LayoutLines(inline.Runs, style, x, width, first: false);
            }

            bottom = _y;
        }
        else
        {
            bottom = LayoutBlock(element, style, x, width, lines, link, width).Bottom;
        }

        (_y, _positiveMargin, _negativeMargin, _breakPending) = (y, positive, negative, breakPending);
        _awaitingTop.AddRange(awaiting);
        return bottom;
    }

    /// <summary>Lays out the absolutely positioned boxes placed in <paramref name="container"/> (null: the page), now that it is laid out.</summary>
    private void PlaceAbsolutes(Box? container)
    {
        // A block laid out again (to keep it with the next) adds its absolute boxes again: the last one stands.
        foreach (var absolute in _absolutes.Where(a => a.Container == container).Reverse().DistinctBy(a => a.Element).Reverse().ToList())
        {
            _absolutes.RemoveAll(a => a.Element == absolute.Element);
            var style = absolute.Style;
            var (x0, y0, w, h) = container is { Top: { } boxTop }
                ? (container.Left + container.Style.BorderWidth.Left, boxTop + container.Style.BorderWidth.Top,
                    container.Width - container.Style.BorderWidth.Left - container.Style.BorderWidth.Right,
                    container.Bottom - boxTop - container.Style.BorderWidth.Top - container.Style.BorderWidth.Bottom)
                : (0.0, -_margin.Top, _pageWidth, _pageHeight);
            var inset = style.Inset;
            double? Offset(CssLength length, double reference) => length.Unit == CssUnit.Auto ? null : Resolve(length, reference);
            var (left, right, top) = (Offset(inset.Left, w), Offset(inset.Right, w), Offset(inset.Top, h));
            var width = left is { } l && right is { } r && style.Width.Unit == CssUnit.Auto
                ? Math.Max(1, w - l - r)
                : OuterWidth(absolute.Element, style, w, Math.Max(1, w - (left ?? 0) - (right ?? 0)));
            var x = left is { } fromLeft ? x0 + fromLeft : right is { } fromRight ? x0 + w - fromRight - width : absolute.StaticLeft;
            var y = top is { } fromTop ? y0 + fromTop : absolute.Static;
            LayoutOutOfFlow(absolute.Element, style, x, width, y, absolute.Lines, absolute.Link);
        }
    }
}
