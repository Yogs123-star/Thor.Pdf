// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using System.Text;
using Thor.Pdf.Drawing;
using Thor.Pdf.Geometry;
using Thor.Pdf.Model;

namespace Thor.Pdf.Document;

public sealed partial class PdfDocument
{
    /// <summary>Deepest bookmark tree read, and most bookmarks read: deeper or further ones are left out, which also stops a loop.</summary>
    private const int MaxOutlineDepth = 32;
    private const int MaxOutlineItems = 10_000;

    /// <summary>
    /// The bookmarks (the document outline, ISO 32000-1, 12.3.3), top level first, each with its kids; those added by
    /// <see cref="AddOutlineItem"/> included. Named destinations and <c>GoTo</c> actions are followed to their page.
    /// Read again on each call.
    /// </summary>
    /// <exception cref="ObjectDisposedException">The document was disposed.</exception>
    public IReadOnlyList<PdfOutlineItem> Outline
    {
        get
        {
            ThrowIfDisposed();
            lock (_editsSync)
            {
                if (Resolve(Catalog["Outlines"]) is not PdfDictionary root)
                {
                    return [];
                }

                var budget = MaxOutlineItems;
                var pages = PageIndexes();
                var destinations = new Lazy<Dictionary<string, PdfObject>>(NamedDestinations);
                return ReadOutline(root["First"], pages, destinations, 0, ref budget);
            }
        }
    }

    /// <summary>
    /// Adds a bookmark that goes to the page at <paramref name="pageIndex"/>, after the last bookmark of
    /// <paramref name="parent"/>, or of the top level when it is null. A parent gets shown open.
    /// </summary>
    /// <param name="title">The text shown.</param>
    /// <param name="pageIndex">The page, from 0; the whole page is shown.</param>
    /// <param name="parent">The bookmark to add it under, from <see cref="Outline"/> or an earlier call; null for the top level.</param>
    /// <returns>The new bookmark.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="title"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="pageIndex"/> is out of range.</exception>
    /// <exception cref="ArgumentException"><paramref name="parent"/> is not a bookmark object of this document.</exception>
    /// <exception cref="ObjectDisposedException">The document was disposed.</exception>
    public PdfOutlineItem AddOutlineItem(string title, int pageIndex, PdfOutlineItem? parent = null)
    {
        ArgumentNullException.ThrowIfNull(title);
        ThrowIfDisposed();
        lock (_editsSync)
        {
            var page = PageReference(pageIndex);
            PdfReference holderReference;
            if (parent is null)
            {
                if (Catalog["Outlines"] is PdfReference rootReference && Resolve(rootReference) is PdfDictionary)
                {
                    holderReference = rootReference;
                }
                else
                {
                    holderReference = AddObject(Resolve(Catalog["Outlines"]) as PdfDictionary ?? new PdfDictionary { ["Type"] = new PdfName("Outlines") });
                    Catalog["Outlines"] = holderReference;
                }
            }
            else
            {
                holderReference = parent.Reference ?? throw new ArgumentException("This bookmark has no object of its own to hold kids.", nameof(parent));
            }

            if (Resolve(holderReference) is not PdfDictionary holder)
            {
                throw new ArgumentException("The parent bookmark is not an object of this document.", nameof(parent));
            }

            var item = new PdfDictionary
            {
                ["Title"] = new PdfString(title),
                ["Parent"] = holderReference,
                ["Dest"] = new PdfArray([page, new PdfName("Fit")]),
            };
            var reference = AddObject(item);
            if (holder["Last"] is PdfReference last && Resolve(last) is PdfDictionary previous)
            {
                previous["Next"] = reference;
                item["Prev"] = last;
            }
            else
            {
                holder["First"] = reference;
            }

            holder["Last"] = reference;
            ShowOneMore(holder, parent is null);
            return new PdfOutlineItem(reference, title, pageIndex, null, []);
        }
    }

