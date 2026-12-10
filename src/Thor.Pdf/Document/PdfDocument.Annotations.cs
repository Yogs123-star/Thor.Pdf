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
    public void AddHighlight(int pageIndex, IReadOnlyList<PdfQuad> quads, PdfColor? color = null, string? note = null)
    {
        ArgumentNullException.ThrowIfNull(quads);
        var points = quads.SelectMany(q => new[] { q.TopLeft, q.TopRight, q.BottomLeft, q.BottomRight }).ToList();
        if (quads.Count == 0 || points.Any(p => !double.IsFinite(p.X) || !double.IsFinite(p.Y)))
        {
            throw new ArgumentException("A highlight covers at least one quad, of finite points.", nameof(quads));
        }

        var paint = color ?? PdfColor.Rgb(1, 1, 0);
        RequireAllowed(paint.Space == PdfColorSpace.Cmyk, "a CMYK colour cannot be painted under its sRGB output intent", nameof(color));
        var box = PdfRectangle.FromPoints(points);
        var content = new StringBuilder("/GS0 gs ");
        content.Append(Operands(paint.Components)).Append(paint.Space switch { PdfColorSpace.Gray => " g\n", PdfColorSpace.Cmyk => " k\n", _ => " rg\n" });
        foreach (var quad in quads)
        {
            content.Append(CultureInfo.InvariantCulture, $"{N(quad.BottomLeft.X)} {N(quad.BottomLeft.Y)} m {N(quad.BottomRight.X)} {N(quad.BottomRight.Y)} l ");
            content.Append(CultureInfo.InvariantCulture, $"{N(quad.TopRight.X)} {N(quad.TopRight.Y)} l {N(quad.TopLeft.X)} {N(quad.TopLeft.Y)} l h f\n");
        }

        lock (_editsSync)
        {
            var page = PageReference(pageIndex);
            var appearance = new PdfStream();
            appearance.Dictionary["Type"] = new PdfName("XObject");
            appearance.Dictionary["Subtype"] = new PdfName("Form");
            appearance.Dictionary["BBox"] = Numbers(box.Left, box.Bottom, box.Right, box.Top);
            appearance.Dictionary["Resources"] = new PdfDictionary
            {
                ["ExtGState"] = new PdfDictionary { ["GS0"] = new PdfDictionary { ["Type"] = new PdfName("ExtGState"), ["BM"] = new PdfName("Multiply") } },
            };
            appearance.SetData(Encoding.ASCII.GetBytes(content.ToString()));
            var highlight = new PdfDictionary
            {
                ["Type"] = new PdfName("Annot"),
                ["Subtype"] = new PdfName("Highlight"),
                ["Rect"] = Numbers(box.Left, box.Bottom, box.Right, box.Top),
                ["QuadPoints"] = new PdfArray(points.SelectMany(p => new PdfObject[] { new PdfNumber(p.X), new PdfNumber(p.Y) })),
                ["C"] = new PdfArray(paint.Components.Select(c => (PdfObject)new PdfNumber(c))),
                ["F"] = new PdfNumber(4),
                ["P"] = page,
                ["M"] = new PdfString(PdfDate.Format(DateTimeOffset.Now)),
                ["AP"] = new PdfDictionary { ["N"] = AddObject(appearance) },
            };
            if (note is not null)
            {
                highlight["Contents"] = new PdfString(note);
            }

            AppendAnnotation(page, AddObject(highlight));
        }
    }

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
