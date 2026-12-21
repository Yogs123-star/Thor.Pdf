// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Thor.Pdf.Document;
using Thor.Pdf.Drawing;
using Thor.Pdf.Model;

namespace Thor.Pdf.Forms;

/// <summary>
/// The interactive form of a document (AcroForm, ISO 32000-1, 12.7): its fields, read from the field tree of the
/// catalog's <c>/AcroForm</c> as edited, filled through <see cref="PdfFormField"/>, and flattened. Only AcroForm fields
/// are read: an XFA form's own data is not, and flattening removes it.
/// </summary>
public sealed partial class PdfForm
{
    private const int MaxDepth = 32;
    private readonly PdfDocument _document;

    internal PdfForm(PdfDocument document) => _document = document;

    /// <summary>
    /// The fields that hold a value, in the order of the field tree, read again on each call: a parent that only
    /// groups fields (as <c>personne</c> groups <c>personne.nom</c>) is not one of them.
    /// </summary>
    /// <exception cref="PdfException">An object of the field tree cannot be read.</exception>
    public IReadOnlyList<PdfFormField> Fields
    {
        get
        {
            var fields = new List<PdfFormField>();
            if (AcroForm is { } acroForm && _document.Resolve(acroForm["Fields"]) is PdfArray roots)
            {
                var seen = new HashSet<int>();
                foreach (var root in roots)
                {
                    Walk(acroForm, root, null, [], seen, fields);
                }
            }

            return fields;
        }
    }

    /// <summary>The field of <paramref name="name"/>, its full name (parent names first, joined by dots).</summary>
    /// <param name="name">The full name.</param>
    /// <returns>The field; null when there is none of that name.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is null.</exception>
    public PdfFormField? Find(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return Fields.FirstOrDefault(field => field.Name == name);
    }

    /// <summary>
    /// Draws every field's widgets on their pages as their appearances show them now, removes the widgets from the
    /// pages, and removes the form from the catalog: the values become page content that can no longer be changed. A
    /// widget that is hidden, or has no appearance, is removed without being drawn. A text or choice field with a value
    /// gets its appearances made first, as <see cref="PdfFormField.SetValue"/> makes them, when one of its widgets has
    /// none; appearances already there are kept, even when the form asks readers to make them (<c>/NeedAppearances</c>).
    /// An appearance without resources takes the form's (<c>/DR</c>). The drawing goes on the pages as
    /// <see cref="PdfDocument.DrawOnPage"/> adds it, once every appearance has been worked out.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// An appearance to make needs a character that neither the form's font nor Helvetica shows: set that field's
    /// value with a font first.
    /// </exception>
    /// <exception cref="PdfException">An object of the form cannot be read.</exception>
    public void Flatten()
    {
        var fields = Fields;
        foreach (var field in fields)
        {
            // Values readers were to show by making appearances: made here, before anything is drawn.
            if (field.Widgets.Any(widget => _document.Resolve(widget) is PdfDictionary annotation && !annotation.ContainsKey("AP")))
            {
                field.DrawAppearances();
            }
        }

        var pageNumbers = _document.PageObjectNumbers();
        var pageOf = new Dictionary<int, int>(); // Widget object number -> page index.
        for (var index = 0; index < pageNumbers.Length; index++)
        {
            if (_document.Resolve(Page(pageNumbers[index])["Annots"]) is PdfArray annots)
            {
                foreach (var annot in annots.OfType<PdfReference>())
                {
                    pageOf.TryAdd(annot.Number, index);
                }
            }
        }

        // Every widget once (a widget listed twice is drawn once), its drawing worked out before any page changes.
        var removed = new HashSet<int>();
        var drawings = new List<(int Page, PdfReference Form, double[] Matrix)>();
        foreach (var widget in fields.SelectMany(field => field.Widgets))
        {
            if (removed.Add(widget.Number) && pageOf.TryGetValue(widget.Number, out var index) && Appearance(widget) is { } drawing)
            {
                drawings.Add((index, drawing.Form, drawing.Matrix));
            }
        }

        Draw(drawings);
        RemoveAnnotations(pageNumbers, removed);
        _document.Catalog.Remove("AcroForm");
    }