    /// <summary>
    /// Adds a link to a web address over <paramref name="area"/> of the page at <paramref name="pageIndex"/>, without a
    /// border: draw the text that shows it.
    /// </summary>
    /// <param name="pageIndex">The page, from 0.</param>
    /// <param name="area">The area that is clicked, in user space.</param>
    /// <param name="uri">The address.</param>
    /// <exception cref="ArgumentNullException"><paramref name="uri"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="pageIndex"/> is out of range.</exception>
    /// <exception cref="ArgumentException">The area is empty or not finite.</exception>
    /// <exception cref="ObjectDisposedException">The document was disposed.</exception>
    public void AddLink(int pageIndex, PdfRectangle area, string uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        AddLink(pageIndex, area, link => link["A"] = new PdfDictionary
        {
            ["S"] = new PdfName("URI"),
            ["URI"] = new PdfString(Encoding.ASCII.GetBytes(uri.Normalize(NormalizationForm.FormC).Replace(" ", "%20", StringComparison.Ordinal))),
        });
    }

    /// <summary>Adds a link to the page at <paramref name="targetPageIndex"/>, shown whole, over <paramref name="area"/>; see <see cref="AddLink(int, PdfRectangle, string)"/>.</summary>
    /// <param name="pageIndex">The page holding the link, from 0.</param>
    /// <param name="area">The area that is clicked, in user space.</param>
    /// <param name="targetPageIndex">The page it goes to, from 0.</param>
    /// <exception cref="ArgumentOutOfRangeException">A page index is out of range.</exception>
    /// <exception cref="ArgumentException">The area is empty or not finite.</exception>
    /// <exception cref="ObjectDisposedException">The document was disposed.</exception>
    public void AddLink(int pageIndex, PdfRectangle area, int targetPageIndex)
    {
        lock (_editsSync)
        {
            var target = PageReference(targetPageIndex);
            AddLink(pageIndex, area, link => link["Dest"] = new PdfArray([target, new PdfName("Fit")]));
        }
    }

    /// <summary>
    /// Adds a highlight (a text markup annotation, ISO 32000-1, 12.5.6.10) over <paramref name="quads"/> of the page at
    /// <paramref name="pageIndex"/>, with an appearance that multiplies <paramref name="color"/> over the text as
    /// viewers draw highlights. <see cref="Search.PdfSearchHit.Quads"/> fit it as they are.
    /// </summary>
    /// <param name="pageIndex">The page, from 0.</param>
    /// <param name="quads">The areas to highlight, at least one, in user space.</param>
    /// <param name="color">The colour, yellow when null; an RGB, gray or CMYK colour.</param>
    /// <param name="note">The text of the note viewers show with it, or null.</param>
    /// <exception cref="ArgumentNullException"><paramref name="quads"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="pageIndex"/> is out of range.</exception>
    /// <exception cref="ArgumentException">There is no quad, or a quad is not finite.</exception>
    /// <exception cref="ObjectDisposedException">The document was disposed.</exception>
    public void AddHighlight(int pageIndex, IReadOnlyList<PdfQuad> quads, PdfColor? color = null, string? note = null) =>
        AddTextMarkup(pageIndex, "Highlight", quads, color ?? PdfColor.Rgb(1, 1, 0), note, (content, quad) =>
        {
            content.Append(CultureInfo.InvariantCulture, $"{N(quad.BottomLeft.X)} {N(quad.BottomLeft.Y)} m {N(quad.BottomRight.X)} {N(quad.BottomRight.Y)} l ");
            content.Append(CultureInfo.InvariantCulture, $"{N(quad.TopRight.X)} {N(quad.TopRight.Y)} l {N(quad.TopLeft.X)} {N(quad.TopLeft.Y)} l h f\n");
        });

    /// <summary>Adds an underline (ISO 32000-1, 12.5.6.10) under the text of <paramref name="quads"/>; see <see cref="AddHighlight"/>.</summary>
    /// <param name="pageIndex">The page, from 0.</param>
    /// <param name="quads">The areas whose text is underlined, at least one, in user space.</param>
    /// <param name="color">The colour, red when null; an RGB, gray or CMYK colour.</param>
    /// <param name="note">The text of the note viewers show with it, or null.</param>
    /// <exception cref="ArgumentNullException"><paramref name="quads"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="pageIndex"/> is out of range.</exception>
    /// <exception cref="ArgumentException">There is no quad, or a quad is not finite.</exception>
    /// <exception cref="ObjectDisposedException">The document was disposed.</exception>
    public void AddUnderline(int pageIndex, IReadOnlyList<PdfQuad> quads, PdfColor? color = null, string? note = null) =>
        AddTextMarkup(pageIndex, "Underline", quads, color ?? PdfColor.Rgb(1, 0, 0), note, (content, quad) => Across(content, quad, 0.07));

