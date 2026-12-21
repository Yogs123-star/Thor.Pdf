// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using System.Text;
using Thor.Pdf.Document;
using Thor.Pdf.Drawing;
using Thor.Pdf.Model;

namespace Thor.Pdf.Html;

/// <summary>
/// The parts of the layout beyond boxes and text: list markers (CSS Lists 3), images (HTML, 4.8.4), links as
/// <c>/Link</c> annotations (ISO 32000-1, 12.5.6.5) and headings as the document outline (12.3.3).
/// </summary>
internal sealed partial class HtmlLayout
{
    // CSS px to points.
    private const double PointsPerPixel = 0.75;

    // 64 megapixels (an 8000 by 8000 image) each, and four times as many in a document.
    private const long MaxImagePixels = 64_000_000;
    private const long MaxDocumentPixels = 4 * MaxImagePixels;

    private static readonly string[] Schemes = ["http", "https", "mailto", "ftp", "tel"];

    private readonly List<Marker> _markers = [];
    private readonly List<PendingMarker> _pendingMarkers = [];
    private List<HtmlElement> _pendingAnchors = []; // Replaced, not cleared: a snapshot keeps the list it saw.
    private readonly Dictionary<string, double> _anchors = new(StringComparer.Ordinal);
    private readonly List<(int Level, string Title, double Top)> _headings = [];
    private readonly Dictionary<HtmlElement, int> _listCounters = [];
    private readonly Dictionary<string, (PdfImage? Image, SvgPicture? Picture)> _images = new(StringComparer.Ordinal);
    private Dictionary<string, HtmlElement>? _svgIds;
    private readonly SvgBudget _svgBudget = new();
    private long _pixels;

    /// <summary>A list marker drawn as a shape: <c>disc</c>, <c>circle</c> or <c>square</c>, its left edge, top and size.</summary>
    private sealed record Marker(string Kind, double X, double Top, double Size, PdfColor Color);

    /// <summary>
    /// The marker of a list item, waiting for its first line: its text (null for a shape), the left of the item's
    /// content, and the item's style.
    /// </summary>
    private sealed record PendingMarker(string? Text, string Kind, double ContentLeft, CssComputedStyle Style);

    /// <summary>A link on a page: where it points, and its rectangle in PDF coordinates.</summary>
    private sealed record LinkArea(int Page, string Href, double Left, double Bottom, double Right, double Top);

    /// <summary>Registers the marker of list item <paramref name="item"/>, drawn left of its first line.</summary>
    private PendingMarker? AddMarker(HtmlElement item, CssComputedStyle style, double contentLeft)
    {
        var ordinal = Ordinal(item);
        var kind = style.ListStyleType;
        if (kind == "none")
        {
            return null;
        }

        var text = kind is "disc" or "circle" or "square" ? null : CounterText(ordinal, kind) + ".";
        var marker = new PendingMarker(text, kind, contentLeft, style);
        _pendingMarkers.Add(marker);
        return marker;
    }

    /// <summary>The number of a list item (HTML, 4.4.8): its <c>value</c>, else one past the item before, else the list's <c>start</c>.</summary>
    private int Ordinal(HtmlElement item)
    {
        var list = item.Parent ?? item;
        var reversed = list.Name == "ol" && list.GetAttribute("reversed") is not null;
        int value;
        if (Integer(item.GetAttribute("value")) is { } given)
        {
            value = given;
        }
        else if (_listCounters.TryGetValue(list, out var next))
        {
            value = next;
        }
        else
        {
            value = list.Name == "ol" && Integer(list.GetAttribute("start")) is { } start ? start
                : reversed ? list.Children.OfType<HtmlElement>().Count(child => _styles[child].Display == "list-item")
                : 1;
        }

        _counterChanges.Add((list, _listCounters.TryGetValue(list, out var before) ? before : null));
        _listCounters[list] = (int)Math.Clamp((long)value + (reversed ? -1 : 1), int.MinValue, int.MaxValue);
        return value;
    }

    private static int? Integer(string? value) =>
        int.TryParse(value?.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number) ? number : null;

