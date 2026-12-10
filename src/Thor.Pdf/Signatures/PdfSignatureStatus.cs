// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

namespace Thor.Pdf.Signatures;

/// <summary>What checking a signature's bytes found. Whether the signer is trusted is not part of it.</summary>
public enum PdfSignatureStatus
{
    /// <summary>The signed bytes are those the signer signed, and the signature matches the signer's certificate.</summary>
    Valid,

    /// <summary>The signed bytes changed after signing: their digest is not the one signed.</summary>
    Modified,

    /// <summary>The digest matches, but the signature does not match the certificate.</summary>
    InvalidSignature,

    /// <summary>
    /// The signature is of a kind not checked here: another <c>/SubFilter</c> (<c>adbe.x509.rsa_sha1</c>,
    /// <c>adbe.pkcs7.sha1</c>, <c>ETSI.RFC3161</c>), RSA-PSS with other parameters than a salt as long as the digest, an
    /// unknown algorithm, a SHA-1 or unknown digest, or no signer certificate.
    /// </summary>
    Unsupported,

    /// <summary>The signature dictionary, its <c>/ByteRange</c> or its CMS cannot be read.</summary>
    Malformed,
}