    /// <summary>Adds a strikeout (ISO 32000-1, 12.5.6.10) through the text of <paramref name="quads"/>; see <see cref="AddHighlight"/>.</summary>
    /// <param name="pageIndex">The page, from 0.</param>
    /// <param name="quads">The areas whose text is struck out, at least one, in user space.</param>
    /// <param name="color">The colour, red when null; an RGB, gray or CMYK colour.</param>
    /// <param name="note">The text of the note viewers show with it, or null.</param>
    /// <exception cref="ArgumentNullException"><paramref name="quads"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="pageIndex"/> is out of range.</exception>
    /// <exception cref="ArgumentException">There is no quad, or a quad is not finite.</exception>
    /// <exception cref="ObjectDisposedException">The document was disposed.</exception>
    public void AddStrikeOut(int pageIndex, IReadOnlyList<PdfQuad> quads, PdfColor? color = null, string? note = null) =>
        AddTextMarkup(pageIndex, "StrikeOut", quads, color ?? PdfColor.Rgb(1, 0, 0), note, (content, quad) => Across(content, quad, 0.45));

    /// <summary>Adds a squiggly underline (ISO 32000-1, 12.5.6.10) under the text of <paramref name="quads"/>; see <see cref="AddHighlight"/>.</summary>
    /// <param name="pageIndex">The page, from 0.</param>
    /// <param name="quads">The areas whose text is underlined, at least one, in user space.</param>
    /// <param name="color">The colour, red when null; an RGB, gray or CMYK colour.</param>
    /// <param name="note">The text of the note viewers show with it, or null.</param>
    /// <exception cref="ArgumentNullException"><paramref name="quads"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="pageIndex"/> is out of range.</exception>
    /// <exception cref="ArgumentException">There is no quad, or a quad is not finite.</exception>
    /// <exception cref="ObjectDisposedException">The document was disposed.</exception>
    public void AddSquiggly(int pageIndex, IReadOnlyList<PdfQuad> quads, PdfColor? color = null, string? note = null) =>
        AddTextMarkup(pageIndex, "Squiggly", quads, color ?? PdfColor.Rgb(1, 0, 0), note, Squiggle);

    /// <summary>
    /// Adds a note (a text annotation, ISO 32000-1, 12.5.6.4): an icon at <paramref name="position"/> of the page at
    /// <paramref name="pageIndex"/>, which viewers open to show <paramref name="text"/>.
    /// </summary>
    /// <param name="pageIndex">The page, from 0.</param>
    /// <param name="position">The top-left corner of the icon, 20 points wide and high, in user space.</param>
    /// <param name="text">The text of the note.</param>
    /// <param name="color">The icon's colour, yellow when null; an RGB, gray or CMYK colour.</param>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="pageIndex"/> is out of range.</exception>
    /// <exception cref="ArgumentException">The position is not finite.</exception>
    /// <exception cref="ObjectDisposedException">The document was disposed.</exception>
    public void AddNote(int pageIndex, PdfPoint position, string text, PdfColor? color = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!double.IsFinite(position.X) || !double.IsFinite(position.Y))
        {
            throw new ArgumentException("A note is placed at a finite point.", nameof(position));
        }

