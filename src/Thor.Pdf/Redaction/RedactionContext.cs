// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using Thor.Pdf.Document;
using Thor.Pdf.Fonts;
using Thor.Pdf.Forms;
using Thor.Pdf.Geometry;
using Thor.Pdf.Model;

namespace Thor.Pdf.Redaction;

/// <summary>What the redaction of one page shares between its content and the forms it draws: the areas, the fonts read, the forms being rewritten.</summary>
internal sealed class RedactionContext
{
    private readonly Dictionary<object, PdfFont> _fonts = [];

    public RedactionContext(PdfDocument document, IReadOnlyList<PdfRectangle> areas)
    {
        Document = document;
        Areas = areas;
    }

    public PdfDocument Document { get; }

    /// <summary>The areas, in the page's default user space.</summary>
    public IReadOnlyList<PdfRectangle> Areas { get; }

    /// <summary>The object numbers of the forms being rewritten, to stop a form that draws itself.</summary>
    public HashSet<int> ActiveForms { get; } = [];

    public int MaxFormDepth => Document.Options.MaxFormXObjectDepth;

    /// <summary>
    /// Whether <paramref name="box"/> overlaps an area. Boxes that only touch an area's edge do not: the glyph next to a
    /// redacted word shares its edge. A box with no width or height inside an area does.
    /// </summary>
    public bool Hits(PdfRectangle box)
    {
        foreach (var area in Areas)
        {
            if (box.Left < area.Right && area.Left < box.Right && box.Bottom < area.Top && area.Bottom < box.Top)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The font a resource entry is or refers to; the fallback font when there is none, as readers do.</summary>
    /// <exception cref="PdfUnsupportedFeatureException">The font cannot be read: where its glyphs lie is unknown.</exception>
    public PdfFont Font(string name, PdfObject? entry)
    {
        if (Document.Resolve(entry) is not PdfDictionary dictionary)
        {
            return SimpleFont.Fallback;
        }

        object key = entry is PdfReference reference ? reference.Number : dictionary;
        if (_fonts.TryGetValue(key, out var font))
        {
            return font;
        }

        try
        {
            // A font of the opened file is read from it, its font program included; one added since, inlined.
            font = entry is PdfReference r && r.Number <= Document.Reader.HighestObjectNumber
                ? Document.Fonts.Get(ModelConversion.ToInternal(r))
                : Document.Fonts.Get(ModelConversion.ToInternal(FormFont.InlineForReading(Document, dictionary)));
        }
        catch (PdfException ex) when (ex is not PdfLimitExceededException)
        {
            throw new PdfUnsupportedFeatureException(string.Create(CultureInfo.InvariantCulture,
                $"Font '{name}' cannot be read ({ex.Message}): the glyphs it shows cannot be placed, so none can be redacted safely."), ex);
        }

        _fonts[key] = font;
        return font;
    }

    /// <summary>The box enclosing the rectangle <c>x0 y0 x1 y1</c> once transformed by <paramref name="m"/>.</summary>
    public static PdfRectangle Bounds(Matrix m, double x0, double y0, double x1, double y1) => PdfRectangle.FromPoints(
        [m.Transform(x0, y0), m.Transform(x1, y0), m.Transform(x1, y1), m.Transform(x0, y1)]);

    /// <summary>The inverse of <paramref name="m"/>; null when it has none.</summary>
    public static Matrix? Invert(Matrix m)
    {
        var determinant = (m.A * m.D) - (m.B * m.C);
        if (determinant == 0 || !double.IsFinite(determinant))
        {
            return null;
        }

        return new Matrix(
            m.D / determinant,
            -m.B / determinant,
            -m.C / determinant,
            m.A / determinant,
            ((m.C * m.F) - (m.D * m.E)) / determinant,
            ((m.B * m.E) - (m.A * m.F)) / determinant);
    }
}
