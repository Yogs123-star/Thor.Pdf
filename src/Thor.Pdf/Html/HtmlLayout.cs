// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Text;
using Thor.Pdf.Document;
using Thor.Pdf.Drawing;

namespace Thor.Pdf.Html;

/// <summary>
/// Lays a styled document out on pages and draws it (CSS 2.1, 8 to 10 and 16; CSS Fragmentation 3; CSS Paged Media 3):
/// block boxes with their margins, borders and padding, one under the other in their containing block, vertical margins
/// collapsing as in CSS (between siblings, and a parent's with its first and last child's when no border or padding
/// separates them); inline content broken into lines; pages broken between lines, and where <c>break-before</c> or
/// <c>break-after</c> asks. The layout runs down one long column, page <i>k</i> being its part from <i>k</i> times
/// the page's content height: a line that would cross into the next page starts it instead, a box that spans pages is
/// drawn in a piece on each.
/// </summary>
internal sealed partial class HtmlLayout
{
    /// <summary>More pages than this is taken for a hostile document rather than drawn.</summary>
    public const int MaxPages = 100_000;

    private const double Epsilon = 1e-6;

    // A4, with half an inch of margin, when @page says nothing.
    private const double DefaultPageWidth = 595.2756;
    private const double DefaultPageHeight = 841.8898;
    private const double DefaultMargin = 36;

    // The font size of medium, which em in @page is relative to.
    private const double MediumFontSize = 12;

    private readonly HtmlDocument _document;
    private readonly HtmlStyles _styles;
    private readonly HtmlFonts _fonts;
    private readonly HtmlResources _resources;
    private readonly bool _rgbOnly;
    private readonly List<Box> _boxes = [];
    private readonly List<Box> _awaitingTop = [];
    private readonly List<TextItem> _texts = [];
    private readonly double _pageWidth;
    private readonly double _pageHeight;
    private readonly CssSides<double> _margin;
    private readonly double _contentHeight;
    private readonly PdfColor? _canvasColor;
    private readonly HtmlElement? _canvasColorSource;
    private double _y;
    private double _positiveMargin;
    private double _negativeMargin;
    private bool _breakPending;

    // rgbOnly: CMYK images are left out (their alt shown), as an sRGB output intent needs.
    public HtmlLayout(HtmlDocument document, HtmlStyles styles, HtmlFonts fonts, HtmlResources resources, bool rgbOnly = false)
    {
        _rgbOnly = rgbOnly;
        _fonts = fonts;
        _resources = resources;
        _document = document;
        _styles = styles;
        (_pageWidth, _pageHeight) = styles.AtRules.Sizes.Select(PageSize).LastOrDefault(size => size is not null) ?? (DefaultPageWidth, DefaultPageHeight);
        _margin = PageMargins(styles.AtRules.PageDeclarations, _pageWidth, _pageHeight);
        _contentHeight = Math.Max(1, _pageHeight - _margin.Top - _margin.Bottom);

        // The root's background, or the body's when the root has none, paints the whole page (CSS Backgrounds 3, 2.11.2).
        (_canvasColor, _canvasColorSource) = styles[document.Root].BackgroundColor is { } root ? (root, document.Root)
            : styles[document.Body].BackgroundColor is { } body && styles[document.Root].Display != "none" ? (body, document.Body)
            : ((PdfColor?)null, (HtmlElement?)null);
    }

    /// <summary>A block box: where it is, once known, and its style for its background and borders.</summary>
    private sealed class Box(CssComputedStyle style, double left, double width, PdfColor? background)
    {
        public CssComputedStyle Style { get; } = style;

        /// <summary>The background colour; null when transparent, or painted on the whole page instead.</summary>
        public PdfColor? Background { get; } = background;

        public double Left { get; set; } = left;

        public double Width { get; } = width;

        public bool Paints => Background is not null || Style.BorderWidth is { Top: > 0 } or { Right: > 0 } or { Bottom: > 0 } or { Left: > 0 };

        public double? Top { get; set; }

        public double Bottom { get; set; }
    }

    /// <summary>A line of text and where its line box's top is in the column.</summary>
    private sealed record TextItem(List<TextRun> Runs, TextLine Line, double X, double Top, double Width, PdfTextAlignment Alignment, double Indent)
    {
        /// <summary>The block element the line belongs to, for tagging.</summary>
        public HtmlElement? Block { get; init; }
    }

    /// <summary>What inline content carries from its ancestors: the lines over its text, the background behind it, the link it is in.</summary>
    private readonly record struct InlineContext(TextLines Lines, PdfColor? Background, string? Link);

