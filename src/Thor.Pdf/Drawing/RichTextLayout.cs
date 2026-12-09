// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;

namespace Thor.Pdf.Drawing;

/// <summary>The lines drawn with a run of text.</summary>
[Flags]
internal enum TextLines
{
    None = 0,
    Underline = 1,
    Overline = 2,
    LineThrough = 4,
}

/// <summary>The styles a run's font lacks and that are imitated when it is drawn (CSS Fonts 4, 3.6, font-synthesis).</summary>
[Flags]
internal enum TextSynthesis
{
    None = 0,
    Bold = 1,
    Italic = 2,
}

/// <summary>
/// A run of a paragraph as the layout reads it: a <see cref="PdfTextRun"/>, with the height of its line box
/// (<paramref name="LineHeight"/>, in user space units) and the background HTML gives inline elements. A run with an
/// <paramref name="Image"/> is that image instead of text: one object character, <paramref name="ImageWidth"/> wide and
/// as high as its line height, standing on the baseline; so is a run with a <paramref name="Picture"/>, drawn by it.
/// <paramref name="Link"/> is what the run links to, for the caller; <paramref name="Synthetic"/> the styles its font lacks;
/// <paramref name="LetterSpacing"/> the space added after each character (the <c>Tc</c> operator).
/// </summary>
internal sealed record TextRun(
    string Text, PdfDrawingFont Font, double Size, double LineHeight, PdfColor? Color,
    TextLines Lines = TextLines.None, PdfColor? Background = null, PdfImage? Image = null, double ImageWidth = 0,
    string? Link = null, TextSynthesis Synthetic = TextSynthesis.None, PdfPicture? Picture = null, double LetterSpacing = 0)
{
    /// <summary>The text of an image run.</summary>
    public const string ObjectText = "\uFFFC";

    /// <summary>Whether the run is an image or a picture rather than text.</summary>
    public bool IsObject => Image is not null || Picture is not null;

    public double Ascent => IsObject ? LineHeight : Font.Ascent * Size / 1000;

    public double Descent => IsObject ? 0 : -Font.Descent * Size / 1000;
}

/// <summary>A drawing laid out like an image, painted on the page's content where it lands.</summary>
internal abstract class PdfPicture
{
    /// <summary>Paints the picture into the rectangle whose lower left corner is (<paramref name="x"/>, <paramref name="y"/>).</summary>
    public abstract void Draw(PdfCanvas canvas, double x, double y, double width, double height);
}

/// <summary>A piece of a line in one run: a space, or text without spaces.</summary>
internal readonly record struct TextSegment(int Run, string Text, double Width, bool IsSpace);

/// <summary>
/// A line of a paragraph: its segments without the spaces where it was broken, how far its line box reaches above and
/// below the baseline, and whether it ends a paragraph of the text (the last line before a line break, or of the text).
/// </summary>
internal sealed record TextLine(IReadOnlyList<TextSegment> Segments, double Width, double Above, double Below, bool EndsParagraph)
{
    public double Height => Math.Max(0, Above + Below);
}

/// <summary>
/// Breaks runs of text into lines, as CSS lays out an inline formatting context: a space is where a line may break,
/// and is dropped there and at the start and end of a line; consecutive spaces are one; <c>\n</c> ends a line; every
/// other character is drawn, and a word wider than the line alone is broken at its no-break spaces, else between characters. Each line's box holds
/// the line box of each run on it (its line height, the ascent and descent centred in it) and of the strut.
/// </summary>
internal static class RichTextLayout
{
    /// <summary>Lets a line that fits up to rounding fit.</summary>
    private const double Tolerance = 1e-9;

    /// <summary>Breaks <paramref name="runs"/> into lines <paramref name="width"/> wide, the first narrower by <paramref name="indent"/>.</summary>
    /// <exception cref="ArgumentException">A font cannot show a character of its run.</exception>
    public static List<TextLine> Break(IReadOnlyList<TextRun> runs, double width, double indent = 0, TextRun? strut = null)
    {
        var breaker = new Breaker(runs, width, indent, strut);
        for (var run = 0; run < runs.Count; run++)
        {
            breaker.Add(run);
        }

        return breaker.Finish();
    }

    private sealed class Breaker(IReadOnlyList<TextRun> runs, double width, double indent, TextRun? strut)
    {
        private readonly List<TextLine> _lines = [];
        private readonly List<TextSegment> _line = [];
        private readonly List<TextSegment> _word = [];
        private double _lineWidth;
        private double _wordWidth;
        private TextSegment? _space;
        private int _run;

        private double Available => _lines.Count == 0 ? width - indent : width;

