// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Thor.Pdf.Geometry;

namespace Thor.Pdf.Search;

/// <summary>One occurrence of the query on a page, with the areas to highlight.</summary>
public sealed class PdfSearchHit
{
    internal PdfSearchHit(int pageNumber, string text, string context, int startIndex, IReadOnlyList<PdfRectangle> rectangles, IReadOnlyList<PdfQuad> quads)
    {
        PageNumber = pageNumber;
        Text = text;
        Context = context;
        StartIndex = startIndex;
        Rectangles = rectangles;
        Quads = quads;
    }

    /// <summary>The 1-based number of the page.</summary>
    public int PageNumber { get; }

    /// <summary>The matched text as it appears on the page, including any line break or hyphen it spans.</summary>
    public string Text { get; }

    /// <summary>The matched text with surrounding words, on one line, for result lists.</summary>
    public string Context { get; }

    /// <summary>Index of the first matched character in <see cref="Text.PdfPageText.Text"/>.</summary>
    public int StartIndex { get; }

    /// <summary>Length of the match in <see cref="Text.PdfPageText.Text"/>.</summary>
    public int Length => Text.Length;

    /// <summary>One axis-aligned rectangle per line covered by the match, in PDF user space.</summary>
    public IReadOnlyList<PdfRectangle> Rectangles { get; }

    /// <summary>One quadrilateral per line covered by the match. Unlike <see cref="Rectangles"/>, it follows rotated text.</summary>
    public IReadOnlyList<PdfQuad> Quads { get; }
}
