// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

namespace Thor.Pdf.Signatures;

/// <summary>
/// What a certification signature (ISO 32000-1, 12.8.2.2, DocMDP) lets later updates change without breaking it in
/// a viewer's eyes.
/// </summary>
public enum PdfCertification
{
    /// <summary>No change at all.</summary>
    NoChanges = 1,

    /// <summary>Filling in form fields, and signing them.</summary>
    FormFilling = 2,

    /// <summary>Filling in and signing form fields, and adding, changing or deleting annotations.</summary>
    FormFillingAndAnnotations = 3,
}