    /// <summary>
    /// Draws every annotation that is neither a link nor a form field's widget as <see cref="Flatten"/> draws widgets,
    /// then removes it from its page; see <see cref="PdfDocument.FlattenAnnotations"/>.
    /// </summary>
    /// <exception cref="PdfException">An object of a page cannot be read.</exception>
    internal void FlattenAnnotations()
    {
        var pageNumbers = _document.PageObjectNumbers();
        var removed = new HashSet<int>();
        var drawings = new List<(int Page, PdfReference Form, double[] Matrix)>();
        for (var index = 0; index < pageNumbers.Length; index++)
        {
            if (_document.Resolve(Page(pageNumbers[index])["Annots"]) is not PdfArray annots)
            {
                continue;
            }

            foreach (var annot in annots.OfType<PdfReference>())
            {
                if (_document.Resolve(annot) is PdfDictionary annotation
                    && annotation["Subtype"] is not PdfName { Value: "Link" or "Widget" }
                    && removed.Add(annot.Number) && Appearance(annot) is { } drawing)
                {
                    drawings.Add((index, drawing.Form, drawing.Matrix));
                }
            }
        }

        Draw(drawings);
        RemoveAnnotations(pageNumbers, removed);
    }

    private void Draw(List<(int Page, PdfReference Form, double[] Matrix)> drawings)
    {
        foreach (var page in drawings.GroupBy(drawing => drawing.Page))
        {
            using var canvas = _document.DrawOnPage(page.Key);
            foreach (var (_, form, m) in page)
            {
                canvas.DrawForm(form, m[0], m[1], m[2], m[3], m[4], m[5]);
            }
        }
    }

    /// <summary>
    /// Works out how to remove the annotations numbered in <paramref name="annotations"/> from their pages, and returns
    /// the removal, which changes nothing that could fail to be read. A widget among them takes its field out of the
    /// form, with the field's other widgets: its value would stay readable in the form.
    /// </summary>
    /// <exception cref="PdfException">An object of the form cannot be read.</exception>
    internal Action PrepareRemoval(HashSet<int> annotations)
    {
        if (annotations.Count == 0)
        {
            return () => { };
        }

        var removed = new HashSet<int>(annotations);
        var fields = Fields.Where(field => field.Widgets.Any(widget => annotations.Contains(widget.Number))).ToList();
        removed.UnionWith(fields.SelectMany(field => field.Widgets).Select(widget => widget.Number));
        var pageNumbers = _document.PageObjectNumbers();
        foreach (var number in pageNumbers)
        {
            _document.Resolve(Page(number)["Annots"]); // Read now: the removal only filters what is read.
        }

        return () =>
        {
            fields.ForEach(field => field.Detach());
            RemoveAnnotations(pageNumbers, removed);
        };
    }

    private void RemoveAnnotations(int[] pageNumbers, HashSet<int> removed)
    {
        foreach (var number in pageNumbers)
        {
            var page = Page(number);
            if (_document.Resolve(page["Annots"]) is PdfArray annots && annots.Any(annot => annot is PdfReference r && removed.Contains(r.Number)))
            {
                var kept = new PdfArray(annots.Where(annot => annot is not PdfReference r || !removed.Contains(r.Number)));
                if (kept.Count == 0)
                {
                    page.Remove("Annots");
                }
                else
                {
                    page["Annots"] = kept;
                }
            }
        }
    }

    /// <summary>The catalog's <c>/AcroForm</c>, as edited; null when there is none.</summary>
    internal PdfDictionary? AcroForm => _document.Resolve(_document.Catalog["AcroForm"]) as PdfDictionary;

    private PdfDictionary Page(int number) =>
        _document.GetObject(new PdfReference(number, 0)) as PdfDictionary
        ?? throw new InvalidOperationException("A page object was replaced by an object that is not a dictionary.");