    /// <summary>A counter in a list style (CSS Counter Styles 3, 6): decimal, roman up to 3999, or letters; decimal outside their range.</summary>
    internal static string CounterText(int value, string kind)
    {
        switch (kind)
        {
            case "decimal-leading-zero":
                return value is >= 0 and < 10 ? "0" + value.ToString(CultureInfo.InvariantCulture) : value.ToString(CultureInfo.InvariantCulture);
            case "lower-roman" or "upper-roman" when value is >= 1 and <= 3999:
                var roman = new StringBuilder();
                var rest = value;
                foreach (var (amount, digits) in (ReadOnlySpan<(int, string)>)[
                    (1000, "m"), (900, "cm"), (500, "d"), (400, "cd"), (100, "c"), (90, "xc"), (50, "l"), (40, "xl"),
                    (10, "x"), (9, "ix"), (5, "v"), (4, "iv"), (1, "i")])
                {
                    for (; rest >= amount; rest -= amount)
                    {
                        roman.Append(digits);
                    }
                }

                return kind == "upper-roman" ? roman.ToString().ToUpperInvariant() : roman.ToString();
            case "lower-alpha" or "lower-latin" or "upper-alpha" or "upper-latin" when value >= 1:
                var letters = new StringBuilder();
                for (var n = value; n > 0; n = (n - 1) / 26)
                {
                    letters.Insert(0, (char)('a' + ((n - 1) % 26)));
                }

                return kind.StartsWith("upper", StringComparison.Ordinal) ? letters.ToString().ToUpperInvariant() : letters.ToString();
            default:
                return value.ToString(CultureInfo.InvariantCulture);
        }
    }

    /// <summary>
    /// Places what waits for the next line, whose top is <paramref name="top"/> and baseline <paramref name="above"/>
    /// below it: the markers of the list items it starts, and the ids of the inline elements before it.
    /// </summary>
    private void PlacePending(double top, double above)
    {
        foreach (var element in _pendingAnchors)
        {
            Record(element, top);
        }

        _pendingAnchors = [];
        foreach (var marker in _pendingMarkers)
        {
            var style = marker.Style;
            var baseline = top + above;
            if (marker.Text is null)
            {
                // About as large, and as far from the text, as browsers draw a bullet.
                var size = 0.33 * style.FontSize;
                _markers.Add(new(marker.Kind, marker.ContentLeft - (0.55 * style.FontSize) - size, baseline - (0.3 * style.FontSize) - (size / 2), size, style.Color));
                continue;
            }

            var run = Run(style, default);
            var runs = HtmlFonts.Split(marker.Text, _fonts.Chain(style)).Select(piece => run with { Text = piece.Text, Font = piece.Font, Synthetic = piece.Synthetic }).ToList();
            var line = RichTextLayout.Break(runs, double.PositiveInfinity)[0];
            var space = run.Font.MeasureText(" ", run.Size);
            _texts.Add(new(runs, line, marker.ContentLeft - space - line.Width, baseline - line.Above, line.Width, PdfTextAlignment.Left, 0));
        }

        _pendingMarkers.Clear();
    }

    /// <summary>Records where an element starts: as the target of links to its id (or, for <c>a</c>, its name), and in the outline for a heading.</summary>
    private void Record(HtmlElement element, double top)
    {
        if (element.GetAttribute("id") is { Length: > 0 } id)
        {
            AddAnchor(id, top);
        }

        if (element.Name == "a" && element.GetAttribute("name") is { Length: > 0 } name)
        {
            AddAnchor(name, top);
        }

        if (element.Name is ['h', >= '1' and <= '6'] &&
            string.Join(' ', element.TextContent.Split((char[])[' ', '\t', '\n', '\r', '\f'], StringSplitOptions.RemoveEmptyEntries)) is { Length: > 0 } title)
        {
            _headings.Add((element.Name[1] - '0', title, top));
        }
    }

    private void DrawMarker(PdfCanvas canvas, int page, Marker marker)
    {
        var (x, top, size) = (marker.X, PdfY(page, marker.Top), marker.Size);
        canvas.SaveState().SetFillColor(marker.Color).SetStrokeColor(marker.Color).SetLineWidth(size / 6);
        Translucent(Translucent(canvas, marker.Color, stroke: false), marker.Color, stroke: true);
        if (marker.Kind == "square")
        {
            canvas.Rectangle(x, top - size, size, size).Fill();
        }
        else
        {
            // A circle of four Bézier arcs: k is the distance of their control points.
            var (r, cx, cy) = (size / 2, x + (size / 2), top - (size / 2));
            var k = 0.5523 * r;
            canvas.MoveTo(cx + r, cy).CurveTo(cx + r, cy + k, cx + k, cy + r, cx, cy + r).CurveTo(cx - k, cy + r, cx - r, cy + k, cx - r, cy)
                .CurveTo(cx - r, cy - k, cx - k, cy - r, cx, cy - r).CurveTo(cx + k, cy - r, cx + r, cy - k, cx + r, cy).ClosePath();
            if (marker.Kind == "circle")
            {
                canvas.Stroke();
            }
            else
            {
                canvas.Fill();
            }
        }

        canvas.RestoreState();
    }

