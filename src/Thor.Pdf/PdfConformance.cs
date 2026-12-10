// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

namespace Thor.Pdf;

/// <summary>
/// A standard a document created by <see cref="Document.PdfDocument.Create(PdfConformance)"/> is written to, or that an
/// opened document declares (<see cref="Document.PdfDocument.Conformance"/>).
/// </summary>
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

    /// <summary>
    /// PDF/A-2u (ISO 19005-2, level U): PDF/A-2b, and every character drawn maps to Unicode, which the text this library
    /// draws always does (its embedded fonts carry a ToUnicode CMap).
    /// </summary>
    PdfA2u,

    /// <summary>PDF/A-3u (ISO 19005-3, level U): PDF/A-3b, and every character drawn maps to Unicode; see <see cref="PdfA2u"/>.</summary>
    PdfA3u,
}
