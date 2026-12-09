// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using Thor.Pdf.Document;
using Thor.Pdf.Drawing;
using Thor.Pdf.Model;

namespace Thor.Pdf.Forms;

/// <summary>
/// Draws the normal appearance of a text or choice field's widget (ISO 32000-1, 12.7.3.3): the widget's background and
/// border (<c>/MK</c>, <c>/BS</c>), then, inside <c>/Tx BMC … EMC</c> and clipped to the border, the text in the font,
/// size and colour of the field's <c>/DA</c>, aligned by <c>/Q</c>: one line centred vertically, several lines from the
/// top for a multiline field, one character per cell for a comb field, the options for a list box with the selected
/// one highlighted. A size of 0 fits a line to the widget (12 points at most) and is 12 points for several lines.
/// </summary>
internal sealed class FieldAppearance(PdfDocument document, PdfDictionary acroForm, PdfFormField field, PdfDrawingFont? font)
{
    private const int PasswordFlag = 1 << 13;
    private const int CombFlag = 1 << 24;

    private FormFont? _formFont;

    /// <summary>The highlight of a list box's selected option, as common readers draw it.</summary>
    private static readonly PdfColor Highlight = PdfColor.Rgb(0.6, 0.75, 0.86);

    /// <summary>A rectangle by its lower-left corner and size.</summary>
    internal readonly record struct Box(double Left, double Bottom, double Width, double Height);

    /// <summary>
    /// A new form XObject showing <paramref name="shown"/> in <paramref name="widget"/>; null when the widget has no
    /// usable rectangle.
    /// </summary>
    /// <exception cref="ArgumentException">No font shows a character of the text.</exception>
    public PdfReference? Draw(PdfDictionary widget, string shown, IReadOnlyList<int>? selected)
    {
        var listed = field.Kind == PdfFieldKind.ListBox ? field.ChoiceOptions().Select(option => option.Label).ToList() : null;
        if ((field.Flags & PasswordFlag) != 0)
        {
            shown = new string('*', shown.Length);
        }

        if (!field.IsMultiline)
        {
            shown = shown.ReplaceLineEndings(" ");
        }

        var (fontName, size, color) = ParseDefaultAppearance();
        var drawing = ChooseFont(fontName, listed is null ? shown.ReplaceLineEndings(string.Empty) : string.Concat(listed));
        if (Rectangle(document, widget) is not { } rect || rect.Width <= 0 || rect.Height <= 0)
        {
            return null;
        }

        var (w, h) = (rect.Width, rect.Height);
        var stream = new PdfStream();
        stream.Dictionary["Type"] = new PdfName("XObject");
        stream.Dictionary["Subtype"] = new PdfName("Form");
        stream.Dictionary["BBox"] = new PdfArray([new PdfNumber(0), new PdfNumber(0), Number(w), Number(h)]);
        var characteristics = document.Resolve(widget["MK"]) as PdfDictionary;
        var border = Color(characteristics?["BC"]) is { } borderColor ? BorderWidth(widget) : 0;
        using (var canvas = new PdfCanvas(document, stream))
        {
            if (Color(characteristics?["BG"]) is { } background)
            {
                canvas.SetFillColor(background).Rectangle(0, 0, w, h).Fill();
            }

            if (border > 0)
            {
                canvas.SetStrokeColor(Color(characteristics!["BC"])!.Value).SetLineWidth(border)
                    .Rectangle(border / 2, border / 2, w - border, h - border).Stroke();
            }

            canvas.WriteOperators("/Tx BMC").SaveState();
            if (w > 2 * border && h > 2 * border)
            {
                canvas.Rectangle(border, border, w - (2 * border), h - (2 * border)).Clip();
            }

            var inner = new Box(border + 2, border, w - (2 * (border + 2)), h - (2 * border));
            if (listed is not null)
            {
                DrawList(canvas, drawing, size == 0 ? 12 : size, color, inner, listed, selected);
            }
            else
            {
                canvas.SetFillColor(color);
                DrawText(canvas, drawing, size, inner, shown);
            }

            canvas.RestoreState().WriteOperators("EMC");
        }

        return document.AddObject(stream);
    }