    /// <summary>Lays the document out and draws it on new pages of <paramref name="pdf"/>.</summary>
    /// <exception cref="InvalidOperationException">The document would take more than <see cref="MaxPages"/> pages.</exception>
    public void Render(PdfDocument pdf)
    {
        var rootStyle = _styles[_document.Root];
        if (rootStyle.Display != "none")
        {
            LayoutBlock(_document.Root, rootStyle, _margin.Left, Math.Max(1, _pageWidth - _margin.Left - _margin.Right), TextLines.None, null);
        }

        PlaceAbsolutes(null);
        PlacePending(_y, 0);

        // A fixed height can leave text below the box's end: the last page is the lowest of everything drawn.
        var end = ColumnEnd();
        var pages = Math.Max(1, (int)Math.Min(MaxPages + 1, Math.Floor((end - Epsilon) / _contentHeight) + 1));
        if (pages > MaxPages)
        {
            throw new InvalidOperationException($"The document would take more than {MaxPages} pages.");
        }

        var texts = _texts.ToLookup(text => PageOf(text.Top));
        var markers = _markers.ToLookup(marker => PageOf(marker.Top));
        var flows = _flows.ToLookup(flow => PageOf(flow.Top));
        var links = new List<LinkArea>();
        var tagging = Tagged ? new Tagging() : null;
        var boxes = new List<Box>?[pages];
        foreach (var box in _boxes)
        {
            for (var page = Math.Max(0, PageOf(box.Top!.Value)); page <= Math.Min(pages - 1, PageOf(box.Bottom)); page++)
            {
                (boxes[page] ??= []).Add(box);
            }
        }

        for (var page = 0; page < pages; page++)
        {
            pdf.AddBlankPage(_pageWidth, _pageHeight);
            using var canvas = pdf.DrawOnPage(page);
            if (tagging is not null)
            {
                Tagging.Artifact(canvas, begin: true);
            }

            if (_canvasColor is { } color)
            {
                Translucent(canvas.SaveState().SetFillColor(color), color, stroke: false).Rectangle(0, 0, _pageWidth, _pageHeight).Fill().RestoreState();
            }

            foreach (var box in boxes[page] ?? [])
            {
                DrawBox(canvas, page, box);
            }

            foreach (var marker in markers[page])
            {
                DrawMarker(canvas, page, marker);
            }

            if (tagging is not null)
            {
                Tagging.Artifact(canvas, begin: false);
            }

            foreach (var text in texts[page])
            {
                tagging?.Begin(canvas, page, text.Block);
                var groups = canvas.DrawTextLines(text.Runs, [(text.Line, PdfY(page, text.Top))], text.X, text.Width, text.Alignment, text.Indent);
                if (tagging is not null)
                {
                    Tagging.End(canvas);
                }

                AddLinkAreas(page, text.Runs, groups, links);
            }

            foreach (var flow in flows[page])
            {
                DrawFlow(canvas, page, flow);
            }
        }

        AddLinks(pdf, links);
        AddOutlines(pdf);
        tagging?.Write(pdf, _document.Root.GetAttribute("lang"));

        if (_document.Root.Descendants().FirstOrDefault(element => element.Name == "title" && !element.IsSvg) is { } title &&
            string.Join(' ', title.TextContent.Split((char[])[' ', '\t', '\n', '\r', '\f'], StringSplitOptions.RemoveEmptyEntries)) is { Length: > 0 } name)
        {
            pdf.Info.Title = name;
        }
    }

