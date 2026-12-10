// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

namespace Thor.Pdf.Signatures;

/// <summary>How <see cref="Document.PdfDocument.Sign"/> signs.</summary>
public sealed class PdfSignatureOptions
{
    /// <summary>The default options: an invisible field on the first page, signed now.</summary>
    public static PdfSignatureOptions Default { get; } = new();

    /// <summary>
    /// The signature field: an empty one of the form (see <see cref="Forms.PdfForm.AddSignatureField"/>), or the name of
    /// an invisible field to add to the first page. Null for an invisible field named <c>Signature1</c>,
    /// <c>Signature2</c>… (the first free name).
    /// </summary>
    public string? FieldName { get; init; }

    /// <summary>The signer's name (<c>/Name</c>); null to leave it to the certificate.</summary>
    public string? Name { get; init; }

    /// <summary>The reason for signing (<c>/Reason</c>).</summary>
    public string? Reason { get; init; }

    /// <summary>Where it is signed (<c>/Location</c>).</summary>
    public string? Location { get; init; }

    /// <summary>How to reach the signer (<c>/ContactInfo</c>).</summary>
    public string? ContactInfo { get; init; }

    /// <summary>The signing time written in <c>/M</c>; null for now. It is the signer's claim, not a trusted time stamp.</summary>
    public DateTimeOffset? SigningTime { get; init; }

    /// <summary>
    /// Where the signature shows: a new visible field on the page <see cref="PageIndex"/>, or, for an existing
    /// <see cref="FieldName"/>, ignored (its own rectangle is used). Null for an invisible signature.
    /// </summary>
    public Geometry.PdfRectangle? Rectangle { get; init; }

    /// <summary>The page of <see cref="Rectangle"/>, from 0.</summary>
    public int PageIndex { get; init; }

    /// <summary>
    /// The text shown in a visible signature; null for "Digitally signed by" the signer's name, the date, and the
    /// reason and location when given. Shrunk to fit the box.
    /// </summary>
    public string? Text { get; init; }

    /// <summary>The font of <see cref="Text"/>; null for Helvetica, which a PDF/A document refuses: give an embedded font there.</summary>
    public Drawing.PdfDrawingFont? Font { get; init; }
}