    /// <summary>The widget's <c>/Rect</c>, with its corners in order; null when it is not four numbers.</summary>
    internal static Box? Rectangle(PdfDocument document, PdfDictionary widget) =>
        Numbers(document, widget["Rect"], 4) is { } r
            ? new Box(Math.Min(r[0], r[2]), Math.Min(r[1], r[3]), Math.Abs(r[2] - r[0]), Math.Abs(r[3] - r[1]))
            : null;

    /// <summary>The <paramref name="count"/> numbers of the array <paramref name="value"/> is or refers to; null otherwise.</summary>
    internal static double[]? Numbers(PdfDocument document, PdfObject? value, int count)
    {
        if (document.Resolve(value) is not PdfArray { } array || array.Count != count)
        {
            return null;
        }

        var numbers = new double[count];
        for (var i = 0; i < count; i++)
        {
            if (document.Resolve(array[i]) is not PdfNumber { Value: var n } || !double.IsFinite(n))
            {
                return null;
            }

            numbers[i] = n;
        }

        return numbers;
    }

    private void DrawText(PdfCanvas canvas, PdfDrawingFont drawing, double size, Box inner, string text)
    {
        var alignment = Alignment();
        var span = (drawing.Ascent - drawing.Descent) / 1000;
        if (field.IsMultiline)
        {
            canvas.DrawParagraph(text, drawing, size == 0 ? 12 : size, inner.Left, inner.Bottom + inner.Height - 2, Math.Max(1, inner.Width), alignment);
            return;
        }

        if (size == 0)
        {
            // Fit the line: no taller than the widget, no wider than it, 12 points at most.
            var width = drawing.MeasureText(text, 1);
            size = Math.Min(12, Math.Max(1, (inner.Height - 2) / span));
            if (width > 0)
            {
                size = Math.Max(1, Math.Min(size, inner.Width / width));
            }
        }

        var baseline = inner.Bottom + ((inner.Height - (span * size)) / 2) - (drawing.Descent * size / 1000);
        if ((field.Flags & CombFlag) != 0 && field.MaxLength is > 0 and var cells)
        {
            // One character per cell, the cells sharing the whole widget.
            var full = inner.Width + 4;
            var cell = full / cells;
            var start = inner.Left - 2;
            var i = 0;
            foreach (var character in text.EnumerateRunes())
            {
                var glyph = character.ToString();
                canvas.DrawText(glyph, drawing, size, start + (cell * i) + ((cell - drawing.MeasureText(glyph, size)) / 2), baseline);
                i++;
            }

            return;
        }

        var spare = inner.Width - drawing.MeasureText(text, size);
        var left = alignment switch
        {
            PdfTextAlignment.Center => inner.Left + (spare / 2),
            PdfTextAlignment.Right => inner.Left + spare,
            _ => inner.Left,
        };
        canvas.DrawText(text, drawing, size, left, baseline);
    }

    private static void DrawList(PdfCanvas canvas, PdfDrawingFont drawing, double size, PdfColor color, Box inner, List<string> options, IReadOnlyList<int>? selected)
    {
        var line = size * 1.15;
        var span = (drawing.Ascent - drawing.Descent) * size / 1000;
        var top = inner.Bottom + inner.Height - 1;
        for (var i = 0; i < options.Count && top - (i * line) > inner.Bottom; i++)
        {
            var lineTop = top - (i * line);
            if (selected?.Contains(i) == true)
            {
                canvas.SetFillColor(Highlight).Rectangle(inner.Left - 2, lineTop - line, inner.Width + 4, line).Fill();
            }

            var baseline = lineTop - ((line - span) / 2) - (drawing.Ascent * size / 1000);
            canvas.SetFillColor(color).DrawText(options[i], drawing, size, inner.Left, baseline);
        }
    }

