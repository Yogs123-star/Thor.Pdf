// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Thor.Pdf.Signatures;

/// <summary>
/// Detached CMS signatures (RFC 5652, SignedData without content), as <c>/adbe.pkcs7.detached</c> holds them
/// (ISO 32000-1, 12.8.3.3): one signer, RSA (PKCS #1 v1.5) or ECDSA, with signed attributes.
/// </summary>
internal static class Cms
{
    private const string SignedDataOid = "1.2.840.113549.1.7.2";
    private const string DataOid = "1.2.840.113549.1.7.1";
    private const string ContentTypeOid = "1.2.840.113549.1.9.3";
    private const string MessageDigestOid = "1.2.840.113549.1.9.4";
    private const string Sha256Oid = "2.16.840.1.101.3.4.2.1";
    private const string RsaOid = "1.2.840.113549.1.1.1";
    private const string EcdsaSha256Oid = "1.2.840.10045.4.3.2";

    private static readonly Asn1Tag Context0 = new(TagClass.ContextSpecific, 0, isConstructed: true);

    /// <summary>Whether <paramref name="certificate"/> has a private key <see cref="Sign"/> uses.</summary>
    public static bool CanSign(X509Certificate2 certificate)
    {
        if (!certificate.HasPrivateKey)
        {
            return false;
        }

        using var rsa = certificate.GetRSAPrivateKey();
        using var ecdsa = rsa is null ? certificate.GetECDsaPrivateKey() : null;
        return rsa is not null || ecdsa is not null;
    }

    /// <summary>The DER SignedData of <paramref name="certificate"/> over content whose SHA-256 is <paramref name="digest"/>.</summary>
    /// <exception cref="ArgumentException">The certificate has no RSA or ECDSA private key.</exception>
    public static byte[] Sign(byte[] digest, X509Certificate2 certificate)
    {
        using var rsa = certificate.GetRSAPrivateKey();
        using var ecdsa = rsa is null ? certificate.GetECDsaPrivateKey() : null;
        if (rsa is null && ecdsa is null)
        {
            throw new ArgumentException("The certificate has no RSA or ECDSA private key.", nameof(certificate));
        }

        var attributes = new AsnWriter(AsnEncodingRules.DER);
        using (attributes.PushSetOf())
        {
            WriteAttribute(attributes, ContentTypeOid, w => w.WriteObjectIdentifier(DataOid));
            WriteAttribute(attributes, MessageDigestOid, w => w.WriteOctetString(digest));
        }

        // The signature covers the attributes as a SET (tag 0x31); they are stored under [0] IMPLICIT.
        var signedAttributes = attributes.Encode();
        var signature = rsa is not null
            ? rsa.SignData(signedAttributes, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            : ecdsa!.SignData(signedAttributes, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        signedAttributes[0] = 0xA0;

        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            writer.WriteObjectIdentifier(SignedDataOid);
            using (writer.PushSequence(Context0))
            using (writer.PushSequence())
            {
                writer.WriteInteger(1);
                using (writer.PushSetOf())
                {
                    WriteAlgorithm(writer, Sha256Oid, nullParameters: false);
                }

                using (writer.PushSequence())
                {
                    writer.WriteObjectIdentifier(DataOid);
                }

                using (writer.PushSetOf(Context0))
                {
                    writer.WriteEncodedValue(certificate.RawData);
                }

                using (writer.PushSetOf())
                using (writer.PushSequence())
                {
                    writer.WriteInteger(1);
                    using (writer.PushSequence())
                    {
                        writer.WriteEncodedValue(certificate.IssuerName.RawData);
                        writer.WriteInteger(Serial(certificate));
                    }

                    WriteAlgorithm(writer, Sha256Oid, nullParameters: false);
                    writer.WriteEncodedValue(signedAttributes);
                    WriteAlgorithm(writer, rsa is not null ? RsaOid : EcdsaSha256Oid, nullParameters: rsa is not null);
                    writer.WriteOctetString(signature);
                }
            }
        }

        return writer.Encode();
    }

    /// <summary>
    /// Checks the first signer of <paramref name="cms"/> (bytes after its end ignored: <c>/Contents</c> is padded) against
    /// <paramref name="content"/>, the signed bytes; and gives the signer's certificate when the CMS holds it.
    /// </summary>
    public static (PdfSignatureStatus Status, X509Certificate2? Signer) Verify(byte[] cms, Func<HashAlgorithmName, byte[]> content)
    {
        try
        {
            return VerifyCore(cms, content);
        }
        catch (Exception e) when (e is AsnContentException or CryptographicException or ArgumentException or InvalidOperationException)
        {
            return (PdfSignatureStatus.Malformed, null);
        }
        catch (NotSupportedException)
        {
            return (PdfSignatureStatus.Unsupported, null); // A key or curve this platform does not have.
        }
    }

    private static (PdfSignatureStatus Status, X509Certificate2? Signer) VerifyCore(byte[] cms, Func<HashAlgorithmName, byte[]> content)
    {
        var contentInfo = new AsnReader(cms, AsnEncodingRules.BER).ReadSequence();
        if (contentInfo.ReadObjectIdentifier() != SignedDataOid)
        {
            return (PdfSignatureStatus.Malformed, null);
        }

        var signedData = contentInfo.ReadSequence(Context0).ReadSequence();
        signedData.ReadInteger();
        signedData.ReadSetOf();
        var encapsulated = signedData.ReadSequence();
        encapsulated.ReadObjectIdentifier();
        if (encapsulated.HasData)
        {
            return (PdfSignatureStatus.Unsupported, null); // Content inside: adbe.pkcs7.sha1, not a detached signature.
        }

        var certificates = new List<X509Certificate2>();
        if (signedData.PeekTag().HasSameClassAndValue(Context0))
        {
            var set = signedData.ReadSetOf(true, Context0);
            while (set.HasData)
            {
                var encoded = set.ReadEncodedValue();
                if (Asn1Tag.Decode(encoded.Span, out _) == Asn1Tag.Sequence)
                {
                    certificates.Add(X509CertificateLoader.LoadCertificate(encoded.Span));
                }
            }
        }

        if (signedData.PeekTag().HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 1)))
        {
            signedData.ReadEncodedValue(); // Revocation lists.
        }