        var box = new PdfRectangle(position.X, position.Y - 20, position.X + 20, position.Y);
        var (x, y) = (box.Left, box.Bottom);
        var content = new StringBuilder();
        content.Append(CultureInfo.InvariantCulture, $"0 G 0.8 w {N(x + 1)} {N(y + 4)} 18 15 re B\n");
        content.Append(CultureInfo.InvariantCulture, $"{N(x + 4)} {N(y + 4)} m {N(x + 4)} {N(y + 1)} l {N(x + 8)} {N(y + 4)} l h B\n");
        content.Append(CultureInfo.InvariantCulture, $"{N(x + 4)} {N(y + 14)} m {N(x + 16)} {N(y + 14)} l {N(x + 4)} {N(y + 10.5)} m {N(x + 16)} {N(y + 10.5)} l ");
        content.Append(CultureInfo.InvariantCulture, $"{N(x + 4)} {N(y + 7)} m {N(x + 12)} {N(y + 7)} l S\n");
        AddMarkupAnnotation(pageIndex, "Text", box, color ?? PdfColor.Rgb(1, 1, 0), text, content, fill: true, blend: false, annotation =>
        {
            annotation["Name"] = new PdfName("Comment");
            annotation["F"] = new PdfNumber(4 | 8 | 16); // Printed, and kept the same size and upright when zoomed or turned.
        });
    }

    /// <summary>
    /// Adds a freehand drawing (an ink annotation, ISO 32000-1, 12.5.6.13) to the page at <paramref name="pageIndex"/>:
    /// each stroke a line through its points, with round ends and joins.
    /// </summary>
    /// <param name="pageIndex">The page, from 0.</param>
    /// <param name="strokes">The strokes, at least one, each of at least one point, in user space.</param>
    /// <param name="color">The colour, blue when null; an RGB, gray or CMYK colour.</param>
    /// <param name="width">The line width, in points, above 0.</param>
    /// <param name="note">The text of the note viewers show with it, or null.</param>
    /// <exception cref="ArgumentNullException"><paramref name="strokes"/> or a stroke is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="pageIndex"/> is out of range, or <paramref name="width"/> is not above 0 or not finite.</exception>
    /// <exception cref="ArgumentException">There is no stroke, a stroke has no point, or a point is not finite.</exception>
    /// <exception cref="ObjectDisposedException">The document was disposed.</exception>
    public void AddInk(int pageIndex, IReadOnlyList<IReadOnlyList<PdfPoint>> strokes, PdfColor? color = null, double width = 1, string? note = null)
    {
        ArgumentNullException.ThrowIfNull(strokes);
        if (!double.IsFinite(width) || width <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), width, "An ink line has a finite width above 0.");
        }

        foreach (var stroke in strokes)
        {
            ArgumentNullException.ThrowIfNull(stroke, nameof(strokes));
        }

        var points = strokes.SelectMany(stroke => stroke).ToList();
        if (strokes.Count == 0 || strokes.Any(stroke => stroke.Count == 0) || points.Any(p => !double.IsFinite(p.X) || !double.IsFinite(p.Y)))
        {
            throw new ArgumentException("An ink annotation has strokes, each of at least one finite point.", nameof(strokes));
        }

        var bounds = PdfRectangle.FromPoints(points);
        var box = new PdfRectangle(bounds.Left - width, bounds.Bottom - width, bounds.Right + width, bounds.Top + width);
        var content = new StringBuilder().Append(CultureInfo.InvariantCulture, $"{N(width)} w 1 J 1 j\n");
        foreach (var stroke in strokes)
        {
            content.Append(CultureInfo.InvariantCulture, $"{N(stroke[0].X)} {N(stroke[0].Y)} m");
            foreach (var point in stroke.Count == 1 ? stroke : stroke.Skip(1))
            {
                content.Append(CultureInfo.InvariantCulture, $" {N(point.X)} {N(point.Y)} l");
            }

            content.Append(" S\n");
        }

        AddMarkupAnnotation(pageIndex, "Ink", box, color ?? PdfColor.Rgb(0, 0, 1), note, content, fill: false, blend: false, annotation =>
        {
            annotation["InkList"] = new PdfArray(strokes.Select(stroke => (PdfObject)new PdfArray(stroke.SelectMany(p => new PdfObject[] { new PdfNumber(p.X), new PdfNumber(p.Y) }))));
            annotation["BS"] = new PdfDictionary { ["W"] = new PdfNumber(width) };
        });
    }

    /// <summary>Adds a text markup annotation over <paramref name="quads"/>, its appearance drawn quad by quad by <paramref name="draw"/>.</summary>
    private void AddTextMarkup(int pageIndex, string subtype, IReadOnlyList<PdfQuad> quads, PdfColor paint, string? note, Action<StringBuilder, PdfQuad> draw)
    {
        ArgumentNullException.ThrowIfNull(quads);
        var points = quads.SelectMany(q => new[] { q.TopLeft, q.TopRight, q.BottomLeft, q.BottomRight }).ToList();
        if (quads.Count == 0 || points.Any(p => !double.IsFinite(p.X) || !double.IsFinite(p.Y)))
        {
            throw new ArgumentException("A text markup annotation covers at least one quad, of finite points.", nameof(quads));
        }

        var content = new StringBuilder();
        foreach (var quad in quads)
        {
            draw(content, quad);
        }

        var highlight = subtype == "Highlight";
        AddMarkupAnnotation(pageIndex, subtype, PdfRectangle.FromPoints(points), paint, note, content, fill: highlight, blend: highlight, annotation =>
            annotation["QuadPoints"] = new PdfArray(points.SelectMany(p => new PdfObject[] { new PdfNumber(p.X), new PdfNumber(p.Y) })));
    }

    /// <summary>
    /// Adds an annotation of <paramref name="subtype"/> over <paramref name="box"/> with its colour, note and normal
    /// appearance, <paramref name="content"/> drawn after the colour is set (as fill when <paramref name="fill"/>, else
    /// as stroke) and multiplied over the page when <paramref name="blend"/>; <paramref name="complete"/> adds the
    /// subtype's own entries.
    /// </summary>
    private void AddMarkupAnnotation(int pageIndex, string subtype, PdfRectangle box, PdfColor paint, string? note, StringBuilder content, bool fill, bool blend, Action<PdfDictionary> complete)
    {
        RequireColor(paint.Space, "color");
        var colour = Operands(paint.Components) + paint.Space switch
        {
            PdfColorSpace.Gray => fill ? " g\n" : " G\n",
            PdfColorSpace.Cmyk => fill ? " k\n" : " K\n",
            _ => fill ? " rg\n" : " RG\n",
        };
        content.Insert(0, (blend ? "/GS0 gs " : string.Empty) + colour);
        lock (_editsSync)
        {
            var page = PageReference(pageIndex);
            var appearance = new PdfStream();
            appearance.Dictionary["Type"] = new PdfName("XObject");
            appearance.Dictionary["Subtype"] = new PdfName("Form");
            appearance.Dictionary["BBox"] = Numbers(box.Left, box.Bottom, box.Right, box.Top);
            appearance.Dictionary["Resources"] = blend
                ? new PdfDictionary { ["ExtGState"] = new PdfDictionary { ["GS0"] = new PdfDictionary { ["Type"] = new PdfName("ExtGState"), ["BM"] = new PdfName("Multiply") } } }
                : new PdfDictionary();
            appearance.SetData(Encoding.ASCII.GetBytes(content.ToString()));
            var annotation = new PdfDictionary
            {
                ["Type"] = new PdfName("Annot"),
                ["Subtype"] = new PdfName(subtype),
                ["Rect"] = Numbers(box.Left, box.Bottom, box.Right, box.Top),
                ["C"] = new PdfArray(paint.Components.Select(c => (PdfObject)new PdfNumber(c))),
                ["F"] = new PdfNumber(4),
                ["P"] = page,
                ["M"] = new PdfString(PdfDate.Format(DateTimeOffset.Now)),
                ["AP"] = new PdfDictionary { ["N"] = AddObject(appearance) },
            };
            if (note is not null)
            {
                annotation["Contents"] = new PdfString(note);
            }

            complete(annotation);
            AppendAnnotation(page, AddObject(annotation));
        }
    }

    /// <summary>Strokes a line across <paramref name="quad"/>, <paramref name="height"/> of the way up from its base.</summary>
    private static void Across(StringBuilder content, PdfQuad quad, double height)
    {
        var (up, thickness) = Up(quad);
        var (from, to) = (Along(quad.BottomLeft, up, height), Along(quad.BottomRight, up, height));
        content.Append(CultureInfo.InvariantCulture, $"{N(thickness)} w {N(from.X)} {N(from.Y)} m {N(to.X)} {N(to.Y)} l S\n");
    }

    /// <summary>Strokes a zigzag along the base of <paramref name="quad"/>, a wave about every quarter of its height.</summary>
    private static void Squiggle(StringBuilder content, PdfQuad quad)
    {
        var (up, thickness) = Up(quad);
        var height = thickness * 14;
        var (dx, dy) = (quad.BottomRight.X - quad.BottomLeft.X, quad.BottomRight.Y - quad.BottomLeft.Y);
        var steps = Math.Clamp((int)Math.Ceiling(Math.Sqrt((dx * dx) + (dy * dy)) / Math.Max(height / 4, 0.5)), 2, 2000);
        content.Append(CultureInfo.InvariantCulture, $"{N(thickness)} w 1 j");
        for (var i = 0; i <= steps; i++)
        {
            var t = (double)i / steps;
            var on = new PdfPoint(quad.BottomLeft.X + (dx * t), quad.BottomLeft.Y + (dy * t));
            var point = Along(on, up, i % 2 == 0 ? 0.02 : 0.1);
            content.Append(CultureInfo.InvariantCulture, $" {N(point.X)} {N(point.Y)} {(i == 0 ? "m" : "l")}");
        }

        content.Append(" S\n");
    }

    /// <summary>The vector from the base of <paramref name="quad"/> to its top, and the width of a line drawn under its text.</summary>
    private static ((double X, double Y) Up, double Thickness) Up(PdfQuad quad)
    {
        var up = (X: quad.TopLeft.X - quad.BottomLeft.X, Y: quad.TopLeft.Y - quad.BottomLeft.Y);
        return (up, Math.Max(Math.Sqrt((up.X * up.X) + (up.Y * up.Y)) / 14, 0.5));
    }

    private static PdfPoint Along(PdfPoint from, (double X, double Y) up, double share) => new(from.X + (up.X * share), from.Y + (up.Y * share));

    /// <summary>The links of the page whose object is <paramref name="pageNumber"/>, as edited.</summary>
    internal IReadOnlyList<PdfLink> LinksOf(int pageNumber)
    {
        lock (_editsSync)
        {
            if (pageNumber <= 0 || GetObject(new PdfReference(pageNumber, 0)) is not PdfDictionary page || Resolve(page["Annots"]) is not PdfArray annotations)
            {
                return [];
            }

            var pages = PageIndexes();
            var destinations = new Lazy<Dictionary<string, PdfObject>>(NamedDestinations);
            var links = new List<PdfLink>();
            foreach (var entry in annotations)
            {
                if (Resolve(entry) is not PdfDictionary annotation || Resolve(annotation["Subtype"]) is not PdfName { Value: "Link" }
                    || Resolve(annotation["Rect"]) is not PdfArray { Count: 4 } rect || rect.Select(Resolve).OfType<PdfNumber>().Select(n => n.Value).ToArray() is not { Length: 4 } r)
                {
                    continue;
                }

                var (uri, index) = Target(annotation, pages, destinations);
                links.Add(new PdfLink(PdfRectangle.FromPoints([new PdfPoint(r[0], r[1]), new PdfPoint(r[2], r[3])]), uri, index));
            }

            return links;
        }
    }

    private void AddLink(int pageIndex, PdfRectangle area, Action<PdfDictionary> target)
    {
        if (!(double.IsFinite(area.Left) && double.IsFinite(area.Bottom) && double.IsFinite(area.Right) && double.IsFinite(area.Top)) || area.Width <= 0 || area.Height <= 0)
        {
            throw new ArgumentException("A link's area has a finite size above 0.", nameof(area));
        }

        ThrowIfDisposed();
        lock (_editsSync)
        {
            var page = PageReference(pageIndex);
            var link = new PdfDictionary
            {
                ["Type"] = new PdfName("Annot"),
                ["Subtype"] = new PdfName("Link"),
                ["Rect"] = Numbers(area.Left, area.Bottom, area.Right, area.Top),
                ["Border"] = Numbers(0, 0, 0),
                ["F"] = new PdfNumber(4),
                ["P"] = page,
            };
            target(link);
            AppendAnnotation(page, AddObject(link));
        }
    }

    private void AppendAnnotation(PdfReference page, PdfReference annotation)
    {
        var dictionary = (PdfDictionary)GetObject(page);
        if (Resolve(dictionary["Annots"]) is PdfArray annotations)
        {
            if (dictionary["Annots"] is PdfReference shared)
            {
                // An array other pages may share: this page gets its own copy.
                annotations = new PdfArray(annotations);
            }

            annotations.Add(annotation);
            dictionary["Annots"] = annotations;
        }
        else
        {
            dictionary["Annots"] = new PdfArray([annotation]);
        }
    }

    private PdfReference PageReference(int pageIndex)
    {
        var numbers = PageObjectNumbers();
        ArgumentOutOfRangeException.ThrowIfNegative(pageIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(pageIndex, numbers.Length);
        return new PdfReference(numbers[pageIndex], 0);
    }

    /// <summary>For each page object number, the page's index.</summary>
    private Dictionary<int, int> PageIndexes()
    {
        var numbers = PageObjectNumbers();
        var indexes = new Dictionary<int, int>(numbers.Length);
        for (var i = 0; i < numbers.Length; i++)
        {
            indexes.TryAdd(numbers[i], i);
        }

        return indexes;
    }

    /// <summary>Counts one more visible bookmark in <paramref name="holder"/> and in its open ancestors, up to the root.</summary>
    private void ShowOneMore(PdfDictionary holder, bool isRoot)
    {
        var current = holder;
        var root = isRoot;
        for (var depth = 0; depth <= MaxOutlineDepth; depth++)
        {
            var count = Resolve(current["Count"]) is PdfNumber number ? (long)number.Value : 0;
            if (!root && count < 0)
            {
                current["Count"] = new PdfNumber(count - 1); // A closed bookmark counts what it would show, negated.
                return;
            }

            current["Count"] = new PdfNumber(count + 1);
            if (root || Resolve(current["Parent"]) is not PdfDictionary parent)
            {
                return;
            }

            root = Resolve(parent["Parent"]) is not PdfDictionary;
            current = parent;
        }
    }

    private List<PdfOutlineItem> ReadOutline(PdfObject? first, Dictionary<int, int> pages, Lazy<Dictionary<string, PdfObject>> destinations, int depth, ref int budget)
    {
        var items = new List<PdfOutlineItem>();
        if (depth > MaxOutlineDepth)
        {
            return items;
        }

        var seen = new HashSet<int>();
        var next = first;
        while (budget-- > 0 && (next is not PdfReference r || seen.Add(r.Number)) && Resolve(next) is PdfDictionary item)
        {
            var title = Resolve(item["Title"]) is PdfString t ? t.Text : string.Empty;
            var (uri, index) = Target(item, pages, destinations);
            var children = ReadOutline(item["First"], pages, destinations, depth + 1, ref budget);
            items.Add(new PdfOutlineItem(next as PdfReference, title, index, uri, children));
            next = item["Next"];
        }

        return items;
    }

    /// <summary>Where a bookmark or link goes: its <c>/Dest</c>, else its <c>GoTo</c> or <c>URI</c> action.</summary>
    private (string? Uri, int? PageIndex) Target(PdfDictionary item, Dictionary<int, int> pages, Lazy<Dictionary<string, PdfObject>> destinations)
    {
        var destination = Resolve(item["Dest"]);
        if (destination is PdfNull && Resolve(item["A"]) is PdfDictionary action)
        {
            switch (Resolve(action["S"]))
            {
                case PdfName { Value: "URI" } when Resolve(action["URI"]) is PdfString uri:
                    return (Encoding.Latin1.GetString(uri.Bytes), null);
                case PdfName { Value: "GoTo" }:
                    destination = Resolve(action["D"]);
                    break;
            }
        }

        if (destination is PdfString or PdfName)
        {
            var key = destination is PdfString s ? s.Text : ((PdfName)destination).Value;
            destination = destinations.Value.TryGetValue(key, out var named) ? Resolve(named) : PdfNull.Instance;
        }

        if (destination is PdfDictionary withD)
        {
            destination = Resolve(withD["D"]);
        }

        return destination is PdfArray { Count: > 0 } array && array[0] is PdfReference page && pages.TryGetValue(page.Number, out var index)
            ? (null, index)
            : (null, null);
    }

    /// <summary>The named destinations: the catalog's <c>/Dests</c> and its <c>/Names /Dests</c> tree.</summary>
    private Dictionary<string, PdfObject> NamedDestinations()
    {
        var result = new Dictionary<string, PdfObject>(StringComparer.Ordinal);
        if (Resolve(Catalog["Dests"]) is PdfDictionary dests)
        {
            foreach (var (key, value) in dests)
            {
                result[key] = value;
            }
        }

        if (Resolve(Catalog["Names"]) is PdfDictionary names)
        {
            var entries = new List<(string Name, PdfObject Value)>();
            CollectNames(Resolve(names["Dests"]), entries, 0);
            foreach (var (key, value) in entries)
            {
                result.TryAdd(key, value);
            }
        }

        return result;
    }

    private static PdfArray Numbers(params double[] values) => new(values.Select(v => (PdfObject)new PdfNumber(v)));

    private static string N(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    private static string Operands(IReadOnlyList<double> values) => string.Join(' ', values.Select(N));
}