    /// <summary>
    /// Adds the fields under <paramref name="node"/> to <paramref name="fields"/>. A node whose kids have names
    /// (<c>/T</c>) groups fields; any other is a field, its kids (or itself, when it has none) its widgets.
    /// </summary>
    private void Walk(PdfDictionary acroForm, PdfObject node, string? parentName, List<PdfDictionary> ancestors, HashSet<int> seen, List<PdfFormField> fields)
    {
        if (ancestors.Count >= MaxDepth || (node is PdfReference reference && !seen.Add(reference.Number))
            || _document.Resolve(node) is not PdfDictionary dictionary)
        {
            return; // A cycle, a tree deeper than any real form, or a broken entry.
        }

        var partial = dictionary["T"] is PdfString t ? t.Text : null;
        var name = partial is null ? parentName : parentName is null ? partial : parentName + "." + partial;
        var kids = _document.Resolve(dictionary["Kids"]) as PdfArray ?? [];
        var chain = new List<PdfDictionary>(ancestors.Count + 1) { dictionary };
        chain.AddRange(ancestors);
        if (kids.Any(kid => _document.Resolve(kid) is PdfDictionary k && k.ContainsKey("T")))
        {
            foreach (var kid in kids)
            {
                Walk(acroForm, kid, name, chain, seen, fields);
            }

            return;
        }

        IReadOnlyList<PdfReference> widgets = kids.Count == 0
            ? node is PdfReference self ? [self] : []
            : [.. kids.OfType<PdfReference>()];
        fields.Add(new PdfFormField(_document, acroForm, chain, name ?? string.Empty, widgets));
    }

    /// <summary>The form XObject a widget shows now and the matrix mapping it to its rectangle (12.5.5); null for none.</summary>
    private (PdfReference Form, double[] Matrix)? Appearance(PdfReference widget)
    {
        if (_document.Resolve(widget) is not PdfDictionary annotation
            || (annotation["F"] is PdfNumber flags && ((long)flags.Value & (2 | 32)) != 0)
            || _document.Resolve(annotation["AP"]) is not PdfDictionary appearances)
        {
            return null; // Hidden, not to be viewed, or nothing to draw.
        }

        var normal = appearances["N"];
        if (_document.Resolve(normal) is PdfDictionary states)
        {
            normal = annotation["AS"] is PdfName state ? states[state.Value] : null;
        }

        if (normal is not PdfReference form || _document.Resolve(form) is not PdfStream stream
            || FieldAppearance.Rectangle(_document, annotation) is not { } rect
            || FieldAppearance.Numbers(_document, stream.Dictionary["BBox"], 4) is not { } box)
        {
            return null;
        }

        var m = FieldAppearance.Numbers(_document, stream.Dictionary["Matrix"], 6) ?? [1, 0, 0, 1, 0, 0];
        (double X, double Y)[] corners = [(box[0], box[1]), (box[2], box[1]), (box[0], box[3]), (box[2], box[3])];
        var xs = corners.Select(c => (m[0] * c.X) + (m[2] * c.Y) + m[4]).ToArray();
        var ys = corners.Select(c => (m[1] * c.X) + (m[3] * c.Y) + m[5]).ToArray();

        var (left, bottom, width, height) = (xs.Min(), ys.Min(), xs.Max() - xs.Min(), ys.Max() - ys.Min());
        if (width <= 0 || height <= 0)
        {
            return null;
        }

        // The transformed box, scaled and moved onto the rectangle; the form's own /Matrix applies within Do.
        var (sx, sy) = (rect.Width / width, rect.Height / height);
        double[] matrix = [sx, 0, 0, sy, rect.Left - (left * sx), rect.Bottom - (bottom * sy)];
        if (!matrix.All(value => double.IsFinite(value) && Math.Abs(value) < 3.4e38))
        {
            return null;
        }

        if (!stream.Dictionary.ContainsKey("Resources") && AcroForm?["DR"] is { } resources)
        {
            // Readers lend such an appearance the form's resources; on the page it needs them as its own.
            stream.Dictionary["Resources"] = resources;
        }

        // Readers lend an appearance its type too; drawn with Do, readers that check /Subtype skip a form without it.
        stream.Dictionary["Type"] = new PdfName("XObject");
        stream.Dictionary["Subtype"] = new PdfName("Form");
        return (form, matrix);
    }
}
