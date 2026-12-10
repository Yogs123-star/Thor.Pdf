// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using Thor.Pdf.Drawing;

namespace Thor.Pdf.Html;

/// <summary>
/// The work the SVG drawings of one document may cost, shared by all of them: each element visited counts one, each
/// character of a path or points list one more, each shape painted <see cref="Shape"/>, so that uses of uses, and long
/// paths used again and again, end, and the content they write stays within tens of megabytes.
/// </summary>
internal sealed class SvgBudget
{
    /// <summary>What painting a shape costs: at most 100 000 of them in a document.</summary>
    public const long Shape = 50;

    private const long Limit = 5_000_000;
    private long _spent;

    /// <summary>Spends <paramref name="cost"/>; false, and nothing more drawn, once the budget is spent.</summary>
    public bool Take(long cost)
    {
        _spent += cost;
        return _spent <= Limit;
    }
}

/// <summary>An affine matrix as PDF writes it: x' = A x + C y + E, y' = B x + D y + F.</summary>
internal readonly record struct SvgMatrix(double A, double B, double C, double D, double E, double F)
{
    public static SvgMatrix Identity { get; } = new(1, 0, 0, 1, 0, 0);

    /// <summary>This matrix applied after <paramref name="inner"/>.</summary>
    public SvgMatrix Times(SvgMatrix inner) => new(
        (A * inner.A) + (C * inner.B), (B * inner.A) + (D * inner.B), (A * inner.C) + (C * inner.D), (B * inner.C) + (D * inner.D),
        (A * inner.E) + (C * inner.F) + E, (B * inner.E) + (D * inner.F) + F);

    public static SvgMatrix Translate(double x, double y) => new(1, 0, 0, 1, x, y);

    public static SvgMatrix Scale(double x, double y) => new(x, 0, 0, y, 0, 0);

    /// <summary>The point (<paramref name="x"/>, <paramref name="y"/>) maps to.</summary>
    public (double X, double Y) Apply(double x, double y) => ((A * x) + (C * y) + E, (B * x) + (D * y) + F);
}

/// <summary>A box in user units, y growing downwards; it may have no width or no height.</summary>
internal readonly record struct SvgBox(double Left, double Top, double Right, double Bottom)
{
    public double Width => Right - Left;

    public double Height => Bottom - Top;

    public SvgBox Inflate(double by) => new(Left - by, Top - by, Right + by, Bottom + by);
}

/// <summary>
/// An <c>svg</c> element drawn as PDF paths: <c>rect</c>, <c>circle</c>, <c>ellipse</c>, <c>line</c>,
/// <c>polyline</c>, <c>polygon</c> and <c>path</c>, in <c>g</c>, <c>a</c>, nested <c>svg</c> and <c>use</c> (of a
/// shape, a group or a <c>symbol</c>), with <c>transform</c>, <c>viewBox</c> and <c>preserveAspectRatio</c>, and the
/// fill and stroke properties, written as attributes or in a <c>style</c> attribute; <c>text</c> as
/// SvgPicture.Text.cs, gradients as SvgPicture.Gradient.cs and clipping paths and masks as SvgPicture.Mask.cs say.
/// Lengths are CSS pixels, three quarters of a point.
/// </summary>
/// <remarks>
/// shortcut: no markers or patterns, which are left out, and of the filters only shadows, blurs and the chains
/// SvgPicture.Filter.cs says; <c>image</c> draws JPEG, PNG and WebP images, not SVG ones;
/// <c>opacity</c> multiplies the fill and stroke opacities of each shape, and <c>mix-blend-mode</c> blends each shape,
/// rather than making a group; an <c>em</c> length is 16 pixels; upgrade when real documents need them.
/// </remarks>
internal sealed partial class SvgPicture : PdfPicture
{
    /// <summary>The CSS pixels in a point.</summary>
    private const double PixelsPerPoint = 4.0 / 3;

    private const int MaxUseDepth = 16;

    // Nested viewports clip with one more saved state each; deeper ones are not clipped.
    private const int MaxClipDepth = 8;

    // Larger coordinates are left out rather than written: no reader draws them anyway.
    private const double MaxCoordinate = 1e9;

    private static readonly HashSet<string> Containers = ["g", "a", "svg", "switch"];

    private static readonly PdfColor White = PdfColor.Gray(1);

    private static readonly HashSet<string> Shapes = ["rect", "circle", "ellipse", "line", "polyline", "polygon", "path"];

    private readonly HtmlElement _root;
    private readonly Func<string, HtmlElement?> _find;
    private readonly SvgBudget _budget;
    private readonly SvgFonts? _fonts;
    private readonly SvgStyle _initial;
    private readonly Func<string, PdfImage?>? _images;
    private readonly List<(CssSelector Selector, int Order, bool Important, string Name, string Value)> _sheet;
    private readonly Dictionary<HtmlElement, List<(string Name, string Value)>> _sheetCache = [];
    private int _clips;