        public void Add(int run)
        {
            _run = run;
            var text = runs[run].Text;
            var start = 0;
            for (var i = 0; i <= text.Length; i++)
            {
                if (i < text.Length && text[i] is not (' ' or '\n'))
                {
                    continue;
                }

                if (i > start)
                {
                    var piece = text[start..i];
                    var pieceWidth = Measure(run, piece);
                    _word.Add(new(run, piece, pieceWidth, IsSpace: false));
                    _wordWidth += pieceWidth;
                }

                if (i < text.Length)
                {
                    FlushWord();
                    if (text[i] == ' ')
                    {
                        _space = new(run, " ", Measure(run, " "), IsSpace: true);
                    }
                    else
                    {
                        EndLine(endsParagraph: true);
                    }
                }

                start = i + 1;
            }
        }

        public List<TextLine> Finish()
        {
            FlushWord();
            EndLine(endsParagraph: true);
            return _lines;
        }

        private double Measure(int run, string text) => runs[run] switch
        {
            { IsObject: true } r => r.ImageWidth,
            var r => r.Font.MeasureText(text, r.Size) + (r.LetterSpacing == 0 ? 0 : r.LetterSpacing * text.EnumerateRunes().Count()),
        };

        private void FlushWord()
        {
            if (_word.Count == 0)
            {
                return;
            }

            var space = _line.Count > 0 ? _space : null;
            if (space is { } s && _lineWidth + s.Width + _wordWidth > Available + Tolerance)
            {
                EndLine(endsParagraph: false);
                space = null;
            }

            if (space is { } kept)
            {
                Append(kept);
            }

            if (_lineWidth + _wordWidth <= Available + Tolerance)
            {
                _word.ForEach(Append);
            }
            else if (!BreakAtNoBreakSpaces())
            {
                Split();
            }

            _word.Clear();
            _wordWidth = 0;
            _space = null;
        }

        /// <summary>
        /// Places a word too wide for its line, with no-break spaces (<c>white-space: nowrap</c>, <c>&amp;nbsp;</c>), as
        /// words those spaces part: the line breaks there rather than inside a word, as text with no room is not hidden.
        /// </summary>
        private bool BreakAtNoBreakSpaces()
        {
            if (!_word.Any(piece => piece.Text.Contains(NoBreakSpace)))
            {
                return false;
            }

            List<TextSegment> pieces = [.. _word];
            (_wordWidth, _space) = (0, null);
            _word.Clear();
            foreach (var piece in pieces)
            {
                var parts = piece.Text.Split(NoBreakSpace);
                for (var j = 0; j < parts.Length; j++)
                {
                    if (j > 0)
                    {
                        FlushWord();
                        _space = new(piece.Run, NoBreakSpace.ToString(), Measure(piece.Run, NoBreakSpace.ToString()), IsSpace: true);
                    }

                    if (parts[j].Length > 0)
                    {
                        var width = Measure(piece.Run, parts[j]);
                        _word.Add(new(piece.Run, parts[j], width, IsSpace: false));
                        _wordWidth += width;
                    }
                }
            }

            FlushWord();
            return true;
        }

        private const char NoBreakSpace = ' ';

        /// <summary>Places a word too wide for its line as many characters a line as fit, at least one, never inside a surrogate pair or before a combining mark.</summary>
        private void Split()
        {
            foreach (var piece in _word)
            {
                var elements = StringInfo.GetTextElementEnumerator(piece.Text);
                while (elements.MoveNext())
                {
                    var element = elements.GetTextElement();
                    // Widths add up, as no kerning is applied: measuring the growing piece again would be quadratic.
                    var elementWidth = Measure(piece.Run, element);
                    if (_line.Count > 0 && _lineWidth + elementWidth > Available + Tolerance)
                    {
                        EndLine(endsParagraph: false);
                    }

                    Append(new(piece.Run, element, elementWidth, IsSpace: false));
                }
            }
        }

        private void Append(TextSegment segment)
        {
            if (_line.Count > 0 && _line[^1] is { IsSpace: false } last && last.Run == segment.Run && !segment.IsSpace)
            {
                _line[^1] = last with { Text = last.Text + segment.Text, Width = last.Width + segment.Width };
            }
            else
            {
                _line.Add(segment);
            }

            _lineWidth += segment.Width;
        }

        private void EndLine(bool endsParagraph)
        {
            var above = double.NegativeInfinity;
            var below = double.NegativeInfinity;
            void Include(TextRun run)
            {
                var halfLeading = (run.LineHeight - run.Ascent - run.Descent) / 2;
                above = Math.Max(above, run.Ascent + halfLeading);
                below = Math.Max(below, run.Descent + halfLeading);
            }

            if (strut is not null)
            {
                Include(strut);
            }

            foreach (var segment in _line)
            {
                Include(runs[segment.Run]);
            }

            // An empty line takes the box of the run it is in.
            if (_line.Count == 0 && runs.Count > 0)
            {
                Include(runs[_run]);
            }

            _lines.Add(new([.. _line], _lineWidth, double.IsFinite(above) ? above : 0, double.IsFinite(below) ? below : 0, endsParagraph));
            _line.Clear();
            _lineWidth = 0;
            _space = null;
        }
    }
}