    /// <summary>
    /// The font to draw with: the one given, else the <c>/DA</c> font if it shows the text, else Helvetica. A PDF/A
    /// document skips the <c>/DA</c> font, and refuses Helvetica (<see cref="ArgumentException"/>).
    /// </summary>
    private PdfDrawingFont ChooseFont(string? fontName, string text)
    {
        if (_formFont is not null && _formFont.CanShow(text))
        {
            return _formFont; // Made once for all the widgets: a direct font is then added once.
        }

        if (font is not null)
        {
            font.MeasureText(text, 1); // Throws when it cannot show the text.
            return font;
        }

        // A PDF/A document draws only with embedded fonts: the form's own font, Helvetica, would not be one.
        if (document.Conformance == PdfConformance.None && fontName is not null && document.Resolve(acroForm["DR"]) is PdfDictionary resources
            && document.Resolve(resources["Font"]) is PdfDictionary fonts && fonts[fontName] is { } entry
            && FormFont.From(document, entry) is { } formFont && formFont.CanShow(text))
        {
            return _formFont = formFont;
        }

        PdfStandardFont.Helvetica.MeasureText(text, 1); // Throws with the character Helvetica cannot show.
        return PdfStandardFont.Helvetica;
    }

    /// <summary>The font name, size and fill colour of the field's <c>/DA</c>, or of the form's.</summary>
    private (string? Font, double Size, PdfColor Color) ParseDefaultAppearance()
    {
        var text = (field.Inherited("DA") ?? document.Resolve(acroForm["DA"])) is PdfString da ? da.Text : string.Empty;
        string? name = null;
        double size = 0;
        var color = PdfColor.Gray(0);
        var operands = new List<double>();
        string? pendingName = null;
        foreach (var token in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            if (double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number))
            {
                operands.Add(number);
                continue;
            }

            switch (token)
            {
                case "Tf" when pendingName is not null && operands.Count >= 1:
                    (name, size) = (pendingName, Math.Max(0, operands[^1]));
                    break;
                case "g" when operands.Count >= 1:
                    color = PdfColor.Gray(Unit(operands[^1]));
                    break;
                case "rg" when operands.Count >= 3:
                    color = PdfColor.Rgb(Unit(operands[^3]), Unit(operands[^2]), Unit(operands[^1]));
                    break;
                case "k" when operands.Count >= 4:
                    color = PdfColor.Cmyk(Unit(operands[^4]), Unit(operands[^3]), Unit(operands[^2]), Unit(operands[^1]));
                    break;
            }

            pendingName = token.StartsWith('/') ? token[1..] : null;
            operands.Clear();
        }

        return (name, size, color);
    }

    private PdfTextAlignment Alignment() =>
        (field.Inherited("Q") ?? document.Resolve(acroForm["Q"])) is PdfNumber q
            ? q.Value switch { 1 => PdfTextAlignment.Center, 2 => PdfTextAlignment.Right, _ => PdfTextAlignment.Left }
            : PdfTextAlignment.Left;

    /// <summary>The border width: <c>/BS /W</c>, else 1.</summary>
    private double BorderWidth(PdfDictionary widget) =>
        document.Resolve(widget["BS"]) is PdfDictionary style && document.Resolve(style["W"]) is PdfNumber { Value: >= 0 and < 100 } width
            ? width.Value
            : 1;

    /// <summary>A colour of <c>/MK</c>: 1, 3 or 4 components; null for none (an empty array is transparent).</summary>
    private PdfColor? Color(PdfObject? value) => Numbers(document, value, 1) is { } g ? PdfColor.Gray(Unit(g[0]))
        : Numbers(document, value, 3) is { } rgb ? PdfColor.Rgb(Unit(rgb[0]), Unit(rgb[1]), Unit(rgb[2]))
        : Numbers(document, value, 4) is { } cmyk ? PdfColor.Cmyk(Unit(cmyk[0]), Unit(cmyk[1]), Unit(cmyk[2]), Unit(cmyk[3]))
        : null;

    private static double Unit(double value) => Math.Clamp(value, 0, 1);

    private static PdfNumber Number(double value) => value == Math.Round(value) ? new PdfNumber((long)value) : new PdfNumber(Math.Round(value, 4));
}
