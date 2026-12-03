// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Thor.Pdf.Geometry;
using Thor.Pdf.Objects;

namespace Thor.Pdf.Text;

/// <summary>Annotations: the normal appearance of each visible one, drawn over the page in its rectangle (ISO 32000-1, 12.5.5).</summary>
internal sealed partial class TextInterpreter
{
    private const int InvisibleFlag = 1;
    private const int HiddenOrNoViewFlags = 2 | 32;

    /// <summary>Draws the annotations of a page, after its content. <paramref name="pageResources"/> serve appearances that have none.</summary>
    /// <param name="annotations">The /Annots array of the page.</param>
    /// <param name="pageResources">The resources of the page.</param>
    /// <param name="boxes">The annotations that drew glyphs, with their rectangles; null when none did.</param>
    /// <returns>The drawing position of the first glyph an annotation draws; int.MaxValue without annotations.</returns>
    public int RunAnnotations(PdfArray? annotations, PdfDictionary pageResources, out List<AnnotationBox>? boxes)
    {
        boxes = null;
        if (annotations is null)
        {
            return int.MaxValue;
        }

        // Returned, not kept in a field: one more field grows the interpreter made for every page (+16 KB on 2,000 pages).
        var first = _order;

        // The page content is over: what it left saved or open is not for an appearance to restore or close.
        _stack.Clear();
        _marked.Clear();
        _skippedSaves = 0;
        foreach (var item in annotations)
        {
            // An annotation that draws nothing still costs a lookup: count it, so that a page of millions stops.
            _budget.CountOperation();
            var before = _order;
            if (_reader.Resolve(item) is PdfDictionary annotation && DrawAnnotation(annotation, pageResources) is { } box && _order != before)
            {
                (boxes ??= []).Add(new AnnotationBox(box, before, _order));
            }
        }

        return first;
    }

    /// <returns>The rectangle the appearance was drawn in, whether it drew glyphs or not; null when it was not drawn.</returns>
    private PdfRectangle? DrawAnnotation(PdfDictionary annotation, PdfDictionary pageResources)
    {
        var subtype = annotation.GetName("Subtype", _reader) ?? string.Empty;
        var flags = annotation.GetInt("F", _reader, 0);
        if ((flags & HiddenOrNoViewFlags) != 0 || ((flags & InvisibleFlag) != 0 && !IsStandardType(subtype)))
        {
            return null;
        }

        var entry = NormalAppearance(annotation);
        if (_reader.Resolve(entry) is not PdfStream form
            || annotation.GetArray("Rect", _reader).ToNumbers(_reader) is not { Length: 4 } rect)
        {
            return null;
        }

        var target = PdfRectangle.FromPoints([new PdfPoint(rect[0], rect[1]), new PdfPoint(rect[2], rect[3])]);
        if (Placement(form, target) is not { } placement)
        {
            return null;
        }

        // shortcut: an appearance without resources falls back on the page's, not on the /DR of the AcroForm; read /DR when a widget needs it.
        _state = TextGraphicsState.Initial(placement);
        DrawForm(form, (entry as PdfReference)?.Id.Number ?? -1, "Annotation appearance", subtype, pageResources, 0);
        return target;
    }

    /// <summary>The /N appearance, or for a dictionary of states (check boxes, radio buttons), the one /AS names.</summary>
    private PdfObject? NormalAppearance(PdfDictionary annotation)
    {
        var normal = annotation.GetDictionary("AP", _reader)?.Get("N");
        return _reader.Resolve(normal) is PdfDictionary states && annotation.GetName("AS", _reader) is { } state ? states.Get(state) : normal;
    }

    /// <summary>
    /// The matrix that takes the box of the form, as its own matrix transforms it, onto the rectangle of the annotation;
    /// null when the rectangle is flat, since nothing would show. A flat box gives infinite scales, whose glyphs are
    /// dropped as any glyph placed out of range.
    /// </summary>
    private Matrix? Placement(PdfStream form, PdfRectangle target)
    {
        if (form.Dictionary.GetArray("BBox", _reader).ToNumbers(_reader) is not { Length: 4 } box)
        {
            return null;
        }

        var matrix = Matrix.FromNumbers(form.Dictionary.GetArray("Matrix", _reader).ToNumbers(_reader)) ?? Matrix.Identity;
        var bounds = PdfRectangle.FromPoints(
        [
            matrix.Transform(box[0], box[1]),
            matrix.Transform(box[2], box[1]),
            matrix.Transform(box[2], box[3]),
            matrix.Transform(box[0], box[3]),
        ]);
        if (target.Width <= 0 || target.Height <= 0)
        {
            return null;
        }

        var scaleX = target.Width / bounds.Width;
        var scaleY = target.Height / bounds.Height;
        return new Matrix(scaleX, 0, 0, scaleY, target.Left - (bounds.Left * scaleX), target.Bottom - (bounds.Bottom * scaleY));
    }

    /// <summary>The types of ISO 32000-2, Table 171. The Invisible flag hides only the others.</summary>
    private static bool IsStandardType(string subtype) => subtype is "Text" or "Link" or "FreeText" or "Line" or "Square" or "Circle"
        or "Polygon" or "PolyLine" or "Highlight" or "Underline" or "Squiggly" or "StrikeOut" or "Caret" or "Stamp" or "Ink"
        or "Popup" or "FileAttachment" or "Sound" or "Movie" or "Screen" or "Widget" or "PrinterMark" or "TrapNet"
        or "Watermark" or "3D" or "Redact" or "Projection" or "RichMedia";
}
