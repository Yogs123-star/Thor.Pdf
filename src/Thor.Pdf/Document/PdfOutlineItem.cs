// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Thor.Pdf.Geometry;
using Thor.Pdf.Model;

namespace Thor.Pdf.Document;

/// <summary>A bookmark of <see cref="PdfDocument.Outline"/> (ISO 32000-1, 12.3.3), with its kids.</summary>
public sealed class PdfOutlineItem
{
    internal PdfOutlineItem(PdfReference? reference, string title, int? pageIndex, string? uri, IReadOnlyList<PdfOutlineItem> children)
    {
        Reference = reference;
        Title = title;
        PageIndex = pageIndex;
        Uri = uri;
        Children = children;
    }

    /// <summary>The text shown.</summary>
    public string Title { get; }

    /// <summary>The page it goes to, from 0; null when it goes to no page of this document.</summary>
    public int? PageIndex { get; }

    /// <summary>The web address it opens (a <c>URI</c> action), or null.</summary>
    public string? Uri { get; }

    /// <summary>The bookmarks under it, in order.</summary>
    public IReadOnlyList<PdfOutlineItem> Children { get; }

    /// <summary>Its object, to add kids under it; null for an item held directly, which cannot take any.</summary>
    internal PdfReference? Reference { get; }
}

/// <summary>A link annotation of a page (ISO 32000-1, 12.5.6.5), listed by <see cref="PdfPage.Links"/>.</summary>
public sealed class PdfLink
{
    internal PdfLink(PdfRectangle rectangle, string? uri, int? pageIndex)
    {
        Rectangle = rectangle;
        Uri = uri;
        PageIndex = pageIndex;
    }

    /// <summary>The area that is clicked, in user space.</summary>
    public PdfRectangle Rectangle { get; }

    /// <summary>The web address it opens (a <c>URI</c> action), or null.</summary>
    public string? Uri { get; }

    /// <summary>The page of this document it goes to, from 0, or null.</summary>
    public int? PageIndex { get; }
}
