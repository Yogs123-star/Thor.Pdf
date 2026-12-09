// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Thor.Pdf.Model;
using Cos = Thor.Pdf.Objects;

namespace Thor.Pdf.Document;

/// <summary>
/// What comes along with pages copied from another document: the form fields of their widgets, joined to this
/// document's form (renamed when a name is taken), and the bookmarks of that document, rebuilt here for the pages added.
/// </summary>
internal sealed partial class PageEdits
{
    /// <summary>Deepest field or bookmark tree followed, and most bookmarks read from one document.</summary>
    private const int MaxDepth = 32;
    private const int MaxOutlineItems = 10_000;

    /// <summary>The documents pages were copied from, in the order of their first page.</summary>
    private readonly List<Copies> _sources = [];

    /// <summary>What <see cref="WriteOutlines"/> appended last time, to take it back before writing again.</summary>
    private OutlineAnchor? _anchor;
    private readonly List<int> _outlineObjects = [];

    /// <summary>A bookmark read from another document: its page as that document numbers it.</summary>
    private sealed record OutlineItem(string Title, int SourcePage, PdfObject[] DestinationTail, PdfObject? Color, PdfObject? Flags, bool Open, List<OutlineItem> Kids);

    /// <param name="Root">The outline root of this document.</param>
    /// <param name="Last">The last top-level bookmark of this document before any was appended, or null.</param>
    /// <param name="Count">The root's count then.</param>
    private sealed record OutlineAnchor(PdfReference Root, PdfReference? Last, int Count);

    private PdfObject? Target(PdfObject? value) => value is PdfReference reference ? _edits.Get(reference.Number) : value;

    private static PdfObject? Source(PdfDocument source, PdfObject? value) =>
        value is PdfReference reference ? ToPublic(source, source.ReadForCopy(reference.Number)) : value;

    private static PdfDictionary? SourceCatalog(PdfDocument source) =>
        ToPublic(source, source.ReadForCopy(source.Edits.RootNumber)) as PdfDictionary;

    // ------------------------------------------------------------------ Form fields

    /// <summary>
    /// Lists the root fields of the copied page's widgets in this document's <c>/AcroForm</c>, taking the default
    /// appearance and resources of the source form where this one has none. Under the copy's undo.
    /// </summary>
    private void JoinFields(PdfDocument source, PdfDictionary page, Copies copies, Queue<(Cos.PdfObject, int)> pending, List<int> mapped)
    {
        if (Target(page["Annots"]) is not PdfArray annotations)
        {
            return;
        }

        var roots = new List<int>();
        foreach (var annotation in annotations)
        {
            if (annotation is not PdfReference reference || _edits.Get(reference.Number) is not PdfDictionary widget
                || widget["Subtype"] is not PdfName { Value: "Widget" })
            {
                continue;
            }

            int number = reference.Number;
            var field = widget;
            for (int depth = 0; depth < MaxDepth && field["Parent"] is PdfReference parent && _edits.Get(parent.Number) is PdfDictionary up; depth++)
            {
                number = parent.Number;
                field = up;
            }

            if (!roots.Contains(number))
            {
                roots.Add(number);
            }
        }

        if (roots.Count == 0 || _edits.Get(_edits.RootNumber) is not PdfDictionary catalog)
        {
            return;
        }

        if (Target(catalog["AcroForm"]) is not PdfDictionary form)
        {
            form = new PdfDictionary();
            catalog["AcroForm"] = form;
        }

        if (Target(form["Fields"]) is not PdfArray fields)
        {
            fields = new PdfArray();
            form["Fields"] = fields;
        }

        var sourceForm = SourceCatalog(source) is { } sourceCatalog ? Source(source, sourceCatalog["AcroForm"]) as PdfDictionary : null;
        if (sourceForm is not null)
        {
            TakeFormDefaults(source, form, sourceForm, copies, pending, mapped);
        }

        var listed = new HashSet<int>(fields.OfType<PdfReference>().Select(r => r.Number));
        var names = new HashSet<string>(fields.Select(f => Target(f) is PdfDictionary d && d["T"] is PdfString t ? t.Text : null).OfType<string>(), StringComparer.Ordinal);
        foreach (var root in roots)
        {
            if (!listed.Add(root) || _edits.Get(root) is not PdfDictionary field)
            {
                continue;
            }

            if (field["T"] is PdfString { Text: var name } && !names.Add(name))
            {
                var renamed = Enumerable.Range(2, int.MaxValue - 2).Select(n => $"{name}_{n}").First(names.Add);
                field["T"] = new PdfString(renamed);
            }

            fields.Add(new PdfReference(root, 0));
        }
    }