    /// <summary>
    /// Adds an <c>img</c> or an <c>svg</c> to the line: its picture, sized by its width and height (CSS or attributes),
    /// the missing one keeping its proportions, else its own size at 96 pixels to the inch (300 by 150 for a drawing
    /// without one); the <c>alt</c> text of an <c>img</c> whose picture cannot be read.
    /// </summary>
    private void AddImage(HtmlElement element, CssComputedStyle style, InlineContext context, InlineContent inline, double? containingWidth)
    {
        var (image, picture) = element.IsSvg
            ? (null, SvgPicture.Create(element, id => SvgElement(id), style, _svgBudget, _fonts.Chain, href => LoadImage(href).Image))
            : LoadImage(element.GetAttribute("src"));
        if (image is null && picture is null)
        {
            if (element.GetAttribute("alt") is { Length: > 0 } alt)
            {
                inline.AddText(alt, style, Run(style, context), _fonts.Chain(style));
            }

            return;
        }

        double? width = style.Width.Unit switch
        {
            CssUnit.Point => style.Width.Value,
            CssUnit.Percent when containingWidth is { } containing => style.Width.Value / 100 * containing,
            _ => null,
        };
        double? height = style.Height.Unit == CssUnit.Point ? style.Height.Value : null;
        var (w, h) = image is not null
            ? Size(width, height, image.Width * PointsPerPixel, image.Height * PointsPerPixel, (double)image.Width / image.Height)
            : Size(width, height, picture!.Width, picture.Height, picture.Ratio);
        (w, h) = Limited(w, h, style, containingWidth, keepRatio: width is null || height is null);
        (w, h) = (CssValues.Clamp(w), CssValues.Clamp(h));
        if (w > 0 && h > 0)
        {
            inline.AddImage(Run(style, context) with
            {
                Text = TextRun.ObjectText, Image = image, Picture = picture, ImageWidth = w, LineHeight = h, Lines = TextLines.None, Background = null,
            });
        }
    }

    /// <summary>
    /// A replaced element's size within its min- and max- width and height; the other side follows, in proportion,
    /// when <paramref name="keepRatio"/> (a side left to the image's own proportions). Percentages of a height are not read.
    /// </summary>
    private static (double Width, double Height) Limited(double w, double h, CssComputedStyle style, double? containingWidth, bool keepRatio)
    {
        double? Of(CssLength length, double? reference) => length.Unit switch
        {
            CssUnit.Point => length.Value,
            CssUnit.Percent when reference is { } r => length.Value / 100 * r,
            _ => null,
        };

        void Width(double to)
        {
            h = keepRatio && w > 0 ? h * to / w : h;
            w = to;
        }

        void Height(double to)
        {
            w = keepRatio && h > 0 ? w * to / h : w;
            h = to;
        }

        if (Of(style.MaxWidth, containingWidth) is { } maxWidth && w > maxWidth)
        {
            Width(maxWidth);
        }

        if (Of(style.MaxHeight, null) is { } maxHeight && h > maxHeight)
        {
            Height(maxHeight);
        }

        if (Of(style.MinWidth, containingWidth) is { } minWidth && w < minWidth)
        {
            Width(minWidth);
        }

        if (Of(style.MinHeight, null) is { } minHeight && h < minHeight)
        {
            Height(minHeight);
        }

        return (w, h);
    }

    /// <summary>
    /// The size of a replaced element (CSS 2, 10.3.2 and 10.6.2): what CSS gives, the rest from its own size or
    /// proportions, 300 by 150 pixels when it has neither.
    /// </summary>
    private static (double Width, double Height) Size(double? width, double? height, double? ownWidth, double? ownHeight, double? ratio)
    {
        const double DefaultWidth = 300 * PointsPerPixel, DefaultHeight = 150 * PointsPerPixel;
        ratio = ratio is > 0 and < double.PositiveInfinity ? ratio : null;
        return (width, height) switch
        {
            ({ } both, { } and) => (both, and),
            ({ } only, null) => (only, ratio is { } r ? only / r : ownHeight ?? DefaultHeight),
            (null, { } only) => (ratio is { } r ? only * r : ownWidth ?? DefaultWidth, only),
            _ => (ownWidth, ownHeight, ratio) switch
            {
                ({ } w, { } h, _) => (w, h),
                ({ } w, null, { } r) => (w, w / r),
                (null, { } h, { } r) => (h * r, h),
                (_, _, { } r) => (DefaultWidth, DefaultWidth / r),
                _ => (ownWidth ?? DefaultWidth, ownHeight ?? DefaultHeight),
            },
        };
    }