    /// <summary>The page size <c>size</c> gives; null when it is invalid.</summary>
    private static (double Width, double Height)? PageSize(string size)
    {
        var (width, height) = (DefaultPageWidth, DefaultPageHeight);
        string? orientation = null;
        var lengths = new List<double>();
        var tokens = CssValues.Split(size).Select(CssValues.Lower).ToList();
        if (tokens is ["auto"])
        {
            return (width, height);
        }

        var papers = 0;
        foreach (var token in tokens)
        {
            (double, double)? named = token switch
            {
                "a5" => (419.53, 595.28),
                "a4" => (DefaultPageWidth, DefaultPageHeight),
                "a3" => (841.89, 1190.55),
                "b5" => (498.9, 708.66),
                "b4" => (708.66, 1000.63),
                "jis-b5" => (515.91, 728.5),
                "jis-b4" => (728.5, 1031.81),
                "letter" => (612, 792),
                "legal" => (612, 1008),
                "ledger" => (792, 1224),
                _ => null,
            };
            if (named is { } paper)
            {
                (width, height) = paper;
                papers++;
            }
            else if (token is "landscape" or "portrait" && orientation is null)
            {
                orientation = token;
            }
            else if (CssValues.TryLength(token, percentAllowed: false, out var length) && length.Value > 0)
            {
                // The pages PDF readers accept are 3 to 14,400 points (200 inches) a side (Annex C).
                lengths.Add(Math.Clamp(length.Unit is CssUnit.Em or CssUnit.Rem ? length.Value * MediumFontSize : length.Value, 3, 14400));
            }
            else
            {
                return null;
            }
        }

        if (tokens.Count == 0 || papers > 1 || lengths.Count > 2 || (lengths.Count > 0 && (papers > 0 || orientation is not null)))
        {
            return null;
        }

        if (lengths.Count > 0)
        {
            (width, height) = (lengths[0], lengths.Count > 1 ? lengths[1] : lengths[0]);
        }

        return orientation switch
        {
            "landscape" => (Math.Max(width, height), Math.Min(width, height)),
            "portrait" => (Math.Min(width, height), Math.Max(width, height)),
            _ => (width, height),
        };
    }

    // shortcut: !important in @page is not weighed: the last declaration of each margin wins.
    private static CssSides<double> PageMargins(List<CssDeclaration> declarations, double width, double height)
    {
        var margins = new[] { DefaultMargin, DefaultMargin, DefaultMargin, DefaultMargin };
        foreach (var (property, value, _) in declarations)
        {
            var side = property - CssProperty.MarginTop;
            if (side is >= 0 and < 4 && value is CssLength length)
            {
                margins[side] = length.Unit switch
                {
                    CssUnit.Point => length.Value,
                    CssUnit.Percent => length.Value / 100 * (side % 2 == 0 ? height : width),
                    CssUnit.Em or CssUnit.Rem => length.Value * MediumFontSize,
                    _ => margins[side],
                };
            }
        }

        return new(margins[0], margins[1], margins[2], margins[3]);
    }

    /// <summary>
    /// Moves what a relatively positioned block drew, itself and its content, by its offsets (CSS 2.1, 9.4.3): left
    /// over right, top over bottom; the space it took in the flow stays where it was.
    /// </summary>
    // shortcut: a percentage top or bottom, of a containing block's height not known ahead, moves nothing.
    private void Shift(CssComputedStyle style, double containingWidth, (int Boxes, int Texts, int Markers, int Flows) from)
    {
        var inset = style.Inset;
        var dx = inset.Left.Unit is CssUnit.Point or CssUnit.Percent ? Resolve(inset.Left, containingWidth)
            : inset.Right.Unit is CssUnit.Point or CssUnit.Percent ? -Resolve(inset.Right, containingWidth) : 0;
        var dy = inset.Top.Unit == CssUnit.Point ? inset.Top.Value : inset.Bottom.Unit == CssUnit.Point ? -inset.Bottom.Value : 0;
        if (dx == 0 && dy == 0)
        {
            return;
        }

        for (var i = from.Boxes; i < _boxes.Count; i++)
        {
            var moved = _boxes[i];
            (moved.Left, moved.Top, moved.Bottom) = (moved.Left + dx, moved.Top + dy, moved.Bottom + dy);
        }

        for (var i = from.Texts; i < _texts.Count; i++)
        {
            _texts[i] = _texts[i] with { X = _texts[i].X + dx, Top = _texts[i].Top + dy };
        }

        for (var i = from.Markers; i < _markers.Count; i++)
        {
            _markers[i] = _markers[i] with { X = _markers[i].X + dx, Top = _markers[i].Top + dy };
        }

        for (var i = from.Flows; i < _flows.Count; i++)
        {
            _flows[i] = _flows[i] with { Left = _flows[i].Left + dx, Top = _flows[i].Top + dy };
        }
    }

    /// <summary>A width clamped by min-width and max-width (CSS 2.1, 10.4): the greatest first, then the least.</summary>
    private static double Clamped(double width, CssComputedStyle style, double containing)
    {
        if (style.MaxWidth.Unit is CssUnit.Point or CssUnit.Percent)
        {
            width = Math.Min(width, Resolve(style.MaxWidth, containing));
        }

        if (style.MinWidth.Unit is CssUnit.Point or CssUnit.Percent)
        {
            width = Math.Max(width, Resolve(style.MinWidth, containing));
        }

        return width;
    }

