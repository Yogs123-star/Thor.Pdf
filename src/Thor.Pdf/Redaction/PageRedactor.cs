// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Text;
using Thor.Pdf.Document;
using Thor.Pdf.Drawing;
using Thor.Pdf.Geometry;
using Thor.Pdf.Model;
using Thor.Pdf.Text;
using Thor.Pdf.Writing;
using Cos = Thor.Pdf.Objects;

namespace Thor.Pdf.Redaction;

/// <summary>
/// Redacts one page: its content rewritten without what lies under the areas, the annotations over them removed (with
/// the form fields of removed widgets), its thumbnail dropped, and the areas painted over. Everything is worked out
/// before the page changes. Callers hold the document's edit lock.
/// </summary>
internal static class PageRedactor
{
    public static void Redact(PdfDocument document, int pageNumber, IReadOnlyList<PdfRectangle> areas, PdfColor? fill)
    {
        var page = document.GetObject(new PdfReference(pageNumber, 0)) as PdfDictionary
            ?? throw new InvalidOperationException("The page object was replaced by an object that is not a dictionary.");
        var context = new RedactionContext(document, areas);
        var resources = document.Resolve(page["Resources"]) as PdfDictionary ?? new PdfDictionary();
        var redactor = new ContentRedactor(context, resources, RedactionState.Initial, depth: 0);
        var content = redactor.Run(ReadContent(document, page));

        var drawing = new StringBuilder();
        if (fill is { } color)
        {
            drawing.Append("q ").Append(ColorOperator(color));
            foreach (var area in areas)
            {
                drawing.Append(Format(area.Left)).Append(' ').Append(Format(area.Bottom)).Append(' ')
                    .Append(Format(area.Width)).Append(' ').Append(Format(area.Height)).Append(" re ");
            }

            drawing.Append("f Q\n");
        }

        var stream = new PdfStream();
        stream.SetData([.. "q\n"u8, .. content, .. "Q\n"u8, .. Encoding.ASCII.GetBytes(drawing.ToString())], document.CompressionLevel);
        var (annotations, keptDirect) = AnnotationsOver(document, page, context);
        var removeAnnotations = new Forms.PdfForm(document).PrepareRemoval(annotations);
        var editedResources = redactor.Resources.Result(redactor.Uses);

        // Nothing changed so far but objects nothing refers to yet: the page changes from here.
        page["Contents"] = document.AddObject(stream);
        if (keptDirect is not null)
        {
            page["Annots"] = keptDirect;
        }

        if (editedResources is not null)
        {
            page["Resources"] = editedResources;
            ForgetReplaced(document, pageNumber, redactor.Resources.ReplacedObjects);
        }

        page.Remove("Thumb"); // A picture of the page as it was.
        removeAnnotations();
    }

    /// <summary>The page content, its streams joined; a stream that cannot be decoded stops the redaction, as nothing in it could be found.</summary>
    private static byte[] ReadContent(PdfDocument document, PdfDictionary page)
    {
        var parts = document.Resolve(page["Contents"]) switch
        {
            PdfStream single => [single],
            PdfArray array => array.Select(document.Resolve).OfType<PdfStream>().ToList(),
            _ => [],
        };
        var content = new MemoryStream();
        foreach (var part in parts)
        {
            content.Write(part.GetData());
            content.WriteByte((byte)'\n');
        }

        return content.ToArray();
    }

