// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

namespace Thor.Pdf;

/// <summary>A standard a document created by <see cref="Document.PdfDocument.Create(PdfConformance)"/> is written to.</summary>
public enum PdfConformance
{
    /// <summary>Plain PDF 1.7.</summary>
    None,

    /// <summary>
    /// PDF/A-2b (ISO 19005-2, level B): an XMP packet that says so, an sRGB output intent, and drawing with embedded
    /// fonts only; see <see cref="Document.PdfDocument.Create(PdfConformance)"/> for what is checked.
    /// </summary>
    PdfA2b,

    /// <summary>
    /// PDF/A-3b (ISO 19005-3, level B): PDF/A-2b, which also allows embedded files of any type, each associated with the
    /// document and saying how (<see cref="Document.PdfDocument.AddAttachment"/>), as Factur-X and ZUGFeRD invoices need.
    /// </summary>
    PdfA3b,
}