    private SvgPicture(HtmlElement root, Func<string, HtmlElement?> find, SvgStyle initial, SvgBudget budget, SvgFonts? fonts, Func<string, PdfImage?>? images)
    {
        _root = root;
        _images = images;
        _sheet = ReadSheet(root);
        _find = find;
        _initial = initial;
        _budget = budget;
        _fonts = fonts;
        ViewBox = ReadViewBox(root.GetAttribute("viewbox"));
        Width = Absolute(root.GetAttribute("width"));
        Height = Absolute(root.GetAttribute("height"));
    }

    /// <summary>The width its <c>width</c> attribute gives, in points; null when it has none, or a percentage.</summary>
    public double? Width { get; }

    /// <summary>The height its <c>height</c> attribute gives, in points; null when it has none, or a percentage.</summary>
    public double? Height { get; }

    /// <summary>Its width over its height, from its size or else its <c>viewBox</c>; null when neither gives it.</summary>
    public double? Ratio => (Width, Height) is ({ } w and > 0, { } h and > 0) ? w / h
        : ViewBox is { } box ? box.Width / box.Height : null;

    private (double X, double Y, double Width, double Height)? ViewBox { get; }

    /// <summary>
    /// The picture <paramref name="svg"/> draws: <paramref name="find"/> gives the elements that <c>use</c> and paints
    /// name by their id, <paramref name="style"/> (of the <c>svg</c> element) the colour <c>currentColor</c> starts as
    /// and the font its text starts in, drawn in the fonts <paramref name="fonts"/> gives; the drawings of a document
    /// share <paramref name="budget"/>.
    /// </summary>
    public static SvgPicture Create(HtmlElement svg, Func<string, HtmlElement?> find, CssComputedStyle style, SvgBudget budget, SvgFonts? fonts, Func<string, PdfImage?>? images = null) =>
        new(svg, find, SvgStyle.Initial(style.Color, style.FontFamily, style.FontSize * PixelsPerPoint, style.FontWeight, style.FontStyle), budget, fonts, images);

