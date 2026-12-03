// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Thor.Pdf.Fonts;
using Thor.Pdf.Geometry;

namespace Thor.Pdf.Text;

/// <summary>The parts of the graphics state that affect text placement (ISO 32000-1, 8.4 and 9.3).</summary>
internal sealed record TextGraphicsState(
    Matrix Ctm,
    PdfFont? Font,
    double FontSize,
    double CharSpacing,
    double WordSpacing,
    double HorizontalScaling,
    double Leading,
    double Rise)
{
    public static TextGraphicsState Initial(Matrix ctm) => new(ctm, null, 0, 0, 0, 1, 0, 0);
}

/// <summary>An open marked-content sequence and the glyph index where it started.</summary>
internal sealed record MarkedContent(string? ActualText, int FirstGlyph);