    private void TakeFormDefaults(PdfDocument source, PdfDictionary form, PdfDictionary sourceForm, Copies copies, Queue<(Cos.PdfObject, int)> pending, List<int> mapped)
    {
        foreach (var key in new[] { "DA", "Q", "NeedAppearances" })
        {
            if (!form.ContainsKey(key) && Source(source, sourceForm[key]) is { } value and not PdfReference and not PdfNull)
            {
                form[key] = value;
            }
        }

        if (Source(source, sourceForm["DR"]) is not PdfDictionary sourceResources)
        {
            return;
        }

        var copied = (PdfDictionary)Remap(sourceResources, reference => MapReference(source, reference, copies, pending, mapped));
        if (Target(form["DR"]) is not PdfDictionary resources)
        {
            form["DR"] = copied;
            return;
        }

        // Each resource kind (fonts mostly) gains the names it lacks.
        foreach (var (kind, value) in copied)
        {
            if (Target(value) is not PdfDictionary entries)
            {
                continue;
            }

            if (Target(resources[kind]) is not PdfDictionary own)
            {
                resources[kind] = value;
                continue;
            }

            foreach (var (name, entry) in entries)
            {
                if (!own.ContainsKey(name))
                {
                    own[name] = entry;
                }
            }
        }
    }

    // ------------------------------------------------------------------ Bookmarks

    /// <summary>Reads the bookmarks of <paramref name="source"/>, once, when its first page is copied.</summary>
    private void ReadOutline(PdfDocument source, Copies copies)
    {
        _sources.Add(copies);
        if (SourceCatalog(source) is not { } catalog || Source(source, catalog["Outlines"]) is not PdfDictionary root)
        {
            return;
        }

        var destinations = new Lazy<Dictionary<string, PdfObject>>(() => NamedDestinations(source, catalog));
        int budget = MaxOutlineItems;
        copies.Outline = ReadItems(source, root["First"], destinations, 0, ref budget);
    }

    private static List<OutlineItem> ReadItems(PdfDocument source, PdfObject? first, Lazy<Dictionary<string, PdfObject>> destinations, int depth, ref int budget)
    {
        var items = new List<OutlineItem>();
        if (depth > MaxDepth)
        {
            return items;
        }

        var seen = new HashSet<int>();
        var next = first;
        while (budget-- > 0 && (next is not PdfReference r || seen.Add(r.Number)) && Source(source, next) is PdfDictionary item)
        {
            var title = Source(source, item["Title"]) is PdfString t ? t.Text : "";
            var destination = Source(source, item["Dest"]);
            if (destination is null && Source(source, item["A"]) is PdfDictionary action && action["S"] is PdfName { Value: "GoTo" })
            {
                destination = Source(source, action["D"]);
            }

            if (destination is PdfString or PdfName)
            {
                var key = destination is PdfString s ? s.Text : ((PdfName)destination).Value;
                destination = destinations.Value.TryGetValue(key, out var named) ? Source(source, named) : null;
            }

            if (destination is PdfDictionary withD)
            {
                destination = Source(source, withD["D"]);
            }

            int page = -1;
            PdfObject[] tail = [];
            if (destination is PdfArray { Count: > 0 } array && array[0] is PdfReference pageReference)
            {
                page = pageReference.Number;
                tail = [.. array.Skip(1).Select(v => v is PdfReference ? PdfNull.Instance : v)];
            }

            bool open = Source(source, item["Count"]) is PdfNumber { Value: > 0 };
            var kids = ReadItems(source, item["First"], destinations, depth + 1, ref budget);
            items.Add(new OutlineItem(title, page, tail, Source(source, item["C"]), Source(source, item["F"]), open, kids));
            next = item["Next"];
        }

        return items;
    }

    /// <summary>The named destinations: the catalog's <c>/Dests</c> dictionary and its <c>/Names /Dests</c> tree.</summary>
    private static Dictionary<string, PdfObject> NamedDestinations(PdfDocument source, PdfDictionary catalog)
    {
        var result = new Dictionary<string, PdfObject>(StringComparer.Ordinal);
        if (Source(source, catalog["Dests"]) is PdfDictionary dests)
        {
            foreach (var (key, value) in dests)
            {
                result[key] = value;
            }
        }

        if (Source(source, catalog["Names"]) is PdfDictionary names)
        {
            CollectTree(source, Source(source, names["Dests"]), result, 0);
        }

        return result;
    }

    private static void CollectTree(PdfDocument source, PdfObject? node, Dictionary<string, PdfObject> result, int depth)
    {
        if (node is not PdfDictionary dictionary || depth > MaxDepth)
        {
            return;
        }

        if (Source(source, dictionary["Names"]) is PdfArray pairs)
        {
            for (int i = 0; i + 1 < pairs.Count; i += 2)
            {
                if (Source(source, pairs[i]) is PdfString key)
                {
                    result.TryAdd(key.Text, pairs[i + 1]);
                }
            }
        }

        if (Source(source, dictionary["Kids"]) is PdfArray kids)
        {
            foreach (var kid in kids)
            {
                CollectTree(source, Source(source, kid), result, depth + 1);
            }
        }
    }