    private static double Resolve(CssLength length, double reference) => length.Unit switch
    {
        CssUnit.Point => length.Value,
        CssUnit.Percent => length.Value / 100 * reference,
        _ => 0,
    };

    private static bool IsInlineLevel(string display) => display is "inline" or "inline-block" or "contents";

    private static bool BreaksPage(string value) => value is "page" or "always" or "all" or "left" or "right" or "recto" or "verso";

    private static PdfTextAlignment Alignment(string textAlign) => textAlign switch
    {
        "center" => PdfTextAlignment.Center,
        "right" => PdfTextAlignment.Right,
        "justify" => PdfTextAlignment.Justify,
        _ => PdfTextAlignment.Left,
    };

    // Above 0 only for an absolutely positioned box in the first page's top margin: still the first page.
    private int PageOf(double y) => Math.Max(0, (int)Math.Floor((y + Epsilon) / _contentHeight));

    private double PdfY(int page, double y) => _pageHeight - _margin.Top - (y - (page * _contentHeight));

    /// <summary>
    /// Lays out a block box and its content. <paramref name="cellWidth"/>, for a table cell, is the width of its border
    /// box: the cell has no margins, and its content's margins stay inside it.
    /// </summary>
    private Box LayoutBlock(
        HtmlElement element, CssComputedStyle style, double left, double containingWidth, TextLines lines, string? link,
        double? cellWidth = null, bool itemMargins = false)
    {
        if (BreaksPage(style.BreakBefore) && cellWidth is null)
        {
            _breakPending = true;
        }

        TakeBreak();
        var outerBlock = _block;
        _block = element;
        var keptBefore = _keep; // A kept block just before a table goes with its first rows.
        var keeps = style.BreakAfter is "avoid" or "avoid-page" && cellWidth is null && _cellDepth == 0;
        if (keeps)
        {
            _keep ??= TakeSnapshot();
            _keepDepth++;
        }

        _cellDepth += cellWidth is null ? 0 : 1;
        var drawnBefore = (Boxes: _boxes.Count, Texts: _texts.Count, Markers: _markers.Count, Flows: _flows.Count);
        var (padding, border) = (style.Padding, style.BorderWidth);
        var margin = cellWidth is null || itemMargins ? style.Margin : new CssSides<CssLength>(CssLength.Points(0), CssLength.Points(0), CssLength.Points(0), CssLength.Points(0));
        var (paddingTop, paddingBottom) = (Resolve(padding.Top, containingWidth), Resolve(padding.Bottom, containingWidth));
        var horizontal = Resolve(padding.Left, containingWidth) + Resolve(padding.Right, containingWidth) + border.Left + border.Right;
        var (marginLeft, marginRight) = (Resolve(margin.Left, containingWidth), Resolve(margin.Right, containingWidth));
        // shortcut: a table without rows (cells of display: table-cell straight in it, say) is laid out as a block.
        var grid = style.Display is "table" or "inline-table" && BuildGrid(element) is { Rows.Count: > 0 } built ? built : null;
        // A vertical box in horizontal lines: its content laid out on its own, turned; as wide as its lines take.
        var flow = !_vertical && style.IsVertical && grid is null && cellWidth is null
            ? LayoutFlow(element, style, lines | (TextLines)(int)style.TextDecoration, link, border.Top + paddingTop + border.Bottom + paddingBottom)
            : default((HtmlLayout Content, double Length)?);
        double width;
        if (cellWidth is { } outer)
        {
            width = outer - horizontal - marginLeft - marginRight;
        }
        else if (style.Width.Unit == CssUnit.Auto && grid is null && (flow is not null || Clamped(containingWidth - marginLeft - marginRight - horizontal, style, containingWidth) == containingWidth - marginLeft - marginRight - horizontal))
        {
            width = flow is { } laid ? laid.Content.ColumnEnd() : containingWidth - marginLeft - marginRight - horizontal;
        }
        else
        {
            width = grid is null ? Clamped(style.Width.Unit == CssUnit.Auto ? containingWidth - marginLeft - marginRight - horizontal : Resolve(style.Width, containingWidth), style, containingWidth)
                : TableWidth(grid, style, containingWidth - marginLeft - marginRight - horizontal, containingWidth, horizontal);
            var spare = containingWidth - width - horizontal - marginLeft - marginRight;
            // Auto margins share what is left: both centre the box (CSS 2.1, 10.3.3).
            marginLeft += (margin.Left.Unit, margin.Right.Unit) switch
            {
                (CssUnit.Auto, CssUnit.Auto) => Math.Max(0, spare / 2),
                (CssUnit.Auto, _) => Math.Max(0, spare),
                _ => 0,
            };
        }

        width = Math.Max(0, width);
        var box = new Box(style, left + marginLeft, width + horizontal, element == _canvasColorSource ? null : style.BackgroundColor);
        if (box.Paints)
        {
            _boxes.Add(box);
        }

        _open.Add(box);
        var positioned = style.Position != "static";
        if (positioned)
        {
            _positioned.Add(box);
        }

        AddMargin(Resolve(margin.Top, containingWidth));
        // shortcut: a caption is laid above the table inside its margins, as wide as the table, whatever caption-side says.
        foreach (var caption in grid?.Captions ?? [])
        {
            LayoutBlock(caption, _styles[caption], box.Left, box.Width, lines, link);
        }

        _awaitingTop.Add(box);
        if (border.Top + paddingTop > 0 || cellWidth is not null)
        {
            ResolveMargins();
            _y += border.Top + paddingTop;
        }

        var contentLeft = box.Left + border.Left + Resolve(padding.Left, containingWidth);
        var marker = style.Display == "list-item" ? AddMarker(element, style, contentLeft) : null;
        var contentTop = _y;
        if (flow is { } turned)
        {
            ResolveMargins(turned.Length);
            _flows.Add(new(turned.Content, contentLeft, _y, width, turned.Length, style.WritingMode));
            _y += turned.Length;
        }
        else if (grid is not null)
        {
            LayoutTable(grid, contentLeft, width, lines | (TextLines)(int)style.TextDecoration, link, keptBefore);
        }
        else if (style.Display is "flex" or "inline-flex" && style.FlexDirection is "row" or "row-reverse")
        {
            LayoutFlexRows(element, style, contentLeft, width, lines | (TextLines)(int)style.TextDecoration, link);
        }
        else if (style.Display is "flex" or "inline-flex")
        {
            LayoutFlexColumn(element, style, contentLeft, width, lines | (TextLines)(int)style.TextDecoration, link);
        }
        else if (style.Display is "grid" or "inline-grid")
        {
            LayoutCssGrid(element, style, contentLeft, width, lines | (TextLines)(int)style.TextDecoration, link);
        }
        else
        {
            LayoutChildren(element, style, contentLeft, width, lines | (TextLines)(int)style.TextDecoration, link);
        }

        if (marker is not null && _pendingMarkers.Contains(marker) && Math.Abs(_y - contentTop) < Epsilon)
        {
            // An empty item still takes a line for its marker, as in browsers.
            var strut = Run(style, default);
            ResolveMargins(strut.LineHeight);
            PlacePending(_y, StrutAbove(style));
            _y += strut.LineHeight;
        }

        var height = style.Height.Unit == CssUnit.Point ? style.Height.Value : (double?)null;
        if (height is not null && style.MaxHeight.Unit == CssUnit.Point)
        {
            height = Math.Min(height.Value, style.MaxHeight.Value);
        }

        if (style.MinHeight.Unit == CssUnit.Point)
        {
            // shortcut: a percentage min- or max-height, of a containing block's height this layout does not know ahead, is not read.
            height = Math.Max(height ?? 0, style.MinHeight.Value); // Without a height, the content may still go past it.
        }

        if (height is { } fixedHeight)
        {
            ResolveMargins();
            // A cell's or table's height is a least one: its rows do not overflow it; and so is a min-height.
            var least = cellWidth is null && grid is null && style.Height.Unit != CssUnit.Point ? _y : cellWidth is null && grid is null ? 0 : _y;
            _y = Math.Max(least, box.Top!.Value + border.Top + paddingTop + fixedHeight);
        }

        if (border.Bottom + paddingBottom > 0 || height is not null || cellWidth is not null)
        {
            ResolveMargins();
            _y += border.Bottom + paddingBottom;
        }

        box.Top ??= _y;
        box.Bottom = _y;
        _awaitingTop.Remove(box);
        _open.RemoveAt(_open.Count - 1);
        if (marker is not null && _pendingMarkers.Contains(marker))
        {
            // An item with only blocks without lines in it shows its marker on the line its box starts.
            PlacePending(box.Top.Value, StrutAbove(style));
        }
        if (positioned)
        {
            _positioned.Remove(box);
            PlaceAbsolutes(box);
        }

        if (style.Position == "relative" && !_measuring)
        {
            Shift(style, containingWidth, drawnBefore);
        }

        Record(element, box.Top.Value);
        _cellDepth -= cellWidth is null ? 0 : 1;
        _keepDepth -= keeps ? 1 : 0;
        AddMargin(Resolve(margin.Bottom, containingWidth));
        if (BreaksPage(style.BreakAfter) && cellWidth is null)
        {
            _breakPending = true;
        }

        _block = outerBlock;
        return box;
    }