    /// <summary>
    /// The object numbers of the annotations whose rectangle overlaps an area (12.5.2), and of those that refer to one
    /// of them (a pop-up by /Parent, a reply by /IRT), which would keep it saved; and the page's annotation array
    /// without the direct annotations over an area, null when there are none.
    /// </summary>
    private static (HashSet<int> Numbers, PdfArray? KeptDirect) AnnotationsOver(PdfDocument document, PdfDictionary page, RedactionContext context)
    {
        var over = new HashSet<int>();
        if (document.Resolve(page["Annots"]) is not PdfArray annotations)
        {
            return (over, null);
        }

        var keptDirect = new PdfArray();
        var directOver = false;
        foreach (var entry in annotations)
        {
            var hit = document.Resolve(entry) is PdfDictionary annotation
                && document.Resolve(annotation["Rect"]) is PdfArray { Count: 4 } rectangle
                && rectangle.Select(document.Resolve).OfType<PdfNumber>().Select(number => number.Value).ToArray() is { Length: 4 } r
                && context.Hits(new PdfRectangle(Math.Min(r[0], r[2]), Math.Min(r[1], r[3]), Math.Max(r[0], r[2]), Math.Max(r[1], r[3])));
            if (hit && entry is PdfReference reference)
            {
                over.Add(reference.Number);
            }

            directOver |= hit && entry is not PdfReference;
            if (!hit || entry is PdfReference)
            {
                keptDirect.Add(entry);
            }
        }

        for (var added = true; added;)
        {
            added = false;
            foreach (var entry in annotations.OfType<PdfReference>().Where(entry => !over.Contains(entry.Number)))
            {
                if (document.Resolve(entry) is PdfDictionary annotation
                    && ((annotation["Parent"] is PdfReference parent && over.Contains(parent.Number)) || (annotation["IRT"] is PdfReference irt && over.Contains(irt.Number))))
                {
                    added = over.Add(entry.Number);
                }
            }
        }

        return (over, directOver ? keptDirect : null);
    }

    /// <summary>
    /// Removes the XObjects replaced on the page from the resources of the other pages that list them without drawing
    /// them: resources shared between pages often list every image of the document, and would keep the original saved.
    /// </summary>
    private static void ForgetReplaced(PdfDocument document, int pageNumber, HashSet<int> replaced)
    {
        foreach (var number in document.PageObjectNumbers())
        {
            if (number == pageNumber || document.GetObject(new PdfReference(number, 0)) is not PdfDictionary other
                || document.Resolve(other["Resources"]) is not PdfDictionary resources
                || document.Resolve(resources["XObject"]) is not PdfDictionary xObjects)
            {
                continue;
            }

            var listed = xObjects.Where(entry => entry.Value is PdfReference r && replaced.Contains(r.Number)).Select(entry => entry.Key).ToList();
            if (listed.Count == 0)
            {
                continue;
            }

            var drawn = DrawnNames(document, other);
            if (drawn is null)
            {
                continue; // Content that cannot be read: what it draws is unknown, so all stays.
            }

            var keptXObjects = new PdfDictionary();
            foreach (var (key, value) in xObjects)
            {
                if (!listed.Contains(key) || drawn.Contains(key))
                {
                    keptXObjects[key] = value;
                }
            }

            var keptResources = new PdfDictionary();
            foreach (var (key, value) in resources)
            {
                keptResources[key] = value;
            }

            keptResources["XObject"] = keptXObjects;
            other["Resources"] = keptResources;
        }
    }

    /// <summary>
    /// The XObject names the page content draws; null when its content cannot be read, or when a form without
    /// resources of its own may draw more of the page's.
    /// </summary>
    private static HashSet<string>? DrawnNames(PdfDocument document, PdfDictionary page)
    {
        var resources = document.Resolve(page["Resources"]) as PdfDictionary;
        if (document.Resolve(resources?["XObject"]) is PdfDictionary xObjects
            && xObjects.Any(entry => document.Resolve(entry.Value) is PdfStream form
                && (document.Resolve(form.Dictionary["Subtype"]) as PdfName)?.Value == "Form" && !form.Dictionary.ContainsKey("Resources")))
        {
            return null;
        }

        try
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            var reader = new ContentStreamReader(ReadContent(document, page));
            while (reader.Read())
            {
                if (reader.Operator == "Do" && reader.Operands.Length > 0 && reader.Operands[0].Object is Cos.PdfName name)
                {
                    names.Add(name.Value);
                }
            }

            return names;
        }
        catch (PdfException ex) when (ex is not PdfLimitExceededException)
        {
            return null;
        }
    }

    private static string ColorOperator(PdfColor color)
    {
        var components = string.Join(' ', color.Components.Select(Format));
        return components + color.Space switch
        {
            PdfColorSpace.Gray => " g ",
            PdfColorSpace.Rgb => " rg ",
            _ => " k ",
        };
    }

    private static string Format(double value) => PdfObjectWriter.FormatNumber(new Cos.PdfNumber(value == 0 ? 0 : value, isInteger: true));
}
