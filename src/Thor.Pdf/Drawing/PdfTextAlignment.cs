// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

namespace Thor.Pdf.Drawing;

/// <summary>How the lines of a paragraph sit between its left and right edges.</summary>
public enum PdfTextAlignment
{
    /// <summary>Lines start at the left edge.</summary>
    Left,

    /// <summary>Lines are centred.</summary>
    Center,

    /// <summary>Lines end at the right edge.</summary>
    Right,

    /// <summary>
    /// Lines fill the width, the space between words widened; the last line of each paragraph, and a line of one word,
    /// start at the left edge.
    /// </summary>
    Justify,
}