    private void LayoutChildren(HtmlElement element, CssComputedStyle style, double left, double width, TextLines lines, string? link)
    {
        var inline = new InlineContent(_vertical);
        var first = true;
        var band = new FloatBand();
        (double Left, double Width) Beside() => _y < band.Bottom - Epsilon
            ? (left + band.Left, Math.Max(1, width - band.Left - band.Right))
            : (left, width);

        void Flush()
        {
            if (inline.Runs.Count > 0 && inline.HasContent)
            {
                var (lineLeft, lineWidth) = Beside();
                LayoutLines(inline.Runs, style, lineLeft, lineWidth, first);
                first = false;
            }

            inline = new InlineContent(_vertical);
        }

        void Block(HtmlElement child, CssComputedStyle childStyle, InlineContext context)
        {
            Flush();
            if (childStyle.Position is "absolute" or "fixed")
            {
                _absolutes.Add(new Absolute(child, childStyle, _y, left, width, context.Lines, context.Link, _positioned.Count > 0 ? _positioned[^1] : null));
                return;
            }

            if (childStyle.Clear != "none" && band.Bottom > _y)
            {
                ResolveMargins();
                _y = band.Bottom;
                band = new FloatBand();
            }

            first = false;
            if (childStyle.Float != "none")
            {
                band = LayoutFloat(child, childStyle, left, width, band, context);
                return;
            }

            var (blockLeft, blockWidth) = Beside();
            LayoutBlock(child, childStyle, blockLeft, blockWidth, context.Lines, context.Link);
        }

        foreach (var child in element.Children)
        {
            Collect(child, new InlineContext(lines, null, link), () => inline, width, Block, record: true);
        }

        Flush();

        // shortcut: the container grows to hold its floats, as with overflow: hidden or a clearfix, rather than letting
        // them hang into what follows.
        if (band.Bottom > _y + Epsilon)
        {
            ResolveMargins();
            _y = band.Bottom;
        }
    }

