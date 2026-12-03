// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using System.Text;
using Thor.Pdf.Search;
using Thor.Pdf.Tests.Text;

namespace Thor.Pdf.Tests.Search;

/// <summary>
/// The normalizer gives exactly what the implementation before OPT-10 gave, copied below as <see cref="Reference"/>:
/// the same text and the same source index for every character, for each of the 16 combinations of settings.
/// </summary>
public sealed class SearchNormalizerTests
{
    public static TheoryData<int> Settings => [.. Enumerable.Range(0, 16)];

    [Theory]
    [MemberData(nameof(Settings))]
    public void Normalize_GivesWhatTheFirstImplementationGave(int settings)
    {
        var (normalizer, reference) = Create(settings);
        foreach (var text in Samples())
        {
            AssertSame(reference.Normalize(text), normalizer.Normalize(text), text);
        }
    }

    [Fact]
    public async Task Normalize_FromManyThreadsAtOnce_GivesTheSameText()
    {
        var text = string.Concat(Samples());
        var tasks = Enumerable.Range(0, 32).Select(settings => Task.Run(() =>
        {
            var (normalizer, reference) = Create(settings % 16);
            AssertSame(reference.Normalize(text), normalizer.Normalize(text), "every sample");
        }));

        await Task.WhenAll(tasks);
    }

    private static (SearchNormalizer Normalizer, Reference Reference) Create(int settings)
    {
        var (foldCase, removeDiacritics, joinHyphens, lineBreaksAsSpaces) = ((settings & 1) != 0, (settings & 2) != 0, (settings & 4) != 0, (settings & 8) != 0);
        return (new SearchNormalizer(foldCase, removeDiacritics, joinHyphens, lineBreaksAsSpaces), new Reference(foldCase, removeDiacritics, joinHyphens, lineBreaksAsSpaces));
    }

    private static void AssertSame(NormalizedText expected, NormalizedText actual, string source)
    {
        Assert.True(expected.Text == actual.Text, $"Text differs for {ReadingOrderSnapshotTests.Quote(source[..Math.Min(source.Length, 80)])}: {ReadingOrderSnapshotTests.Quote(expected.Text[..Math.Min(expected.Text.Length, 80)])} against {ReadingOrderSnapshotTests.Quote(actual.Text[..Math.Min(actual.Text.Length, 80)])}");
        Assert.Equal(expected.SourceIndex, actual.SourceIndex);
    }

    /// <summary>The text of every snapshot document, then characters that fold in unusual ways, each alone and among others.</summary>
    private static IEnumerable<string> Samples()
    {
        foreach (var name in ReadingOrderDocuments.All.Keys.Concat(["latex-fr", "edge-invoice"]))
        {
            using var document = ReadingOrderSnapshotTests.Open(name);
            foreach (var page in document.Pages)
            {
                yield return page.ExtractText();
            }
        }

        string[] pieces =
        [
            Chars(0xE9), Chars(0x65, 0x301), Chars(0xC9, 0x300), Chars(0xFB01), Chars(0xFB02), Chars(0x2460), Chars(0xB2), Chars(0xBD),
            Chars(0xFF21), Chars(0xFF41), Chars(0x3C2), Chars(0x386), Chars(0x1F00), Chars(0x41B, 0x43E, 0x440, 0x435, 0x43C), Chars(0x451),
            Chars(0x4E2D, 0x6587), Chars(0xAC00), Chars(0xD55C), Chars(0x627, 0x64E), Chars(0x5D0, 0x5B8), Chars(0x130), Chars(0x131),
            Chars(0xDF), Chars(0x1E9E), Chars(0x1C5), Chars(0x212A), Chars(0x2126), Chars(0x2122), Chars(0x2026), Chars(0xA0), Chars(0x2009),
            Chars(0x2018), Chars(0x2019), Chars(0x201C), Chars(0x2014), Chars(0x2212), Chars(0xAD), Chars(0x2010), Chars(0x20DD),
            Chars(0x1F600), Chars(0x1D400), Chars(0x10400), ((char)0xD800).ToString(), ((char)0xDC00).ToString(), "a" + (char)0xDBFF + "b",
            Chars(0xFFFD), Chars(0x3000), Chars(0x1100, 0x1161), Chars(0xE000), Chars(0x378),
        ];

        foreach (var piece in pieces)
        {
            yield return piece;
            yield return "Ab " + piece + " cD\n" + piece + piece + "-\nnext";
        }

        yield return string.Concat(pieces);
        yield return "exam-\nple Exam-\nPle exam" + Chars(0xAD) + "\n  ple a -\nb  \t\r\n\n  end ";
    }

