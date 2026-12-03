// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using System.Text;

namespace Thor.Pdf.Drawing;

/// <summary>Breaks text into lines that fit a width, for <see cref="PdfDrawingFont.BreakLines"/> and paragraphs.</summary>
internal static class TextLayout
{
    /// <summary>Lets a line that fits up to rounding fit.</summary>
    private const double Tolerance = 1e-9;

    private static readonly string[] LineBreaks = ["\r\n", "\r", "\n"];

    public static IReadOnlyList<string> BreakLines(PdfDrawingFont font, string text, double size, double width) =>
        [.. Break(font, text, size, width).Select(line => line.Text)];

    /// <summary>The lines, each with whether it ends a paragraph of the text (the last line before a line break, or of the text).</summary>
    public static List<(string Text, bool EndsParagraph)> Break(PdfDrawingFont font, string text, double size, double width)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!double.IsFinite(size) || size <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(size), size, "The size must be finite and positive.");
        }

        if (!double.IsFinite(width) || width <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), width, "The width must be finite and positive.");
        }

        var lines = new List<(string, bool)>();
        double? spaceWidth = null; // Measured once, and only when two words share a line: a font may have no space.
        var line = new StringBuilder(); // Words joined in place: concatenating them would copy the line once per word.
        foreach (var paragraph in text.Split(LineBreaks, StringSplitOptions.None))
        {
            var started = false;
            var lineWidth = 0.0;
            foreach (var word in paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var wordWidth = font.MeasureText(word, size);
                if (started)
                {
                    spaceWidth ??= font.MeasureText(" ", size);
                    var joined = lineWidth + spaceWidth.Value + wordWidth;
                    if (joined <= width + Tolerance)
                    {
                        line.Append(' ').Append(word);
                        lineWidth = joined;
                        continue;
                    }

                    lines.Add((line.ToString(), false));
                }

                (var first, lineWidth) = wordWidth <= width + Tolerance ? (word, wordWidth) : SplitWord(font, word, size, width, lines);
                line.Clear().Append(first);
                started = true;
            }

            lines.Add((started ? line.ToString() : string.Empty, true));
            line.Clear();
        }

        return lines;
    }

    /// <summary>
    /// Adds the pieces of a word wider than the width as lines, each as many characters as fit (at least one), and
    /// returns the last piece, which starts the next line.
    /// </summary>
    private static (string, double) SplitWord(PdfDrawingFont font, string word, double size, double width, List<(string, bool)> lines)
    {
        var piece = string.Empty;
        var pieceWidth = 0.0;
        var elements = StringInfo.GetTextElementEnumerator(word);
        while (elements.MoveNext())
        {
            var element = elements.GetTextElement();
            // Widths add up, as no kerning is applied: measuring the growing piece again would be quadratic.
            var elementWidth = font.MeasureText(element, size);
            var longer = pieceWidth + elementWidth;
            if (piece.Length > 0 && longer > width + Tolerance)
            {
                lines.Add((piece, false));
                (piece, pieceWidth) = (element, elementWidth);
            }
            else
            {
                (piece, pieceWidth) = (piece + element, longer);
            }
        }

        return (piece, pieceWidth);
    }
}