    /// <summary>
    /// Adds a node to the inline content <paramref name="inline"/> gives, or hands a block-level element to
    /// <paramref name="block"/>; <paramref name="width"/> is the containing block's, for images sized in percentages
    /// (null when measuring). <paramref name="record"/>: whether the ids of inline elements become link targets.
    /// </summary>
    private void Collect(
        HtmlNode node, InlineContext context, Func<InlineContent> inline, double? width,
        Action<HtmlElement, CssComputedStyle, InlineContext> block, bool record)
    {
        if (node is HtmlText text)
        {
            var parent = _styles[text.Parent!];
            inline().AddText(text.Text, parent, Run(parent, context), _fonts.Chain(parent));
            return;
        }

        var child = (HtmlElement)node;
        var childStyle = _styles[child];
        if (childStyle.Display == "none")
        {
            return;
        }

        if (child.Name == "br")
        {
            inline().AddBreak(Run(childStyle, context));
        }
        else if ((childStyle.Float != "none" || childStyle.Position is "absolute" or "fixed") && !_measuring)
        {
            // Floated and absolutely positioned boxes are blocks, out of the line they are written in.
            block(child, childStyle, context);
        }
        else if (child.Name == "img" || (child.Name == "svg" && child.IsSvg))
        {
            if (record)
            {
                _pendingAnchors.Add(child);
            }

            AddImage(child, childStyle, context, inline(), width);
        }
        else if (IsInlineLevel(childStyle.Display))
        {
            if (record)
            {
                _pendingAnchors.Add(child);
            }

            var childLink = child.Name is "a" or "area" && child.GetAttribute("href") is { } href ? href : context.Link;
            var inner = new InlineContext(context.Lines | (TextLines)(int)childStyle.TextDecoration, childStyle.BackgroundColor ?? context.Background, childLink);
            foreach (var grandchild in child.Children)
            {
                Collect(grandchild, inner, inline, width, block, record);
            }
        }
        else
        {
            block(child, childStyle, context with { Link = child.Name == "a" && child.GetAttribute("href") is { } blockHref ? blockHref : context.Link });
        }
    }

