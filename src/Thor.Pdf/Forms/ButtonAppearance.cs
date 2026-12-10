// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using Thor.Pdf.Document;
using Thor.Pdf.Drawing;
using Thor.Pdf.Model;

namespace Thor.Pdf.Forms;

/// <summary>
/// The normal appearances of a created check box's or radio button's widget (ISO 32000-1, 12.7.4.2.3): a white box
/// with a black border, square for a check box and round for a radio button, with a check mark or a dot in the on
/// state. They are drawn with paths, so that they need no font; the on state also shows its ZapfDingbats mark (✔ or ●)
/// as invisible text (render mode 3), so that the mark is read back once the field is flattened. PDF/A does not ask
/// that a font used only in mode 3 be embedded (ISO 19005-2, 6.2.11.4.1).
/// </summary>
internal static class ButtonAppearance
{
    private const double Kappa = 0.5523; // Bézier control distance of a quarter circle, per unit of radius.

    /// <summary>Sets <c>/AP /N</c> of <paramref name="widget"/> to its on state <paramref name="onState"/> and <c>Off</c>.</summary>
    public static void Set(PdfDocument document, PdfDictionary widget, string onState, bool round, double width, double height)
    {
        widget["AP"] = new PdfDictionary
        {
            ["N"] = new PdfDictionary
            {
                [onState] = Draw(document, round, width, height, on: true),
                ["Off"] = Draw(document, round, width, height, on: false),
            },
        };
    }

    /// <summary>Sets <c>/AP /N</c> of a push button: a gray box with a border and its caption centred in Helvetica.</summary>
    public static void SetPush(PdfDocument document, PdfDictionary widget, string caption, double w, double h)
    {
        var stream = new PdfStream();
        stream.Dictionary["Type"] = new PdfName("XObject");
        stream.Dictionary["Subtype"] = new PdfName("Form");
        stream.Dictionary["BBox"] = new PdfArray([new PdfNumber(0), new PdfNumber(0), new PdfNumber(w), new PdfNumber(h)]);
        using (var canvas = new PdfCanvas(document, stream))
        {
            canvas.SetFillColor(PdfColor.Gray(0.85)).SetStrokeColor(PdfColor.Gray(0)).SetLineWidth(1).Rectangle(0.5, 0.5, w - 1, h - 1).FillAndStroke();
            var font = PdfStandardFont.Helvetica;
            var size = Math.Clamp(h * 0.6, 1, 12);
            var width = font.MeasureText(caption, size);
            if (width > w - 4 && width > 0)
            {
                size = Math.Max(1, size * (w - 4) / width);
                width = font.MeasureText(caption, size);
            }

            canvas.SetFillColor(PdfColor.Gray(0)).DrawText(caption, font, size, (w - width) / 2, (h - (size * 0.7)) / 2);
        }

        widget["AP"] = new PdfDictionary { ["N"] = document.AddObject(stream) };
    }

    private static PdfReference Draw(PdfDocument document, bool round, double w, double h, bool on)
    {
        var stream = new PdfStream();
        stream.Dictionary["Type"] = new PdfName("XObject");
        stream.Dictionary["Subtype"] = new PdfName("Form");
        stream.Dictionary["BBox"] = new PdfArray([new PdfNumber(0), new PdfNumber(0), new PdfNumber(w), new PdfNumber(h)]);
        if (on)
        {
            stream.Dictionary["Resources"] = new PdfDictionary
            {
                ["Font"] = new PdfDictionary
                {
                    ["ZaDb"] = new PdfDictionary { ["Type"] = new PdfName("Font"), ["Subtype"] = new PdfName("Type1"), ["BaseFont"] = new PdfName("ZapfDingbats") },
                },
            };
        }

        using (var canvas = new PdfCanvas(document, stream))
        {
            canvas.SetFillColor(PdfColor.Gray(1)).SetStrokeColor(PdfColor.Gray(0)).SetLineWidth(1);
            var (cx, cy, r) = (w / 2, h / 2, Math.Min(w, h) / 2);
            if (round)
            {
                Circle(canvas, cx, cy, r - 0.5).FillAndStroke();
                if (on)
                {
                    Circle(canvas.SetFillColor(PdfColor.Gray(0)), cx, cy, r * 0.45).Fill();
                }
            }
            else
            {
                canvas.Rectangle(0.5, 0.5, w - 1, h - 1).FillAndStroke();
                if (on)
                {
                    canvas.SetLineWidth(Math.Max(1, r / 5)).SetLineCap(PdfLineCap.Round).SetLineJoin(PdfLineJoin.Round)
                        .MoveTo(cx - (r * 0.55), cy).LineTo(cx - (r * 0.15), cy - (r * 0.45)).LineTo(cx + (r * 0.6), cy + (r * 0.5)).Stroke();
                }
            }

            if (on)
            {
                // ZapfDingbats codes: 4 is a20 (U+2714), l is a71 (U+25CF), the marks readers draw for these buttons.
                var size = Math.Max(1, r).ToString("0.##", CultureInfo.InvariantCulture);
                canvas.WriteOperators($"BT 3 Tr /ZaDb {size} Tf {(cx - (r / 2)).ToString("0.##", CultureInfo.InvariantCulture)} {(cy - (r / 3)).ToString("0.##", CultureInfo.InvariantCulture)} Td ({(round ? "l" : "4")}) Tj ET");
            }
        }

        return document.AddObject(stream);
    }

    private static PdfCanvas Circle(PdfCanvas canvas, double cx, double cy, double r)
    {
        var k = r * Kappa;
        return canvas.MoveTo(cx + r, cy)
            .CurveTo(cx + r, cy + k, cx + k, cy + r, cx, cy + r)
            .CurveTo(cx - k, cy + r, cx - r, cy + k, cx - r, cy)
            .CurveTo(cx - r, cy - k, cx - k, cy - r, cx, cy - r)
            .CurveTo(cx + k, cy - r, cx + r, cy - k, cx + r, cy)
            .ClosePath();
    }
}