    /// <summary>
    /// Appends the bookmarks of every source after this document's own, keeping those whose page was added, and those
    /// with kept kids. What an earlier save appended is taken back first, so saving twice does not repeat them.
    /// </summary>
    private void WriteOutlines()
    {
        if (!_sources.Exists(s => s.Outline.Count > 0) || _edits.Get(_edits.RootNumber) is not PdfDictionary catalog)
        {
            return;
        }

        foreach (var number in _outlineObjects)
        {
            _edits.Set(number, PdfNull.Instance);
        }

        _outlineObjects.Clear();
        if (_anchor is null)
        {
            var rootReference = catalog["Outlines"] as PdfReference;
            if (rootReference is null)
            {
                var root = Target(catalog["Outlines"]) as PdfDictionary ?? new PdfDictionary { ["Type"] = new PdfName("Outlines") };
                rootReference = _edits.Add(root);
                catalog["Outlines"] = rootReference;
            }

            var existing = (PdfDictionary)_edits.Get(rootReference.Number);
            _anchor = new OutlineAnchor(rootReference, existing["Last"] as PdfReference, (int)Math.Abs((Target(existing["Count"]) as PdfNumber)?.Value ?? 0));
        }

        var rootDictionary = (PdfDictionary)_edits.Get(_anchor.Root.Number);
        var top = new List<(PdfReference Reference, int Visible)>();
        foreach (var copies in _sources)
        {
            foreach (var item in copies.Outline)
            {
                if (WriteItem(item, copies, _anchor.Root) is { } written)
                {
                    top.Add(written);
                }
            }
        }

        Link(top.Select(t => t.Reference).ToList(), _anchor.Last);
        if (top.Count == 0)
        {
            rootDictionary["Last"] = _anchor.Last;
            if (_anchor.Last is not null && _edits.Get(_anchor.Last.Number) is PdfDictionary last)
            {
                last["Next"] = null;
            }

            return;
        }

        if (_anchor.Last is null)
        {
            rootDictionary["First"] = top[0].Reference;
        }

        rootDictionary["Last"] = top[^1].Reference;
        rootDictionary["Count"] = new PdfNumber(_anchor.Count + top.Sum(t => 1 + t.Visible));
    }

    /// <summary>Writes one bookmark and its kids; null when neither it nor any kid points to a page here.</summary>
    /// <returns>Its reference, and how many of its descendants show when it is open.</returns>
    private (PdfReference Reference, int Visible)? WriteItem(OutlineItem item, Copies copies, PdfReference parent)
    {
        PdfArray? destination = null;
        if (item.SourcePage > 0 && copies.Numbers.TryGetValue(item.SourcePage, out var page) && _inSlots.Contains(page))
        {
            destination = new PdfArray([new PdfReference(page, 0), .. item.DestinationTail]);
        }

        var reference = _edits.Add(PdfNull.Instance);
        var kids = new List<(PdfReference Reference, int Visible)>();
        foreach (var kid in item.Kids)
        {
            if (WriteItem(kid, copies, reference) is { } written)
            {
                kids.Add(written);
            }
        }

        if (destination is null && kids.Count == 0)
        {
            _edits.Set(reference.Number, PdfNull.Instance);
            _outlineObjects.Add(reference.Number);
            return null;
        }

        var dictionary = new PdfDictionary { ["Title"] = new PdfString(item.Title), ["Parent"] = parent, ["Dest"] = destination, ["C"] = item.Color, ["F"] = item.Flags };
        int visible = kids.Sum(k => 1 + (IsOpen(k.Reference) ? k.Visible : 0));
        if (kids.Count > 0)
        {
            dictionary["First"] = kids[0].Reference;
            dictionary["Last"] = kids[^1].Reference;
            dictionary["Count"] = new PdfNumber(item.Open ? visible : -kids.Count);
        }

        _edits.Set(reference.Number, dictionary);
        _outlineObjects.Add(reference.Number);
        Link(kids.Select(k => k.Reference).ToList(), previous: null);
        return (reference, item.Open ? visible : 0);
    }

    private bool IsOpen(PdfReference item) => _edits.Get(item.Number) is PdfDictionary d && d["Count"] is PdfNumber { Value: > 0 };

    /// <summary>Chains <paramref name="items"/> by /Prev and /Next, the first after <paramref name="previous"/>.</summary>
    private void Link(List<PdfReference> items, PdfReference? previous)
    {
        for (int i = 0; i < items.Count; i++)
        {
            var item = (PdfDictionary)_edits.Get(items[i].Number);
            var before = i == 0 ? previous : items[i - 1];
            item["Prev"] = before;
            item["Next"] = i + 1 < items.Count ? items[i + 1] : null;
            if (i == 0 && previous is not null && _edits.Get(previous.Number) is PdfDictionary anchor)
            {
                anchor["Next"] = items[0];
            }
        }
    }
}