    private static string Chars(params int[] codePoints) => string.Concat(codePoints.Select(char.ConvertFromUtf32));

    /// <summary>The normalizer as it was before OPT-10, kept unchanged to compare with.</summary>
    private sealed class Reference(bool foldCase, bool removeDiacritics, bool joinHyphens, bool lineBreaksAsSpaces)
    {
        public NormalizedText Normalize(string source)
        {
            var text = new StringBuilder(source.Length);
            var map = new List<int>(source.Length);
            for (var i = 0; i < source.Length; i++)
            {
                var c = source[i];
                if (c == '\n')
                {
                    if (joinHyphens && TryJoinHyphenation(source, i, text, map, out var resume))
                    {
                        i = resume;
                        continue;
                    }

                    if (!lineBreaksAsSpaces)
                    {
                        TrimTrailingSpace(text, map);
                        text.Append('\n');
                        map.Add(i);
                        continue;
                    }
                }

                if (char.IsWhiteSpace(c))
                {
                    if (text.Length > 0 && text[^1] is not (' ' or '\n'))
                    {
                        text.Append(' ');
                        map.Add(i);
                    }

                    continue;
                }

                if (c < 0x80)
                {
                    text.Append(foldCase ? char.ToLowerInvariant(c) : c);
                    map.Add(i);
                    continue;
                }

                var length = char.IsHighSurrogate(c) && i + 1 < source.Length && char.IsLowSurrogate(source[i + 1]) ? 2 : 1;
                var piece = length == 1 && char.IsSurrogate(c) ? ((char)0xFFFD).ToString() : source.Substring(i, length);
                foreach (var folded in Fold(piece))
                {
                    text.Append(folded);
                    map.Add(i);
                }

                i += length - 1;
            }

            return new NormalizedText(text.ToString(), [.. map]);
        }

        private string Fold(string piece)
        {
            if (piece.Length == 1 && piece[0] < 0x80)
            {
                return foldCase ? char.ToLowerInvariant(piece[0]).ToString() : piece;
            }

            if (piece.Length == 1 && UnifyPunctuation(piece[0]) is { } unified)
            {
                return unified.ToString();
            }

            var decomposed = piece.Normalize(NormalizationForm.FormKD);
            var builder = new StringBuilder(decomposed.Length);
            foreach (var c in decomposed)
            {
                var category = char.GetUnicodeCategory(c);
                if (c == ' ' || (removeDiacritics && category is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark))
                {
                    continue;
                }

                builder.Append(c);
            }

            var result = removeDiacritics ? builder.ToString() : builder.ToString().Normalize(NormalizationForm.FormC);
            return foldCase ? result.ToLowerInvariant() : result;
        }

        private static char? UnifyPunctuation(char c) => c switch
        {
            (char)0x2018 or (char)0x2019 or (char)0x201B or (char)0x02BC or (char)0x2032 => '\'',
            (char)0x201C or (char)0x201D or (char)0x201E or (char)0x2033 => '"',
            (char)0x2010 or (char)0x2011 or (char)0x2012 or (char)0x2013 or (char)0x2014 or (char)0x2015 or (char)0x2212 => '-',
            (char)0x00AD => '-',
            _ => null,
        };

        private static bool TryJoinHyphenation(string source, int newline, StringBuilder text, List<int> map, out int resume)
        {
            resume = newline;
            var hyphen = newline - 1;
            while (hyphen >= 0 && source[hyphen] == ' ')
            {
                hyphen--;
            }

            var next = newline + 1;
            while (next < source.Length && source[next] == ' ')
            {
                next++;
            }

            if (hyphen < 1 || next >= source.Length || !IsHyphen(source[hyphen]) || !char.IsLetter(source[hyphen - 1]) || !char.IsLower(source[next]))
            {
                return false;
            }

            while (map.Count > 0 && map[^1] >= hyphen)
            {
                map.RemoveAt(map.Count - 1);
                text.Length--;
            }

            resume = next - 1;
            return true;
        }

        private static bool IsHyphen(char c) => c is '-' or (char)0x00AD or (char)0x2010 or (char)0x2011;

        private static void TrimTrailingSpace(StringBuilder text, List<int> map)
        {
            if (text.Length > 0 && text[^1] == ' ')
            {
                text.Length--;
                map.RemoveAt(map.Count - 1);
            }
        }
    }
}
