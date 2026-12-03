// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Thor.Pdf.Objects;
using Thor.Pdf.Parsing;

namespace Thor.Pdf.Document;

/// <summary>
/// A leaf of the page tree with its inherited attributes resolved (ISO 32000-1, 7.7.3). <c>Number</c> is the page
/// object's number, 0 for a page written directly in its parent's /Kids.
/// </summary>
internal sealed record PageNode(PdfDictionary Page, PdfDictionary Resources, PdfArray? MediaBox, PdfArray? CropBox, int Rotate, int Number = 0);

/// <summary>The inheritable attributes gathered on the way down the page tree.</summary>
internal readonly record struct InheritedAttributes(PdfDictionary? Resources, PdfArray? MediaBox, PdfArray? CropBox, int Rotate)
{
    public InheritedAttributes Apply(PdfDictionary node, IPdfObjectResolver resolver) => new(
        node.GetDictionary("Resources", resolver) ?? Resources,
        node.GetArray("MediaBox", resolver) ?? MediaBox,
        node.GetArray("CropBox", resolver) ?? CropBox,
        node.GetNumber("Rotate", resolver) is { } value ? (int)value : Rotate);

    public PageNode ToPage(PdfDictionary page, PdfObject reference) =>
        new(page, Resources ?? PdfDictionary.Empty, MediaBox, CropBox, Rotate, reference is PdfReference r ? r.Id.Number : 0);
}

/// <summary>Walks the page tree depth-first, carrying inheritable attributes and guarding against cycles.</summary>
internal static class PageTree
{
    public const int MaxPages = 1_000_000;

    private static readonly PdfArray NoKids = new([]);

    /// <summary>The root of the page tree, as written in the catalog.</summary>
    public static PdfObject Root(PdfFileReader reader)
    {
        var catalog = reader.Resolve(reader.Trailer.Get("Root")) as PdfDictionary
            ?? throw new PdfParseException("The document has no catalog.");
        return catalog.Get("Pages") ?? throw new PdfParseException("The catalog has no page tree.");
    }

    /// <summary>The kids of an intermediate node, empty when it has none; null when the node is a page.</summary>
    public static PdfArray? KidsOf(PdfDictionary node, IPdfObjectResolver resolver)
    {
        var kids = node.GetArray("Kids", resolver);
        var type = node.GetName("Type", resolver);
        // An intermediate node, even an empty one, is never a page. Untyped nodes with /Kids are nodes too.
        return type == "Pages" || (kids is not null && type != "Page") ? kids ?? NoKids : null;
    }

    public static List<PageNode> Collect(PdfFileReader reader) => Collect(reader, Root(reader));

    public static List<PageNode> Collect(PdfFileReader reader, PdfObject root)
    {
        var pages = new List<PageNode>();
        var visited = new HashSet<int>();
        var stack = new Stack<(PdfObject Node, InheritedAttributes Inherited)>();
        stack.Push((root, default));
        while (stack.Count > 0)
        {
            var (nodeObject, inherited) = stack.Pop();
            if (nodeObject is PdfReference reference && !visited.Add(reference.Id.Number))
            {
                continue;
            }

            if (reader.Resolve(nodeObject) is not PdfDictionary node)
            {
                continue;
            }

            inherited = inherited.Apply(node, reader);
            if (KidsOf(node, reader) is { } kids)
            {
                for (var i = kids.Count - 1; i >= 0; i--)
                {
                    stack.Push((kids[i], inherited));
                }

                continue;
            }

            pages.Add(inherited.ToPage(node, nodeObject));
            if (pages.Count > MaxPages)
            {
                throw new PdfLimitExceededException("The document has more pages than Thor.Pdf accepts.");
            }
        }

        return pages;
    }
}
