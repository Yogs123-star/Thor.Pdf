// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

namespace Thor.Pdf.Drawing;

/// <summary>
/// A piece of a paragraph drawn in one font, size and colour, for
/// <see cref="PdfCanvas.DrawParagraph(IReadOnlyList{PdfTextRun}, double, double, double, PdfTextAlignment, double)"/>.
/// Runs follow each other without a space: a word may start in one run and end in the next.
/// </summary>
/// <param name="Text">
/// The text: line breaks start new paragraphs and runs of spaces are one; every other character must be one the font shows.
/// </param>
/// <param name="Font">The font.</param>
/// <param name="Size">The font size, in user space units.</param>
public sealed record PdfTextRun(string Text, PdfDrawingFont Font, double Size)
{
    /// <summary>The colour of the text and its lines; null for the canvas's fill colour.</summary>
    public PdfColor? Color { get; init; }

    /// <summary>Whether a line is drawn under the text.</summary>
    public bool Underline { get; init; }

    /// <summary>Whether a line is drawn through the text.</summary>
    public bool Strikethrough { get; init; }

    /// <summary>
    /// The space added after each character, in user space units (the <c>Tc</c> operator, CSS <c>letter-spacing</c>);
    /// negative to tighten. 0 by default.
    /// </summary>
    public double LetterSpacing { get; init; }
}
