// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using System.Text;

namespace Thor.Pdf.Drawing;

/// <summary>
/// Arabic shaping with the presentation forms of Unicode (Arabic Presentation Forms-A and B) and right-to-left
/// ordering, for fonts drawn without <c>GSUB</c>: each letter takes its isolated, initial, medial or final form as its
/// neighbours join it (Unicode, 9.2, Arabic joining), lam followed by alef becomes their ligature, and text with
/// right-to-left letters is put in visual order (a simplified Unicode bidirectional algorithm: right-to-left and
/// left-to-right runs, digits and Latin words keeping their order). A form the font lacks leaves the letter as it is.
/// </summary>
// shortcut: no GSUB: letters outside the presentation forms (most Urdu and Pashto extensions), marks placed by GPOS and
// discretionary ligatures are drawn in their basic form; bidi embedding controls and mirroring are not read.
internal static class ArabicText
{
    private enum Joining
    {
        None,
        Right,
        Dual,
        Causing,
        Transparent,
    }

    /// <summary>For each letter: its joining type and its isolated, final, initial and medial forms (0 when none).</summary>
    private static readonly Dictionary<char, (Joining Type, char[] Forms)> Letters = BuildLetters();

    public static bool NeedsWork(string text)
    {
        foreach (var c in text)
        {
            if (IsRightToLeft(c))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Shaped and in visual order; <paramref name="covers"/> says whether the font has a code point.</summary>
    public static string Prepare(string text, Func<int, bool> covers) =>
        NeedsWork(text) ? Reorder(Shape(text, covers)) : text;

    public static string Shape(string text, Func<int, bool> covers)
    {
        var output = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (!Letters.TryGetValue(c, out var letter) || letter.Type is Joining.Transparent or Joining.Causing)
            {
                output.Append(c);
                continue;
            }

            var joinsBefore = letter.Type is Joining.Right or Joining.Dual && JoinsToward(text, i, -1);
            if (c == 'ل' && NextLetter(text, i) is { } next && text[next] is 'آ' or 'أ' or 'إ' or 'ا')
            {
                // Lam alef: one ligature, final when the lam joins what comes before.
                var ligature = text[next] switch
                {
                    'آ' => 'ﻵ',
                    'أ' => 'ﻷ',
                    'إ' => 'ﻹ',
                    _ => 'ﻻ',
                };
                ligature = (char)(ligature + (joinsBefore ? 1 : 0));
                if (covers(ligature))
                {
                    output.Append(ligature);
                    output.Append(text, i + 1, next - i - 1); // Marks between them stay.
                    i = next;
                    continue;
                }
            }

            var joinsAfter = letter.Type is Joining.Dual && JoinsToward(text, i, +1);
            var form = (joinsBefore, joinsAfter) switch
            {
                (true, true) => letter.Forms[3],
                (false, true) => letter.Forms[2],
                (true, false) => letter.Forms[1],
                _ => letter.Forms[0],
            };
            output.Append(form != 0 && covers(form) ? form : c);
        }

        return output.ToString();
    }

    /// <summary>Whether the letter at <paramref name="i"/> joins its neighbour on the side <paramref name="step"/> goes to (marks skipped).</summary>
    private static bool JoinsToward(string text, int i, int step)
    {
        for (var j = i + step; j >= 0 && j < text.Length; j += step)
        {
            if (!Letters.TryGetValue(text[j], out var neighbour))
            {
                return false;
            }

            if (neighbour.Type == Joining.Transparent)
            {
                continue;
            }

            // Before: the neighbour must join toward what follows it (dual or causing); after: toward what precedes it.
            return step < 0 ? neighbour.Type is Joining.Dual or Joining.Causing : neighbour.Type is Joining.Dual or Joining.Right or Joining.Causing;
        }

        return false;
    }

    private static int? NextLetter(string text, int i)
    {
        for (var j = i + 1; j < text.Length; j++)
        {
            if (!Letters.TryGetValue(text[j], out var letter) || letter.Type != Joining.Transparent)
            {
                return j;
            }
        }

        return null;
    }

    private static bool IsRightToLeft(char c) => c is (>= '֐' and <= 'ࣿ') or (>= 'יִ' and <= '﷿') or (>= 'ﹰ' and <= '﻿');

    private static bool IsLeftToRight(char c) => char.IsLetter(c) && !IsRightToLeft(c);

    /// <summary>
    /// Visual order: the paragraph's direction is that of its first strong letter; runs of the other direction keep their
    /// order inside; right-to-left runs are reversed by text elements, so that marks stay on their letter.
    /// </summary>
    public static string Reorder(string text)
    {
        // Each character: +1 right to left, -1 left to right, 0 neutral (spaces, punctuation), digits left to right.
        var levels = new int[text.Length];
        for (var i = 0; i < text.Length; i++)
        {
            levels[i] = IsRightToLeft(text[i]) ? 1 : IsLeftToRight(text[i]) || char.IsDigit(text[i]) ? -1 : 0;
        }

        var paragraph = levels.FirstOrDefault(l => l != 0) is var first && first != 0 ? first : 1;

        // Neutrals take the direction of the text around them when both sides agree, else the paragraph's.
        for (var i = 0; i < text.Length; i++)
        {
            if (levels[i] != 0)
            {
                continue;
            }

            var before = Enumerable.Range(0, i).Reverse().Select(j => levels[j]).FirstOrDefault(l => l != 0);
            var after = Enumerable.Range(i + 1, text.Length - i - 1).Select(j => levels[j]).FirstOrDefault(l => l != 0);
            levels[i] = before == after && before != 0 ? before : paragraph;
        }

        // Runs in logical order, each reversed when right to left; the run order reversed in a right-to-left paragraph.
        var runs = new List<string>();
        for (var i = 0; i < text.Length;)
        {
            var j = i;
            while (j < text.Length && levels[j] == levels[i])
            {
                j++;
            }

            var run = text[i..j];
            runs.Add(levels[i] > 0 ? ReverseElements(run) : run);
            i = j;
        }

        if (paragraph > 0)
        {
            runs.Reverse();
        }

        return string.Concat(runs);
    }

    private static string ReverseElements(string text)
    {
        var elements = new List<string>();
        var enumerator = StringInfo.GetTextElementEnumerator(text);
        while (enumerator.MoveNext())
        {
            elements.Add(enumerator.GetTextElement());
        }

        elements.Reverse();
        return string.Concat(elements);
    }

    private static Dictionary<char, (Joining, char[])> BuildLetters()
    {
        var letters = new Dictionary<char, (Joining, char[])>();
        void Add(char c, Joining type, int isolated)
        {
            var count = type == Joining.Dual ? 4 : type == Joining.Right ? 2 : 1;
            var forms = new char[4];
            for (var f = 0; f < count; f++)
            {
                forms[f] = (char)(isolated + f);
            }

            letters[c] = (type, forms);
        }

        // Presentation Forms-B, U+FE80 on: each letter's forms in the order isolated, final, initial, medial.
        Add('ء', Joining.None, 0xFE80);
        var next = 0xFE81;
        foreach (var (c, type) in new (char, Joining)[]
        {
            ('آ', Joining.Right), ('أ', Joining.Right), ('ؤ', Joining.Right), ('إ', Joining.Right),
            ('ئ', Joining.Dual), ('ا', Joining.Right), ('ب', Joining.Dual), ('ة', Joining.Right),
            ('ت', Joining.Dual), ('ث', Joining.Dual), ('ج', Joining.Dual), ('ح', Joining.Dual),
            ('خ', Joining.Dual), ('د', Joining.Right), ('ذ', Joining.Right), ('ر', Joining.Right),
            ('ز', Joining.Right), ('س', Joining.Dual), ('ش', Joining.Dual), ('ص', Joining.Dual),
            ('ض', Joining.Dual), ('ط', Joining.Dual), ('ظ', Joining.Dual), ('ع', Joining.Dual),
            ('غ', Joining.Dual), ('ف', Joining.Dual), ('ق', Joining.Dual), ('ك', Joining.Dual),
            ('ل', Joining.Dual), ('م', Joining.Dual), ('ن', Joining.Dual), ('ه', Joining.Dual),
            ('و', Joining.Right), ('ى', Joining.Right), ('ي', Joining.Dual),
        })
        {
            Add(c, type, next);
            next += type == Joining.Dual ? 4 : 2;
        }

        // Persian letters, Presentation Forms-A.
        Add('پ', Joining.Dual, 0xFB56);
        Add('چ', Joining.Dual, 0xFB7A);
        Add('ژ', Joining.Right, 0xFB8A);
        Add('ک', Joining.Dual, 0xFB8E);
        Add('گ', Joining.Dual, 0xFB92);
        Add('ی', Joining.Dual, 0xFBFC);
        letters['ـ'] = (Joining.Causing, new char[4]);
        letters['‍'] = (Joining.Causing, new char[4]);
        foreach (var mark in Enumerable.Range(0x064B, 0x0660 - 0x064B).Append(0x0670))
        {
            letters[(char)mark] = (Joining.Transparent, new char[4]);
        }

        return letters;
    }
}