    /// <summary>The SVG element of the document with that id, for the drawings written in the page.</summary>
    private HtmlElement? SvgElement(string id)
    {
        if (_svgIds is null)
        {
            _svgIds = new(StringComparer.Ordinal);
            foreach (var element in _document.Root.Descendants())
            {
                if (element.IsSvg && element.GetAttribute("id") is { Length: > 0 } name)
                {
                    _svgIds.TryAdd(name, element);
                }
            }
        }

        return _svgIds.GetValueOrDefault(id);
    }

    /// <summary>
    /// The picture <paramref name="src"/> names, read once: a JPEG or PNG, or an SVG drawing; neither when it cannot be
    /// read, or is a CMYK image when that is not drawn.
    /// </summary>
    private (PdfImage? Image, SvgPicture? Picture) LoadImage(string? src)
    {
        if (string.IsNullOrWhiteSpace(src))
        {
            return default;
        }

        if (!_images.TryGetValue(src, out var loaded))
        {
            var data = _resources.ReadImage(src);
            try
            {
                var image = data is not null && TakePixels(data) ? PdfImage.FromBytes(data) : null;
                loaded = (_rgbOnly && image is { IsCmyk: true } ? null : image, null);
            }
            catch (Exception e) when (e is InvalidDataException or PdfUnsupportedFeatureException or PdfLimitExceededException)
            {
                loaded = (null, SvgPicture.Read(data!, _svgBudget, _fonts.Chain, href => LoadImage(href).Image));
            }

            _images[src] = loaded;
        }

        return loaded;
    }

