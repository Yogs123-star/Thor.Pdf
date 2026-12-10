// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Thor.Pdf.Model;

namespace Thor.Pdf.Document;

public sealed partial class PdfDocument
{
    /// <summary>Deepest name tree followed: deeper kids are ignored, which also stops a tree that loops.</summary>
    private const int MaxNameTreeDepth = 32;

    /// <summary>
    /// The files embedded in the document (the <c>/EmbeddedFiles</c> name tree, ISO 32000-1, 7.7.4 and 7.11.4), in the
    /// order of their names, those added by <see cref="AddAttachment"/> included. Read again on each call.
    /// </summary>
    /// <exception cref="ObjectDisposedException">The document was disposed.</exception>
    public IReadOnlyList<PdfAttachment> Attachments
    {
        get
        {
            ThrowIfDisposed();
            lock (_editsSync)
            {
                return [.. EmbeddedFileEntries().Select(entry => new PdfAttachment(this, entry.Name, entry.Specification))];
            }
        }
    }

    /// <summary>
    /// Embeds a file, listed under <paramref name="name"/> (an attachment of the same name is replaced), and associates
    /// it with the document (<c>/AF</c> of the catalog) with <paramref name="relationship"/>. In a
    /// <see cref="PdfConformance.PdfA3b"/> document this is the associated file PDF/A-3 asks for: a Factur-X invoice is
    /// <c>AddAttachment("factur-x.xml", xml, "text/xml", relationship: PdfAttachmentRelationship.Alternative)</c>, with
    /// the Factur-X XMP extension given to <see cref="SetXmpMetadata"/>.
    /// </summary>
    /// <param name="name">The file name shown by viewers.</param>
    /// <param name="data">The content.</param>
    /// <param name="mimeType">The MIME type, such as <c>text/xml</c>; null writes none, or <c>application/octet-stream</c> in a PDF/A-3 document, which needs one.</param>
    /// <param name="description">A description shown by viewers, or null.</param>
    /// <param name="relationship">How the file relates to the document.</param>
    /// <returns>The attachment.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> or <paramref name="data"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is empty.</exception>
    /// <exception cref="InvalidOperationException">The document is PDF/A-2b, whose embedded files must be PDF/A themselves.</exception>
    /// <exception cref="ObjectDisposedException">The document was disposed.</exception>
    public PdfAttachment AddAttachment(string name, byte[] data, string? mimeType = null, string? description = null,
        PdfAttachmentRelationship relationship = PdfAttachmentRelationship.Unspecified)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(data);
        ThrowIfDisposed();
        if (Conformance is PdfConformance.PdfA2b or PdfConformance.PdfA2u)
        {
            throw new InvalidOperationException("A PDF/A-2 document may only embed PDF/A files: create the document with PdfConformance.PdfA3b or PdfA3u to attach other files.");
        }

        lock (_editsSync)
        {
            var specification = AttachmentSpecification(name, data, mimeType ?? (IsPdfA3 ? "application/octet-stream" : null), description, relationship);
            var reference = AddObject(specification);
            var entries = EmbeddedFileEntries();
            var replaced = entries.Where(entry => entry.Name == name).Select(entry => entry.Specification).ToHashSet();
            entries.RemoveAll(entry => entry.Name == name);
            entries.Add((name, reference, specification));
            entries.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
            WriteEmbeddedFiles(entries);
            WriteAssociatedFiles(reference, replaced);
            return new PdfAttachment(this, name, specification);
        }
    }

    private PdfDictionary AttachmentSpecification(string name, byte[] data, string? mimeType, string? description, PdfAttachmentRelationship relationship)
    {
        var file = new PdfStream();
        file.Dictionary["Type"] = new PdfName("EmbeddedFile");
        if (mimeType is not null)
        {
            file.Dictionary["Subtype"] = new PdfName(mimeType);
        }

        file.Dictionary["Params"] = new PdfDictionary
        {
            ["Size"] = new PdfNumber(data.Length),
            ["ModDate"] = new PdfString(PdfDate.Format(DateTimeOffset.Now)),
        };
        file.SetData(data);
        var fileReference = AddObject(file);
        var specification = new PdfDictionary
        {
            ["Type"] = new PdfName("Filespec"),
            ["F"] = new PdfString(name),
            ["UF"] = new PdfString(name),
            ["EF"] = new PdfDictionary { ["F"] = fileReference, ["UF"] = fileReference },
            ["AFRelationship"] = new PdfName(relationship.ToString()),
        };
        if (description is not null)
        {
            specification["Desc"] = new PdfString(description);
        }

        return specification;
    }

    /// <summary>The entries of the <c>/EmbeddedFiles</c> name tree, kids flattened, in tree order. Under the edit lock.</summary>
    private List<(string Name, PdfObject Value, PdfDictionary Specification)> EmbeddedFileEntries()
    {
        var entries = new List<(string Name, PdfObject Value)>();
        if (Resolve(Catalog["Names"]) is PdfDictionary names)
        {
            CollectNames(Resolve(names["EmbeddedFiles"]), entries, 0);
        }

        return [.. entries.Where(e => Resolve(e.Value) is PdfDictionary).Select(e => (e.Name, e.Value, (PdfDictionary)Resolve(e.Value)))];
    }

    /// <summary>The pairs of a name tree, kids flattened, in tree order. Under the edit lock.</summary>
    private void CollectNames(PdfObject node, List<(string Name, PdfObject Value)> entries, int depth)
    {
        if (node is not PdfDictionary dictionary || depth > MaxNameTreeDepth)
        {
            return;
        }

        if (Resolve(dictionary["Names"]) is PdfArray pairs)
        {
            for (int i = 0; i + 1 < pairs.Count; i += 2)
            {
                if (Resolve(pairs[i]) is PdfString key)
                {
                    entries.Add((key.Text, pairs[i + 1]));
                }
            }
        }

        if (Resolve(dictionary["Kids"]) is PdfArray kids)
        {
            foreach (var kid in kids)
            {
                CollectNames(Resolve(kid), entries, depth + 1);
            }
        }
    }

    /// <summary>
    /// Writes the tree as one leaf, sorted, in a new <c>/Names</c> dictionary that keeps the catalog's other name trees.
    /// shortcut: a single leaf; split it into kids if documents with thousands of attachments turn up.
    /// </summary>
    private void WriteEmbeddedFiles(List<(string Name, PdfObject Value, PdfDictionary Specification)> entries)
    {
        var names = new PdfDictionary();
        if (Resolve(Catalog["Names"]) is PdfDictionary old)
        {
            foreach (var (key, value) in old)
            {
                names[key] = value;
            }
        }

        var pairs = new PdfArray();
        foreach (var (name, value, _) in entries)
        {
            pairs.Add(new PdfString(name));
            pairs.Add(value);
        }

        names["EmbeddedFiles"] = new PdfDictionary { ["Names"] = pairs };
        Catalog["Names"] = names;
    }

    /// <summary>Adds <paramref name="reference"/> to the catalog's <c>/AF</c>, without the specifications it replaces.</summary>
    private void WriteAssociatedFiles(PdfReference reference, HashSet<PdfDictionary> replaced)
    {
        var associated = new PdfArray();
        if (Resolve(Catalog["AF"]) is PdfArray old)
        {
            foreach (var item in old)
            {
                if (Resolve(item) is not PdfDictionary specification || !replaced.Contains(specification))
                {
                    associated.Add(item);
                }
            }
        }

        associated.Add(reference);
        Catalog["AF"] = associated;
    }
}