        var signer = signedData.ReadSetOf(skipSortOrderValidation: true).ReadSequence();
        var version = signer.ReadInteger();
        var certificate = version == 3 ? BySubjectKey(certificates, signer) : ByIssuerAndSerial(certificates, signer);
        var hash = HashName(signer.ReadSequence().ReadObjectIdentifier());
        byte[]? attributes = null;
        if (signer.PeekTag().HasSameClassAndValue(Context0))
        {
            attributes = signer.ReadEncodedValue().ToArray();
            attributes[0] = 0x31;
        }

        var algorithm = signer.ReadSequence().ReadObjectIdentifier();
        var signature = signer.ReadOctetString();
        if (hash is not { } hashName)
        {
            return (PdfSignatureStatus.Unsupported, certificate);
        }

        var digest = content(hashName);
        if (attributes is not null)
        {
            if (MessageDigest(attributes) is not { } signedDigest)
            {
                return (PdfSignatureStatus.Malformed, certificate);
            }

            if (!signedDigest.AsSpan().SequenceEqual(digest))
            {
                return (PdfSignatureStatus.Modified, certificate);
            }

            digest = HashData(hashName, attributes);
        }

        if (certificate is null)
        {
            return (PdfSignatureStatus.Unsupported, null); // The signer's certificate is not in the CMS.
        }