    /// <summary>A run of text in <paramref name="style"/>, its text set later; the font is picked here.</summary>
    private TextRun Run(CssComputedStyle style, InlineContext context)
    {
        var lineHeight = style.LineHeight.Unit == CssUnit.Number ? style.LineHeight.Value * style.FontSize : style.LineHeight.Value;
        return new(string.Empty, _fonts.Chain(style)[0].Font, style.FontSize, lineHeight, style.Color, context.Lines, context.Background, Link: context.Link, LetterSpacing: style.LetterSpacing);
    }

    /// <summary>How far above its baseline the strut of a block in <paramref name="style"/> reaches.</summary>
    private double StrutAbove(CssComputedStyle style)
    {
        var strut = Run(style, default);
        return strut.Ascent + ((strut.LineHeight - strut.Ascent - strut.Descent) / 2);
    }

    private void LayoutLines(List<TextRun> runs, CssComputedStyle style, double left, double width, bool first)
    {
        // A line break that ends the content makes no empty line after it (as a final br, or newline of a pre, does not).
        if (runs[^1].Text.EndsWith('\n'))
        {
            runs[^1] = runs[^1] with { Text = runs[^1].Text[..^1] };
        }

        var indent = first ? Resolve(style.TextIndent, width) : 0;
        var strut = Run(style, default);
        var alignment = Alignment(style.TextAlign);
        foreach (var line in RichTextLayout.Break(runs, width, indent, strut))
        {
            TakeBreak();
            ResolveMargins(line.Height);
            PlacePending(_y, line.Above);
            _texts.Add(new(runs, line, left, _y, width, alignment, first ? indent : 0) { Block = _block });
            first = false;
            _y += line.Height;
        }
    }

    private void AddMargin(double margin)
    {
        _positiveMargin = Math.Max(_positiveMargin, margin);
        _negativeMargin = Math.Min(_negativeMargin, margin);
    }

    /// <summary>
    /// Moves below the margins collapsed so far, then to the next page when a line <paramref name="line"/> high would
    /// cross into it, which places the top of each box waiting for its first content there.
    /// </summary>
    private void ResolveMargins(double line = 0)
    {
        var after = _y + _positiveMargin + _negativeMargin;
        _positiveMargin = _negativeMargin = 0;
        // The page so far: margins that would cross from it into the next are truncated there (CSS Fragmentation 3, 5.2).
        var pageStart = PageOf(Math.Min(_y, after)) * _contentHeight;
        var pageEnd = pageStart + _contentHeight;
        if (after + line > pageEnd + Epsilon && after > pageStart + Epsilon)
        {
            _y = KeepWithNext(pageStart, pageEnd, after + line) is { } delta ? after + delta : pageEnd;
        }
        else
        {
            _y = after;
        }

        if (_keepDepth == 0)
        {
            _keep = null;
        }

        foreach (var box in _awaitingTop)
        {
            box.Top ??= _y;
        }

        _awaitingTop.Clear();
    }

    /// <summary>Starts a new page for a forced break, unless at the top of one: the margins before the break are dropped (CSS Fragmentation 3, 5.2).</summary>
    private void TakeBreak()
    {
        if (!_breakPending)
        {
            return;
        }

        _breakPending = false;
        _positiveMargin = _negativeMargin = 0;
        _keep = null;
        var pageStart = PageOf(_y) * _contentHeight;
        if (_y > pageStart + Epsilon)
        {
            _y = pageStart + _contentHeight;
        }
    }

    /// <summary>Sets the opacity a CSS colour with alpha paints with, in a state saved before.</summary>
    internal static PdfCanvas Translucent(PdfCanvas canvas, PdfColor color, bool stroke) =>
        color.Transparency <= 0 ? canvas : stroke ? canvas.SetStrokeOpacity(1 - color.Transparency) : canvas.SetFillOpacity(1 - color.Transparency);

    private void DrawBox(PdfCanvas canvas, int page, Box box)
    {
        var top = box.Top!.Value;
        var style = box.Style;
        if (box.Background is { } background)
        {
            Fill(canvas, page, background, "solid", box.Left, top, box.Width, box.Bottom - top);
        }

        var (width, color, kind) = (style.BorderWidth, style.BorderColor, style.BorderStyle);
        Fill(canvas, page, color.Top, kind.Top, box.Left, top, box.Width, width.Top);
        Fill(canvas, page, color.Bottom, kind.Bottom, box.Left, box.Bottom - width.Bottom, box.Width, width.Bottom);
        Fill(canvas, page, color.Left, kind.Left, box.Left, top, width.Left, box.Bottom - top);
        Fill(canvas, page, color.Right, kind.Right, box.Left + box.Width - width.Right, top, width.Right, box.Bottom - top);
    }

