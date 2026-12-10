// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Security.Cryptography.X509Certificates;

namespace Thor.Pdf.Signatures;

/// <summary>
/// A signature of the opened file (ISO 32000-1, 12.8.1), checked when it was listed by
/// <see cref="Document.PdfDocument.Signatures"/>. The check covers the bytes and the CMS only: whether the certificate is
/// trusted, still valid or revoked is left to the caller (an <see cref="X509Chain"/> built on <see cref="Certificate"/>).
/// </summary>
public sealed class PdfSignature
{
    internal PdfSignature(string fieldName, PdfSignatureStatus status, X509Certificate2? certificate, bool coversWholeDocument)
    {
        FieldName = fieldName;
        Status = status;
        Certificate = certificate;
        CoversWholeDocument = coversWholeDocument;
    }

    /// <summary>The full name of the signature field.</summary>
    public string FieldName { get; }

    /// <summary>What checking the signed bytes against the CMS found.</summary>
    public PdfSignatureStatus Status { get; }

    /// <summary>The signer's certificate, from the CMS; null when it is not there or the CMS cannot be read.</summary>
    public X509Certificate2? Certificate { get; }

    /// <summary>
    /// Whether the signed bytes run to the end of the file. False when updates were added after signing: what was signed
    /// may still be <see cref="PdfSignatureStatus.Valid"/>, but the file shown is no longer only what was signed.
    /// </summary>
    public bool CoversWholeDocument { get; }

    /// <summary>The signer's name as written in the signature dictionary (<c>/Name</c>); null when absent.</summary>
    public string? Name { get; init; }

    /// <summary>The reason for signing (<c>/Reason</c>); null when absent.</summary>
    public string? Reason { get; init; }

    /// <summary>Where it was signed (<c>/Location</c>); null when absent.</summary>
    public string? Location { get; init; }

    /// <summary>The signing time the signer wrote (<c>/M</c>), not a trusted time; null when absent or unreadable.</summary>
    public DateTimeOffset? SigningTime { get; init; }

    /// <summary>The signature's format (<c>/SubFilter</c>), such as <c>adbe.pkcs7.detached</c>; null when absent.</summary>
    public string? SubFilter { get; init; }

    /// <summary>
    /// The time of the signature's RFC 3161 time stamp, a time vouched for by a time stamp authority; null when it has
    /// none, or one that is not a valid token for this signature. Whether the authority is trusted is left to the caller.
    /// </summary>
    public DateTimeOffset? Timestamp { get; init; }

    /// <summary>What a certification signature lets later updates change (<c>/Reference</c> DocMDP); null for an approval signature.</summary>
    public PdfCertification? Certification { get; init; }
}