    /// <summary>The picture of an SVG file, its text in 16 pixel serif to start with; null when it holds no <c>svg</c> element.</summary>
    public static SvgPicture? Read(byte[] data, SvgBudget budget, SvgFonts? fonts, Func<string, PdfImage?>? images = null)
    {
        string text;
        try
        {
            text = new System.Text.UTF8Encoding(false, true).GetString(data);
        }
        catch (System.Text.DecoderFallbackException)
        {
            return null;
        }

        if (!text.Contains("<svg", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var document = HtmlDocument.Parse(text);
        if (document.Root.Descendants().FirstOrDefault(element => element.IsSvg && element.Name == "svg") is not { } svg)
        {
            return null;
        }

        var ids = new Dictionary<string, HtmlElement>(StringComparer.Ordinal);
        foreach (var element in svg.Descendants())
        {
            if (element.GetAttribute("id") is { Length: > 0 } id)
            {
                ids.TryAdd(id, element);
            }
        }

        return new SvgPicture(svg, id => ids.GetValueOrDefault(id), SvgStyle.Initial(PdfColor.Gray(0), ["serif"], 16, 400, "normal"), budget, fonts, images);
    }

    /// <inheritdoc/>
    public override void Draw(PdfCanvas canvas, double x, double y, double width, double height)
    {
        canvas.SaveState();
        canvas.Rectangle(x, y, width, height).Clip();
        _frame = (x, y, x + width, y + height);

        // In CSS pixels, y growing downwards from the top left corner of the viewport; the root's transform applies
        // there, outside its viewBox.
        var matrix = new SvgMatrix(1, 0, 0, -1, x, y + height).Times(SvgMatrix.Scale(1 / PixelsPerPoint, 1 / PixelsPerPoint));
        if (Transform(_root.GetAttribute("transform")) is { } own)
        {
            matrix = matrix.Times(own);
        }

        (double Width, double Height) viewport = (width * PixelsPerPoint, height * PixelsPerPoint);
        if (ViewBox is { } box)
        {
            matrix = matrix.Times(Fit(box, _root.GetAttribute("preserveaspectratio"), viewport.Width, viewport.Height));
            viewport = (box.Width, box.Height);
        }

        _clips = 0;
        var style = _initial.With(Declarations(_root));
        Children(canvas, _root, matrix, style, viewport, 0);
        canvas.RestoreState();
    }

    private void Children(PdfCanvas canvas, HtmlElement element, SvgMatrix matrix, SvgStyle style, (double Width, double Height) viewport, int uses)
    {
        foreach (var child in element.Children)
        {
            // Every child counts, those a use visits again too, so that uses of uses cannot multiply without end.
            if (!_budget.Take(1))
            {
                return;
            }

            if (child is HtmlElement { IsSvg: true } svg && Drawn(svg.Name))
            {
                Element(canvas, svg, matrix, style, viewport, uses);
                if (element.Name == "switch")
                {
                    return; // shortcut: a switch draws its first child that can be drawn, whatever its conditions
                }
            }
        }
    }

    private static bool Drawn(string name) => Containers.Contains(name) || Shapes.Contains(name) || name is "use" or "text" or "image";

    private void Element(PdfCanvas canvas, HtmlElement element, SvgMatrix matrix, SvgStyle parent, (double Width, double Height) viewport, int uses)
    {
        var name = element.Name;

        var declarations = Declarations(element);
        if (declarations.TryGetValue("display", out var display) && display == "none")
        {
            return;
        }

        var style = parent.With(declarations);
        if (Transform(element.GetAttribute("transform")) is { } transform)
        {
            matrix = matrix.Times(transform);
        }

        // shortcut: a blend mode applies to each shape of the element, not to the element drawn as one group.
        var blend = !_white && declarations.TryGetValue("mix-blend-mode", out var mode) && BlendMode(mode) is { } pdfMode and not "Normal" ? pdfMode : null;
        if (blend is not null)
        {
            canvas.SaveState().SetBlendMode(blend);
        }

        try
        {
            Draw(canvas, element, matrix, style, declarations, viewport, uses);
        }
        finally
        {
            if (blend is not null)
            {
                canvas.RestoreState();
            }
        }
    }

    private void Draw(PdfCanvas canvas, HtmlElement element, SvgMatrix matrix, SvgStyle style, Dictionary<string, string> declarations, (double Width, double Height) viewport, int uses)
    {

        var clip = Target(declarations, "clip-path", "clippath");
        var mask = Target(declarations, "mask", "mask");
        var filter = _white || _shadow is not null ? null : Target(declarations, "filter", "filter"); // A clipPath or a shadow casts none.
        if (clip is null && mask is null && filter is null)
        {
            Content(canvas, element, matrix, style, viewport, uses);
            return;
        }

        canvas.SaveState();
        if ((clip is null || Clip(canvas, clip, element, matrix, viewport, uses)) && (mask is null || Mask(canvas, mask, element, matrix, viewport, uses)))
        {
            if (filter is not null && Shadow(canvas, filter, element, matrix, style, viewport, uses) is { } effect)
            {
                Effect(canvas, effect, element, matrix, style, viewport, uses);
            }
            else
            {
                Content(canvas, element, matrix, style, viewport, uses);
            }
        }

        canvas.RestoreState();
        foreach (var used in (ReadOnlySpan<HtmlElement?>)[clip, mask, filter])
        {
            _ = used is not null && _active.Remove(used);
        }
    }

    // What the element draws, once clipped and masked.
    private void Content(PdfCanvas canvas, HtmlElement element, SvgMatrix matrix, SvgStyle style, (double Width, double Height) viewport, int uses)
    {
        var name = element.Name;
        switch (name)
        {
            case "g" or "a" or "switch":
                Children(canvas, element, matrix, style, viewport, uses);
                break;
            case "svg":
                Viewport(canvas, element, element, matrix, style, viewport, uses);
                break;
            case "use":
                Use(canvas, element, matrix, style, viewport, uses);
                break;
            case "text":
                Text(canvas, element, matrix, style, viewport);
                break;
            case "image":
                Image(canvas, element, matrix, style, viewport);
                break;
            default:
                var data = element.GetAttribute(name == "path" ? "d" : "points");
                if (_budget.Take((data?.Length ?? 0) + SvgBudget.Shape))
                {
                    var outline = Outline(element, viewport);
                    if (outline.Count > 0 && Drawable(matrix, outline))
                    {
                        Paint(canvas, matrix, style, Extent(outline), viewport, fillable: name != "line", (c, painting) =>
                        {
                            Trace(c, outline);
                            _ = painting switch
                            {
                                SvgPainting.Fill => c.Fill(style.EvenOdd),
                                SvgPainting.Stroke => c.Stroke(),
                                SvgPainting.FillAndStroke => c.FillAndStroke(style.EvenOdd),
                                _ => c.Clip(style.EvenOdd),
                            };
                        });
                    }
                }

                break;
        }
    }

    // A nested svg, or a symbol drawn by a use: a new viewport at x, y, its viewBox fitted into it.
    private void Viewport(
        PdfCanvas canvas, HtmlElement sizing, HtmlElement content, SvgMatrix matrix, SvgStyle style, (double Width, double Height) viewport, int uses)
    {
        var x = Length(sizing.GetAttribute("x"), viewport.Width, 0);
        var y = Length(sizing.GetAttribute("y"), viewport.Height, 0);
        var width = Length(sizing.GetAttribute("width"), viewport.Width, viewport.Width);
        var height = Length(sizing.GetAttribute("height"), viewport.Height, viewport.Height);
        if (width <= 0 || height <= 0)
        {
            return;
        }

        matrix = matrix.Times(SvgMatrix.Translate(x, y));

        // Clipped to its box, as overflow: hidden does: the clip is set through the box's matrix, which is then undone,
        // each shape bringing its own.
        var undo = Inverse(matrix);
        var clip = _clips < MaxClipDepth && undo is not null && Drawable(matrix, []) && width <= MaxCoordinate && height <= MaxCoordinate;
        if (clip)
        {
            _clips++;
            canvas.SaveState();
            canvas.Transform(matrix.A, matrix.B, matrix.C, matrix.D, matrix.E, matrix.F);
            canvas.Rectangle(0, 0, width, height).Clip();
            var back = undo!.Value;
            canvas.Transform(back.A, back.B, back.C, back.D, back.E, back.F);
        }

        if (ReadViewBox(content.GetAttribute("viewbox")) is { } box)
        {
            matrix = matrix.Times(Fit(box, content.GetAttribute("preserveaspectratio"), width, height));
            viewport = (box.Width, box.Height);
        }
        else
        {
            viewport = (width, height);
        }

        Children(canvas, content, matrix, style, viewport, uses);
        if (clip)
        {
            canvas.RestoreState();
            _clips--;
        }
    }

    /// <summary>
    /// An <c>image</c>: a JPEG, PNG or WebP image fitted into its box by <c>preserveAspectRatio</c>, its size its own
    /// in pixels when the box gives none. Images are loaded as the page's are; one that cannot be loaded is left out.
    /// </summary>
    // shortcut: an SVG image is not drawn inside a drawing; slice is fitted as meet.
    private void Image(PdfCanvas canvas, HtmlElement element, SvgMatrix matrix, SvgStyle style, (double Width, double Height) viewport)
    {
        if (_white || _images is null || !_budget.Take(SvgBudget.Shape)
            || (element.GetAttribute("href") ?? element.GetAttribute("xlink:href")) is not { Length: > 0 } href || _images(href) is not { } image)
        {
            return;
        }

        var x = Length(element.GetAttribute("x"), viewport.Width, 0);
        var y = Length(element.GetAttribute("y"), viewport.Height, 0);
        var width = Length(element.GetAttribute("width"), viewport.Width, image.Width);
        var height = Length(element.GetAttribute("height"), viewport.Height, image.Height);
        if (width <= 0 || height <= 0 || width > MaxCoordinate || height > MaxCoordinate)
        {
            return;
        }

        var placed = matrix.Times(SvgMatrix.Translate(x, y)).Times(Fit((0, 0, image.Width, image.Height), element.GetAttribute("preserveaspectratio"), width, height));
        if (!Drawable(placed, []))
        {
            return;
        }

        canvas.SaveState();
        canvas.Transform(placed.A, placed.B, placed.C, placed.D, placed.E, placed.F);
        if (style.Opacity < 1)
        {
            canvas.SetFillOpacity(style.Opacity);
        }

        // In the image's pixels, y down: drawn from its bottom edge up, so that it is upright once flipped.
        canvas.DrawImage(image, 0, image.Height, image.Width, -image.Height);
        canvas.RestoreState();
    }

    private void Use(PdfCanvas canvas, HtmlElement use, SvgMatrix matrix, SvgStyle style, (double Width, double Height) viewport, int uses)
    {
        var href = use.GetAttribute("href") ?? use.GetAttribute("xlink:href");
        if (uses >= MaxUseDepth || href is not ['#', .. var id] || _find(id) is not { IsSvg: true } target || target == _root)
        {
            return;
        }

        if (target.Name == "symbol")
        {
            var symbolStyle = style.With(Declarations(target));
            Viewport(canvas, use, target, matrix, symbolStyle, viewport, uses + 1);
            return;
        }

        var x = Length(use.GetAttribute("x"), viewport.Width, 0);
        var y = Length(use.GetAttribute("y"), viewport.Height, 0);
        Element(canvas, target, matrix.Times(SvgMatrix.Translate(x, y)), style, viewport, uses + 1);
    }

    /// <summary>
    /// Paints what <paramref name="emit"/> draws in the user space of <paramref name="matrix"/>, whose points lie in
    /// <paramref name="extent"/>: filled, then stroked, each with a colour or a gradient. Inside a clipping path drawn as
    /// a mask, only the fill counts, in white.
    /// </summary>
    private void Paint(
        PdfCanvas canvas, SvgMatrix matrix, SvgStyle style, SvgBox? extent, (double Width, double Height) viewport, bool fillable, Action<PdfCanvas, SvgPainting> emit)
    {
        if (!style.Visible)
        {
            return;
        }

        if (_white)
        {
            if (fillable)
            {
                canvas.SaveState().Transform(matrix.A, matrix.B, matrix.C, matrix.D, matrix.E, matrix.F).SetFillColor(White);
                emit(canvas, SvgPainting.Fill);
                canvas.RestoreState();
            }

            return;
        }

        var fillOpacity = style.FillOpacity * style.Opacity;
        var strokeOpacity = style.StrokeOpacity * style.Opacity;
        if (_shadow is { } shadow)
        {
            // In a shadow's mask: the fill and the stroke the element paints, in white, with their opacities.
            var fills = fillable && fillOpacity > 0 && style.Fill is not ("none" or "transparent");
            var stroked = style.StrokeWidth > 0 && strokeOpacity > 0 && style.Stroke is not ("none" or "transparent");
            if (fills || stroked)
            {
                canvas.SaveState().Transform(matrix.A, matrix.B, matrix.C, matrix.D, matrix.E, matrix.F).SetFillColor(White);
                Stroking(canvas.SetStrokeColor(White), style);
                Opacity(canvas, shadow * fillOpacity);
                if (shadow * strokeOpacity < 1)
                {
                    canvas.SetStrokeOpacity(shadow * strokeOpacity);
                }

                emit(canvas, fills && stroked ? SvgPainting.FillAndStroke : fills ? SvgPainting.Fill : SvgPainting.Stroke);
                canvas.RestoreState();
            }

            return;
        }

        var strokes = style.StrokeWidth > 0 && strokeOpacity > 0;
        var strokeArea = extent?.Inflate(style.StrokeWidth / 2 * Math.Max(style.MiterLimit, 1));
        var fillGradient = fillable && fillOpacity > 0 ? Gradient(style.Fill, style, extent, extent, viewport) : null;
        var fill = fillable && fillOpacity > 0 && fillGradient is null ? Resolve(style.Fill, style) : null;
        fillOpacity *= 1 - (fill?.Transparency ?? 0); // The alpha of an rgba() fill.
        var strokeGradient = strokes ? Gradient(style.Stroke, style, extent, strokeArea, viewport) : null;
        var stroke = strokes && strokeGradient is null ? Resolve(style.Stroke, style) : null;
        strokeOpacity *= 1 - (stroke?.Transparency ?? 0);
        if (fill is null && stroke is null && fillGradient is null && strokeGradient is null)
        {
            return;
        }

        if (_tint is not null)
        {
            // A filter's colour steps map the colours and their opacities.
            (fill, fillOpacity) = fill is { } f ? Tint(f, fillOpacity) : (fill, fillOpacity);
            (stroke, strokeOpacity) = stroke is { } s ? Tint(s, strokeOpacity) : (stroke, strokeOpacity);
        }

        canvas.SaveState();
        canvas.Transform(matrix.A, matrix.B, matrix.C, matrix.D, matrix.E, matrix.F);
        if (fillGradient is not null)
        {
            // The shading paints everywhere: the outline, as a clip, bounds it.
            canvas.SaveState();
            Opacity(canvas, fillOpacity);
            emit(canvas, SvgPainting.Clip);
            Shade(canvas, fillGradient, withOpacity: true);
            canvas.RestoreState();
        }
        else if (fill is { } fillColor)
        {
            canvas.SetFillColor(fillColor);
            Opacity(canvas, fillOpacity);
        }

        if (strokeGradient is not null)
        {
            if (fill is not null)
            {
                emit(canvas, SvgPainting.Fill);
            }

            // A stroke cannot clip: the stroke, drawn white in a soft mask, bounds the shading instead.
            canvas.SaveState();
            if (strokeOpacity < 1 || (fill is not null && fillOpacity < 1))
            {
                canvas.SetFillOpacity(strokeOpacity); // The shading paints with the fill's opacity: the stroke's replaces it.
            }

            var area = strokeArea!.Value;
            canvas.SetSoftMask(area.Left, area.Top, area.Right, area.Bottom, mask =>
            {
                var inverse = Inverse(strokeGradient.Matrix);
                if (strokeGradient.Opacity is { } alpha && inverse is { } back)
                {
                    var (g, a) = (strokeGradient.Matrix, strokeGradient.Area);
                    mask.Transform(g.A, g.B, g.C, g.D, g.E, g.F).SetSoftMask(a.Left, a.Top, a.Right, a.Bottom, inner => inner.PaintShading(alpha));
                    mask.Transform(back.A, back.B, back.C, back.D, back.E, back.F);
                }

                Stroking(mask.SetStrokeColor(White), style);
                emit(mask, SvgPainting.Stroke);
            });
            Shade(canvas, strokeGradient, withOpacity: false);
            canvas.RestoreState();
        }
        else if (stroke is { } strokeColor)
        {
            Stroking(canvas.SetStrokeColor(strokeColor), style);
            if (strokeOpacity < 1)
            {
                canvas.SetStrokeOpacity(strokeOpacity);
            }

            emit(canvas, fill is null ? SvgPainting.Stroke : SvgPainting.FillAndStroke);
        }
        else if (fill is not null)
        {
            emit(canvas, SvgPainting.Fill);
        }

        canvas.RestoreState();
    }

    private static void Opacity(PdfCanvas canvas, double opacity)
    {
        if (opacity < 1)
        {
            canvas.SetFillOpacity(opacity);
        }
    }

    // The shading of a gradient, over the current clip, in its own space; masked by its stops' opacities when asked.
    private static void Shade(PdfCanvas canvas, SvgGradient gradient, bool withOpacity)
    {
        var (g, a) = (gradient.Matrix, gradient.Area);
        canvas.Transform(g.A, g.B, g.C, g.D, g.E, g.F);
        if (withOpacity && gradient.Opacity is { } alpha)
        {
            canvas.SetSoftMask(a.Left, a.Top, a.Right, a.Bottom, mask => mask.PaintShading(alpha));
        }

        canvas.PaintShading(gradient.Shading);
    }

    private static void Stroking(PdfCanvas canvas, SvgStyle style)
    {
        canvas.SetLineWidth(style.StrokeWidth).SetLineCap(style.Cap).SetLineJoin(style.Join);
        if (style.MiterLimit >= 1)
        {
            canvas.SetMiterLimit(style.MiterLimit);
        }

        if (style.Dash is { } dash)
        {
            var period = dash.Sum();
            canvas.SetDash(dash, ((style.DashOffset % period) + period) % period);
        }
    }

    private static void Trace(PdfCanvas canvas, List<SvgSegment> outline)
    {
        foreach (var segment in outline)
        {
            _ = segment.Kind switch
            {
                SvgSegmentKind.Move => canvas.MoveTo(segment.X3, segment.Y3),
                SvgSegmentKind.Line => canvas.LineTo(segment.X3, segment.Y3),
                SvgSegmentKind.Curve => canvas.CurveTo(segment.X1, segment.Y1, segment.X2, segment.Y2, segment.X3, segment.Y3),
                _ => canvas.ClosePath(),
            };
        }
    }

    private static SvgMatrix? Inverse(SvgMatrix m)
    {
        var determinant = (m.A * m.D) - (m.B * m.C);
        if (determinant == 0 || !double.IsFinite(determinant))
        {
            return null;
        }

        var inverse = new SvgMatrix(
            m.D / determinant, -m.B / determinant, -m.C / determinant, m.A / determinant,
            ((m.C * m.F) - (m.D * m.E)) / determinant, ((m.B * m.E) - (m.A * m.F)) / determinant);
        return Drawable(inverse, []) ? inverse : null;
    }

    private static bool Drawable(SvgMatrix m, List<SvgSegment> outline)
    {
        static bool Small(double value) => Math.Abs(value) <= MaxCoordinate;
        if (!(Small(m.A) && Small(m.B) && Small(m.C) && Small(m.D) && Small(m.E) && Small(m.F)) || (m.A * m.D) - (m.B * m.C) == 0)
        {
            return false;
        }

        foreach (var s in outline)
        {
            if (!(Small(s.X1) && Small(s.Y1) && Small(s.X2) && Small(s.Y2) && Small(s.X3) && Small(s.Y3)))
            {
                return false;
            }
        }

        return true;
    }

    // A paint: none, a colour, currentColor, or a gradient (its first stop's colour) or pattern with what to paint without it.
    private PdfColor? Resolve(string paint, SvgStyle style)
    {
        if (paint.StartsWith("url(", StringComparison.OrdinalIgnoreCase))
        {
            var close = paint.IndexOf(')', StringComparison.Ordinal);
            if (close < 0)
            {
                return null;
            }

            var reference = paint[4..close].Trim().Trim('"', '\'');
            if (reference is ['#', .. var id] && StopColor(_find(id), style, 0) is { } stop)
            {
                return stop;
            }

            var fallback = paint[(close + 1)..].Trim().ToLowerInvariant();
            return fallback.StartsWith("url(", StringComparison.Ordinal) ? null : Color(fallback, style);
        }

        return Color(paint, style);
    }

    private static PdfColor? Color(string paint, SvgStyle style) => paint switch
    {
        "none" or "transparent" => null,
        "currentcolor" => style.Color,
        _ => CssValues.ParseColor(paint) as PdfColor?,
    };

    // The colour of a gradient's first stop, its stops perhaps taken from the gradient its href names.
    private PdfColor? StopColor(HtmlElement? gradient, SvgStyle style, int depth)
    {
        if (gradient is not { IsSvg: true, Name: "lineargradient" or "radialgradient" } || depth > MaxUseDepth)
        {
            return null;
        }

        if (gradient.Children.OfType<HtmlElement>().FirstOrDefault(child => child.Name == "stop") is { } stop)
        {
            var declarations = Declarations(stop);
            var color = declarations.GetValueOrDefault("stop-color", "black");
            return color == "currentcolor" ? style.Color : CssValues.ParseColor(color) as PdfColor? ?? PdfColor.Gray(0);
        }

        var href = gradient.GetAttribute("href") ?? gradient.GetAttribute("xlink:href");
        return href is ['#', .. var id] ? StopColor(_find(id), style, depth + 1) : null;
    }

    /// <summary>The viewBox: four numbers, its width and height positive; null otherwise.</summary>
    private static (double X, double Y, double Width, double Height)? ReadViewBox(string? value)
    {
        if (value is null)
        {
            return null;
        }

        var numbers = new SvgNumbers(value);
        numbers.SkipSpaces();
        return numbers.Number(out var x) && numbers.Number(out var y) && numbers.Number(out var width) && numbers.Number(out var height)
            && numbers.AtEnd && width > 0 && height > 0 ? (x, y, width, height) : null;
    }

    /// <summary>The matrix that fits <paramref name="box"/> into a viewport of that size, as preserveAspectRatio says.</summary>
    private static SvgMatrix Fit((double X, double Y, double Width, double Height) box, string? preserve, double width, double height)
    {
        var words = (preserve ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var align = words.Length > 0 && words[0] == "defer" ? words.Skip(1).ToArray() : words;
        var (sx, sy) = (width / box.Width, height / box.Height);
        var alignment = align.Length > 0 ? align[0].ToLowerInvariant() : "xmidymid";
        if (alignment is not ("none" or "xminymin" or "xmidymin" or "xmaxymin" or "xminymid" or "xmidymid" or "xmaxymid"
            or "xminymax" or "xmidymax" or "xmaxymax"))
        {
            (alignment, align) = ("xmidymid", []);
        }

        if (alignment != "none")
        {
            var slice = align.Length > 1 && align[1].Equals("slice", StringComparison.OrdinalIgnoreCase);
            sx = sy = slice ? Math.Max(sx, sy) : Math.Min(sx, sy);
        }

        static double Offset(string alignment, string axis, double free) =>
            alignment.Contains(axis + "mid", StringComparison.Ordinal) ? free / 2 : alignment.Contains(axis + "max", StringComparison.Ordinal) ? free : 0;
        var tx = Offset(alignment, "x", width - (box.Width * sx)) - (box.X * sx);
        var ty = Offset(alignment, "y", height - (box.Height * sy)) - (box.Y * sy);
        return new SvgMatrix(sx, 0, 0, sy, tx, ty);
    }

    /// <summary>A length in user units (CSS pixels): a number, perhaps with a unit or a percentage of <paramref name="reference"/>.</summary>
    internal static double Length(string? value, double reference, double fallback)
    {
        if (value is null)
        {
            return fallback;
        }

        var text = value.AsSpan().Trim();
        var numbers = new SvgNumbers(text);
        if (!numbers.Number(out var number))
        {
            return fallback;
        }

        return text[numbers.Position..].ToString().ToLowerInvariant() switch
        {
            "" or "px" => number,
            "pt" => number * PixelsPerPoint,
            "pc" => number * 16,
            "mm" => number * 96 / 25.4,
            "cm" => number * 96 / 2.54,
            "in" => number * 96,
            "em" => number * 16,
            "ex" => number * 8,
            "%" => number * reference / 100,
            _ => fallback,
        };
    }

    /// <summary>A length of the root in points; null when missing, a percentage or not a length.</summary>
    private static double? Absolute(string? value)
    {
        if (value is null || value.TrimEnd().EndsWith('%'))
        {
            return null;
        }

        var length = Length(value, 0, double.NaN);
        return double.IsFinite(length) && length >= 0 ? length / PixelsPerPoint : null;
    }

    private static double Diagonal((double Width, double Height) viewport) =>
        Math.Sqrt(((viewport.Width * viewport.Width) + (viewport.Height * viewport.Height)) / 2);

    /// <summary>The outline of a shape, in its user units; empty when it draws nothing.</summary>
    private static List<SvgSegment> Outline(HtmlElement element, (double Width, double Height) viewport)
    {
        double X(string name) => Length(element.GetAttribute(name), viewport.Width, 0);
        double Y(string name) => Length(element.GetAttribute(name), viewport.Height, 0);
        switch (element.Name)
        {
            case "rect":
                return Rect(element, viewport, X("x"), Y("y"), X("width"), Y("height"));
            case "circle":
                var r = Length(element.GetAttribute("r"), Diagonal(viewport), 0);
                return Ellipse(X("cx"), Y("cy"), r, r);
            case "ellipse":
                var rx = Length(element.GetAttribute("rx"), viewport.Width, double.NaN);
                var ry = Length(element.GetAttribute("ry"), viewport.Height, double.NaN);
                (rx, ry) = (double.IsNaN(rx) ? ry : rx, double.IsNaN(ry) ? rx : ry);
                return Ellipse(X("cx"), Y("cy"), rx, ry);
            case "line":
                return [SvgSegment.Move(X("x1"), Y("y1")), SvgSegment.Line(X("x2"), Y("y2"))];
            case "polyline" or "polygon":
                return Poly(element.GetAttribute("points"), element.Name == "polygon");
            default:
                return element.GetAttribute("d") is { } d ? SvgPath.Parse(d) : [];
        }
    }

    private static List<SvgSegment> Rect(HtmlElement element, (double Width, double Height) viewport, double x, double y, double width, double height)
    {
        if (!(width > 0 && height > 0))
        {
            return [];
        }

        // A negative radius is auto, as a missing one.
        var rx = Length(element.GetAttribute("rx"), viewport.Width, double.NaN) is >= 0 and var x0 ? x0 : double.NaN;
        var ry = Length(element.GetAttribute("ry"), viewport.Height, double.NaN) is >= 0 and var y0 ? y0 : double.NaN;
        (rx, ry) = (double.IsNaN(rx) ? ry : rx, double.IsNaN(ry) ? rx : ry);
        (rx, ry) = (Math.Clamp(double.IsNaN(rx) ? 0 : rx, 0, width / 2), Math.Clamp(double.IsNaN(ry) ? 0 : ry, 0, height / 2));
        if (rx == 0 || ry == 0)
        {
            return [SvgSegment.Move(x, y), SvgSegment.Line(x + width, y), SvgSegment.Line(x + width, y + height), SvgSegment.Line(x, y + height), SvgSegment.Close];
        }

        var segments = new List<SvgSegment> { SvgSegment.Move(x + rx, y), SvgSegment.Line(x + width - rx, y) };
        SvgPath.Arc(segments, x + width - rx, y, rx, ry, 0, false, true, x + width, y + ry);
        segments.Add(SvgSegment.Line(x + width, y + height - ry));
        SvgPath.Arc(segments, x + width, y + height - ry, rx, ry, 0, false, true, x + width - rx, y + height);
        segments.Add(SvgSegment.Line(x + rx, y + height));
        SvgPath.Arc(segments, x + rx, y + height, rx, ry, 0, false, true, x, y + height - ry);
        segments.Add(SvgSegment.Line(x, y + ry));
        SvgPath.Arc(segments, x, y + ry, rx, ry, 0, false, true, x + rx, y);
        segments.Add(SvgSegment.Close);
        return segments;
    }

    private static List<SvgSegment> Ellipse(double cx, double cy, double rx, double ry)
    {
        if (!(rx > 0 && ry > 0))
        {
            return [];
        }

        var segments = new List<SvgSegment> { SvgSegment.Move(cx + rx, cy) };
        SvgPath.Arc(segments, cx + rx, cy, rx, ry, 0, false, true, cx - rx, cy);
        SvgPath.Arc(segments, cx - rx, cy, rx, ry, 0, false, true, cx + rx, cy);
        segments.Add(SvgSegment.Close);
        return segments;
    }

    // The points of a polyline or polygon, an odd last number dropped (SVG 2, 10.6).
    private static List<SvgSegment> Poly(string? points, bool closed)
    {
        var segments = new List<SvgSegment>();
        var numbers = new SvgNumbers(points ?? string.Empty);
        numbers.SkipSpaces();
        while (numbers.Number(out var x) && numbers.Number(out var y))
        {
            segments.Add(segments.Count == 0 ? SvgSegment.Move(x, y) : SvgSegment.Line(x, y));
        }

        if (closed && segments.Count > 0)
        {
            segments.Add(SvgSegment.Close);
        }

        return segments;
    }

    /// <summary>A transform list (SVG 1.1, 7.6): the product of its functions, left to right; null when it is not one.</summary>
    internal static SvgMatrix? Transform(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var matrix = SvgMatrix.Identity;
        Span<double> a = stackalloc double[6];
        var text = value.AsSpan();
        var position = 0;
        while (true)
        {
            while (position < text.Length && (char.IsWhiteSpace(text[position]) || text[position] == ','))
            {
                position++;
            }

            if (position == text.Length)
            {
                return matrix;
            }

            var open = text[position..].IndexOf('(');
            var close = text[position..].IndexOf(')');
            if (open < 0 || close < open)
            {
                return null;
            }

            var name = text.Slice(position, open).Trim().ToString();
            var numbers = new SvgNumbers(text.Slice(position + open + 1, close - open - 1));
            numbers.SkipSpaces();
            var count = 0;
            while (count < 6 && numbers.Number(out var number))
            {
                a[count++] = number;
            }

            if (!numbers.AtEnd || Function(name, a[..count]) is not { } function)
            {
                return null;
            }

            matrix = matrix.Times(function);
            position += close + 1;
        }
    }

    private static SvgMatrix? Function(string name, ReadOnlySpan<double> a)
    {
        switch (name, a.Length)
        {
            case ("matrix", 6):
                return new SvgMatrix(a[0], a[1], a[2], a[3], a[4], a[5]);
            case ("translate", 1 or 2):
                return SvgMatrix.Translate(a[0], a.Length == 2 ? a[1] : 0);
            case ("scale", 1 or 2):
                return SvgMatrix.Scale(a[0], a.Length == 2 ? a[1] : a[0]);
            case ("rotate", 1 or 3):
                var (sin, cos) = Math.SinCos(a[0] % 360 * Math.PI / 180);
                var rotation = new SvgMatrix(cos, sin, -sin, cos, 0, 0);
                return a.Length == 1 ? rotation
                    : SvgMatrix.Translate(a[1], a[2]).Times(rotation).Times(SvgMatrix.Translate(-a[1], -a[2]));
            case ("skewX", 1):
                return new SvgMatrix(1, 0, Math.Tan(a[0] * Math.PI / 180), 1, 0, 0);
            case ("skewY", 1):
                return new SvgMatrix(1, Math.Tan(a[0] * Math.PI / 180), 0, 1, 0, 0);
            default:
                return null;
        }
    }
}