    /// <summary>
    /// Paints the part on <paramref name="page"/> of a rectangle of the column: filled, or for a dashed or dotted border
    /// side, a dashed line along its length as thick as it is thin.
    /// </summary>
    // shortcut: double, groove, ridge, inset and outset borders are painted solid in their colour.
    private void Fill(PdfCanvas canvas, int page, PdfColor? color, string kind, double x, double top, double width, double height)
    {
        var (start, end) = (page * _contentHeight, (page + 1) * _contentHeight);
        var (from, to) = (Math.Max(top, start), Math.Min(top + height, end));
        if (color is not { } paint || width <= 0 || to - from <= Epsilon)
        {
            return;
        }

        var (pdfTop, pdfBottom) = (PdfY(page, from), PdfY(page, to));
        canvas.SaveState();
        Translucent(canvas, paint, stroke: kind is "dashed" or "dotted");
        if (kind is "dashed" or "dotted")
        {
            var horizontal = width >= height;
            var thickness = horizontal ? height : width;
            canvas.SetStrokeColor(paint).SetLineWidth(thickness).SetDash(kind == "dashed" ? [3 * thickness, 3 * thickness] : [thickness, thickness]);
            if (horizontal)
            {
                canvas.MoveTo(x, (pdfTop + pdfBottom) / 2).LineTo(x + width, (pdfTop + pdfBottom) / 2);
            }
            else
            {
                canvas.MoveTo(x + (width / 2), pdfTop).LineTo(x + (width / 2), pdfBottom);
            }

            canvas.Stroke();
        }
        else
        {
            canvas.SetFillColor(paint).Rectangle(x, pdfBottom, width, pdfTop - pdfBottom).Fill();
        }

        canvas.RestoreState();
    }

    /// <summary>
    /// The runs of a block's inline content, its white space processed as <c>white-space</c> says (CSS Text 3, 4):
    /// collapsed to one space, line breaks kept, or all kept, a kept space being a no-break one where lines may not wrap.
    /// In a vertical flow (<paramref name="vertical"/>), the characters that stand upright take their font's vertical form.
    /// </summary>
    private sealed class InlineContent(bool vertical)
    {
        private bool _afterSpace = true;
        private int _column;

        public List<TextRun> Runs { get; } = [];

        /// <summary>Whether anything shows: white space that collapses away alone makes no line.</summary>
        public bool HasContent { get; private set; }

        public void AddImage(TextRun run)
        {
            Runs.Add(run);
            (HasContent, _afterSpace) = (true, false);
            _column++;
        }

        public void AddBreak(TextRun run)
        {
            Runs.Add(run with { Text = "\n" });
            (HasContent, _afterSpace, _column) = (true, true, 0);
        }

        public void AddText(string text, CssComputedStyle style, TextRun run, IReadOnlyList<HtmlFont> fonts)
        {
            var mode = style.WhiteSpace;
            var collapse = mode is "normal" or "nowrap" or "pre-line";
            var keepBreaks = mode is not ("normal" or "nowrap");
            var wrap = mode is not ("nowrap" or "pre");
            var output = new StringBuilder(text.Length);
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                if (c == '\n' && keepBreaks)
                {
                    output.Append('\n');
                    (HasContent, _afterSpace, _column) = (true, true, 0);
                }
                else if (c is ' ' or '\t' or '\n' or '\r' or '\f')
                {
                    if (collapse)
                    {
                        if (!_afterSpace)
                        {
                            output.Append(wrap ? ' ' : ' ');
                            _afterSpace = true;
                            _column++;
                        }

                        continue;
                    }

                    // Kept spaces: no-break ones, but where lines wrap, the last of a run is a space a line may break at.
                    var count = c == '\t' ? 8 - (_column % 8) : 1;
                    var lastOfRun = i + 1 >= text.Length || text[i + 1] is not (' ' or '\t');
                    output.Append(' ', count - 1).Append(wrap && lastOfRun ? ' ' : ' ');
                    (HasContent, _afterSpace) = (true, true);
                    _column += count;
                }
                else
                {
                    output.Append(c);
                    (HasContent, _afterSpace) = (true, false);
                    _column++;
                }
            }

            if (output.Length > 0)
            {
                var pieces = HtmlFonts.Split(output.ToString(), fonts).Select(piece => run with { Text = piece.Text, Font = piece.Font, Synthetic = piece.Synthetic });
                Runs.AddRange(vertical ? pieces.SelectMany(piece => Upright(piece, style)) : pieces);
            }
        }
    }
}