        var valid = algorithm switch
        {
            RsaOid or "1.2.840.113549.1.1.5" or "1.2.840.113549.1.1.11" or "1.2.840.113549.1.1.12" or "1.2.840.113549.1.1.13" =>
                certificate.GetRSAPublicKey() is { } rsa ? Dispose(rsa, rsa.VerifyHash(digest, signature, hashName, RSASignaturePadding.Pkcs1)) : (bool?)null,
            "1.2.840.10045.2.1" or "1.2.840.10045.4.1" or EcdsaSha256Oid or "1.2.840.10045.4.3.3" or "1.2.840.10045.4.3.4" =>
                certificate.GetECDsaPublicKey() is { } ecdsa ? Dispose(ecdsa, ecdsa.VerifyHash(digest, signature, DSASignatureFormat.Rfc3279DerSequence)) : null,
            _ => null, // RSA-PSS, DSA…
        };
        return valid switch
        {
            null => (PdfSignatureStatus.Unsupported, certificate),
            true => (PdfSignatureStatus.Valid, certificate),
            // Without signed attributes the signature is over the content itself: a change and a bad signature look alike.
            false => (attributes is null ? PdfSignatureStatus.Modified : PdfSignatureStatus.InvalidSignature, certificate),
        };
    }

    private static bool Dispose(IDisposable key, bool result)
    {
        key.Dispose();
        return result;
    }

    private static X509Certificate2? ByIssuerAndSerial(List<X509Certificate2> certificates, AsnReader signer)
    {
        var id = signer.ReadSequence();
        var issuer = id.ReadEncodedValue();
        var serial = id.ReadIntegerBytes();
        return certificates.FirstOrDefault(c => c.IssuerName.RawData.AsSpan().SequenceEqual(issuer.Span) && Serial(c).SequenceEqual(serial.Span));
    }

    /// <summary>The serial number as the certificate's DER holds it (two's complement, as CMS compares it).</summary>
    private static byte[] Serial(X509Certificate2 certificate)
    {
        var tbs = new AsnReader(certificate.RawData, AsnEncodingRules.DER).ReadSequence().ReadSequence();
        if (tbs.PeekTag().HasSameClassAndValue(Context0))
        {
            tbs.ReadEncodedValue(); // Version.
        }

        return tbs.ReadIntegerBytes().ToArray();
    }

    private static X509Certificate2? BySubjectKey(List<X509Certificate2> certificates, AsnReader signer)
    {
        var key = Convert.ToHexString(signer.ReadOctetString(new Asn1Tag(TagClass.ContextSpecific, 0)));
        return certificates.FirstOrDefault(c => c.Extensions.OfType<X509SubjectKeyIdentifierExtension>().Any(e => string.Equals(e.SubjectKeyIdentifier, key, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>The value of the messageDigest attribute; null when there is not exactly one.</summary>
    private static byte[]? MessageDigest(byte[] attributes)
    {
        var set = new AsnReader(attributes, AsnEncodingRules.BER).ReadSetOf(skipSortOrderValidation: true);
        byte[]? found = null;
        while (set.HasData)
        {
            var attribute = set.ReadSequence();
            if (attribute.ReadObjectIdentifier() == MessageDigestOid)
            {
                var values = attribute.ReadSetOf(skipSortOrderValidation: true);
                if (found is not null)
                {
                    return null;
                }

                found = values.ReadOctetString();
                if (values.HasData)
                {
                    return null;
                }
            }
        }

        return found;
    }

    private static HashAlgorithmName? HashName(string oid) => oid switch
    {
        // SHA-1 is left out on purpose: colliding files can share one signature.
        Sha256Oid => HashAlgorithmName.SHA256,
        "2.16.840.1.101.3.4.2.2" => HashAlgorithmName.SHA384,
        "2.16.840.1.101.3.4.2.3" => HashAlgorithmName.SHA512,
        _ => null,
    };

    internal static byte[] HashData(HashAlgorithmName name, ReadOnlySpan<byte> data)
    {
        using var hash = IncrementalHash.CreateHash(name);
        hash.AppendData(data);
        return hash.GetHashAndReset();
    }

    private static void WriteAttribute(AsnWriter writer, string oid, Action<AsnWriter> value)
    {
        using (writer.PushSequence())
        {
            writer.WriteObjectIdentifier(oid);
            using (writer.PushSetOf())
            {
                value(writer);
            }
        }
    }

    private static void WriteAlgorithm(AsnWriter writer, string oid, bool nullParameters)
    {
        using (writer.PushSequence())
        {
            writer.WriteObjectIdentifier(oid);
            if (nullParameters)
            {
                writer.WriteNull();
            }
        }
    }
}