    /// <summary>
    /// Whether a PNG or WebP image is small enough to decode: a few hundred bytes can claim gigabytes of pixels, so their
    /// number is read from its header and counted against an image and a document budget. A JPEG is copied undecoded.
    /// </summary>
    private bool TakePixels(byte[] data)
    {
        long pixels;
        if (data.Length >= 24 && data.AsSpan(0, 8).SequenceEqual(PngDecoder.Signature))
        {
            pixels = (long)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(16)) *
                System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(20));
        }
        else if ((WebpDecoder.Size(data) ?? TiffDecoder.Size(data) ?? BmpDecoder.Size(data) ?? GifDecoder.Size(data)) is { } size)
        {
            pixels = size.Width * size.Height;
        }
        else
        {
            return true;
        }

        if (pixels > MaxImagePixels || _pixels + pixels > MaxDocumentPixels)
        {
            return false;
        }

        _pixels += pixels;
        return true;
    }

    /// <summary>Adds the rectangles of the linked runs of a drawn line, one for each run of consecutive groups of the same link.</summary>
    private static void AddLinkAreas(int page, List<TextRun> runs, List<(int Run, double Left, double Right, double Baseline)> groups, List<LinkArea> links)
    {
        LinkArea? last = null;
        foreach (var (index, left, right, baseline) in groups)
        {
            var run = runs[index];
            if (run.Link is not { } href)
            {
                last = null;
                continue;
            }

            var area = new LinkArea(page, href, left, baseline - run.Descent, right, baseline + run.Ascent);
            if (last is not null && last.Href == href)
            {
                area = new(page, href, last.Left, Math.Min(last.Bottom, area.Bottom), right, Math.Max(last.Top, area.Top));
                links[^1] = area;
            }
            else
            {
                links.Add(area);
            }

            last = area;
        }
    }

    /// <summary>
    /// Adds the links as annotations: to an element of the document for <c>#id</c>, or to a URL of a scheme a reader
    /// opens (http, https, mailto, ftp, tel). Other links, relative ones and <c>javascript:</c>, are dropped.
    /// </summary>
    private void AddLinks(PdfDocument pdf, List<LinkArea> links)
    {
        var pages = pdf.PageObjectNumbers();
        var annotations = new Dictionary<int, PdfArray>();
        foreach (var link in links)
        {
            var annotation = new PdfDictionary
            {
                ["Type"] = new PdfName("Annot"),
                ["Subtype"] = new PdfName("Link"),
                ["Rect"] = new PdfArray([new PdfNumber(link.Left), new PdfNumber(link.Bottom), new PdfNumber(link.Right), new PdfNumber(link.Top)]),
                ["Border"] = new PdfArray([new PdfNumber(0), new PdfNumber(0), new PdfNumber(0)]),
                ["F"] = new PdfNumber(4), // Printed, as PDF/A asks.
            };
            var href = link.Href.Trim();
            if (href.StartsWith('#'))
            {
                var id = Uri.UnescapeDataString(href[1..]);
                double? top = _anchors.TryGetValue(id, out var y) ? y : id is "" or "top" ? 0 : null;
                if (top is not { } target)
                {
                    continue;
                }

                annotation["Dest"] = Destination(pages, target);
            }
            else if (Uri.TryCreate(href, UriKind.Absolute, out var uri) && Schemes.Contains(uri.Scheme))
            {
                annotation["A"] = new PdfDictionary { ["S"] = new PdfName("URI"), ["URI"] = new PdfString(Encoding.ASCII.GetBytes(uri.AbsoluteUri)) };
            }
            else
            {
                continue;
            }

            if (!annotations.TryGetValue(link.Page, out var array))
            {
                annotations[link.Page] = array = [];
                var page = (PdfDictionary)pdf.GetObject(new PdfReference(pages[link.Page], 0))!;
                page["Annots"] = array;
            }

            annotation["P"] = new PdfReference(pages[link.Page], 0);
            array.Add(pdf.AddObject(annotation));
        }
    }

    /// <summary>A destination at <paramref name="top"/> in the column: its page, scrolled to that height.</summary>
    private PdfArray Destination(int[] pages, double top)
    {
        var page = Math.Clamp(PageOf(top), 0, pages.Length - 1);
        return new PdfArray([new PdfReference(pages[page], 0), new PdfName("XYZ"), PdfNull.Instance, new PdfNumber(PdfY(page, top)), PdfNull.Instance]);
    }

    /// <summary>The headings as the document outline, open, nested by level: an h3 under the h2 before it, else under the heading before it of a lower level.</summary>
    private void AddOutlines(PdfDocument pdf)
    {
        if (_headings.Count == 0)
        {
            return;
        }

        var pages = pdf.PageObjectNumbers();
        var root = new OutlineItem(0, new PdfDictionary { ["Type"] = new PdfName("Outlines") });
        var path = new List<OutlineItem> { root };
        foreach (var (level, title, top) in _headings)
        {
            while (path[^1].Level >= level)
            {
                path.RemoveAt(path.Count - 1);
            }

            var item = new OutlineItem(level, new PdfDictionary { ["Title"] = new PdfString(title), ["Dest"] = Destination(pages, top) });
            path[^1].Children.Add(item);
            path.Add(item);
        }

        var rootReference = pdf.AddObject(root.Dictionary);
        Link(pdf, root, rootReference);
        pdf.Catalog["Outlines"] = rootReference;
    }

    /// <summary>Adds the children of an outline item, linked to it and to each other; returns how many items are under it.</summary>
    private static int Link(PdfDocument pdf, OutlineItem parent, PdfReference parentReference)
    {
        if (parent.Children.Count == 0)
        {
            return 0;
        }

        var references = parent.Children.Select(child => pdf.AddObject(child.Dictionary)).ToList();
        var count = parent.Children.Count;
        for (var i = 0; i < references.Count; i++)
        {
            var dictionary = parent.Children[i].Dictionary;
            dictionary["Parent"] = parentReference;
            if (i > 0)
            {
                dictionary["Prev"] = references[i - 1];
            }

            if (i + 1 < references.Count)
            {
                dictionary["Next"] = references[i + 1];
            }

            var under = Link(pdf, parent.Children[i], references[i]);
            if (under > 0)
            {
                dictionary["Count"] = new PdfNumber(under);
            }

            count += under;
        }

        parent.Dictionary["First"] = references[0];
        parent.Dictionary["Last"] = references[^1];
        parent.Dictionary["Count"] = new PdfNumber(count);
        return count;
    }

    private sealed record OutlineItem(int Level, PdfDictionary Dictionary)
    {
        public List<OutlineItem> Children { get; } = [];
    }
}
