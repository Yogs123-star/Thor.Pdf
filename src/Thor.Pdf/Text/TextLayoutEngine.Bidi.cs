// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

namespace Thor.Pdf.Text;

/// <summary>
/// Puts a line holding right-to-left script (Arabic, Hebrew) back in logical order. A PDF draws glyphs where they show,
/// so a line sorted along its baseline is in visual order: right-to-left words come out mirrored. The line's tokens
/// (glyphs and inserted spaces) get embedding levels as rule L2 of the Unicode bidirectional algorithm (UAX #9) needs
/// them, then every run at or above each level, from the highest down to 1, is reversed.
/// </summary>
// shortcut: letters, digits and neutrals only (no explicit embeddings, no bracket pairs, no mirrored glyphs); enough for
// browser and office output, upgrade to full UAX #9 if a mixed-direction file reads wrong.
internal static partial class TextLayoutEngine
{
    /// <summary>A token of a line in visual order: a glyph, or a space (<see cref="Glyph"/> is -1) the gaps make.</summary>
    private readonly record struct LineToken(int Glyph, int Direction);

    private const int Neutral = 0;
    private const int LeftToRight = 1;
    private const int RightToLeft = 2;
    private const int Number = 3;

    /// <summary>Reorders <paramref name="tokens"/>, in visual order, into logical order; a line without right-to-left text is left alone.</summary>
    private static void ToLogicalOrder(List<LineToken> tokens)
    {
        int rtl = 0, ltr = 0;
        foreach (var token in tokens)
        {
            rtl += token.Direction == RightToLeft ? 1 : 0;
            ltr += token.Direction == LeftToRight ? 1 : 0;
        }

        if (rtl == 0)
        {
            return;
        }

        var rightToLeftBase = rtl >= ltr;
        var baseLevel = rightToLeftBase ? 1 : 0;
        var levels = new int[tokens.Count];
        for (var i = 0; i < tokens.Count; i++)
        {
            levels[i] = tokens[i].Direction switch
            {
                RightToLeft => 1,
                LeftToRight => rightToLeftBase ? 2 : 0,

                // Numbers read left to right; in a left-to-right line, one next to right-to-left text belongs to it (W2, I1).
                Number => rightToLeftBase || Strong(tokens, i, -1) == RightToLeft || Strong(tokens, i, 1) == RightToLeft ? 2 : 0,
                _ => -1,
            };
        }

        // A neutral takes the lower level of the tokens around it (N1, N2), the line's at either end.
        for (var i = 0; i < tokens.Count; i++)
        {
            if (levels[i] < 0)
            {
                levels[i] = Math.Min(Around(levels, i, -1, baseLevel), Around(levels, i, 1, baseLevel));
            }
        }

        for (var level = levels.Max(); level >= 1; level--)
        {
            for (var start = 0; start < tokens.Count;)
            {
                if (levels[start] < level)
                {
                    start++;
                    continue;
                }

                var end = start;
                while (end < tokens.Count && levels[end] >= level)
                {
                    end++;
                }

                tokens.Reverse(start, end - start);
                Array.Reverse(levels, start, end - start);
                start = end;
            }
        }
    }

    private static int Around(int[] levels, int from, int step, int baseLevel)
    {
        for (var i = from + step; i >= 0 && i < levels.Length; i += step)
        {
            if (levels[i] >= 0)
            {
                return levels[i];
            }
        }

        return baseLevel;
    }

    /// <summary>The nearest letter's direction, numbers and neutrals skipped.</summary>
    private static int Strong(List<LineToken> tokens, int from, int step)
    {
        for (var i = from + step; i >= 0 && i < tokens.Count; i += step)
        {
            if (tokens[i].Direction is LeftToRight or RightToLeft)
            {
                return tokens[i].Direction;
            }
        }

        return Neutral;
    }

    /// <summary>The direction of a glyph's text: its first letter or digit.</summary>
    private static int DirectionOf(string text)
    {
        foreach (var c in text)
        {
            if (c is (>= '\u0590' and <= '\u08FF') or (>= '\uFB1D' and <= '\uFDFF') or (>= '\uFE70' and <= '\uFEFE'))
            {
                return RightToLeft;
            }

            if (char.IsDigit(c))
            {
                return Number;
            }

            if (char.IsLetter(c))
            {
                return LeftToRight;
            }
        }

        return Neutral;
    }
}
