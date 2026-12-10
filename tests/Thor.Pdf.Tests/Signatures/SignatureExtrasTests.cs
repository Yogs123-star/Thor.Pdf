// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using Thor.Pdf.Document;
using Thor.Pdf.Drawing;
using Thor.Pdf.Model;
using Thor.Pdf.Signatures;

namespace Thor.Pdf.Tests.Signatures;

/// <summary>
/// Certificate chains, RFC 3161 time stamps (from an authority made here), certification signatures, RSA-PSS, DSA and
/// the document security store, checked here and, where it can, by .NET's own CMS.
/// </summary>
public sealed class SignatureExtrasTests
{
    private static readonly RSA AuthorityKey = RSA.Create(2048);
    private static readonly X509Certificate2 Authority = MakeAuthority();
    private static readonly X509Certificate2 Signer = Issued(RSA.Create(2048), "CN=Thor.Pdf test signer");
    private static readonly X509Certificate2 TimestampSigner = Issued(RSA.Create(2048), "CN=Thor.Pdf test TSA", timestamping: true);

    private static X509Certificate2 MakeAuthority()
    {
        var request = new CertificateRequest("CN=Thor.Pdf test CA", AuthorityKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(5));
    }

    private static X509Certificate2 Issued(AsymmetricAlgorithm key, string subject, bool timestamping = false)
    {
        var name = new X500DistinguishedName(subject);
        var request = key switch
        {
            RSA rsaKey => new CertificateRequest(name, rsaKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1),
            _ => new CertificateRequest(name, new PublicKey(key), HashAlgorithmName.SHA256),
        };
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation, true));
        if (timestamping)
        {
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.8")], true));
        }

        var serial = RandomNumberGenerator.GetBytes(8);
        serial[0] &= 0x7F;
        using var issued = request.Create(Authority.SubjectName, X509SignatureGenerator.CreateForRSA(AuthorityKey, RSASignaturePadding.Pkcs1),
            DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddYears(2), serial);
        if (key is RSA rsa)
        {
            return issued.CopyWithPrivateKey(rsa);
        }

        return X509CertificateLoader.LoadCertificate(issued.RawData); // The key stays apart: CopyWithPrivateKey refuses DSA on Windows.
    }

    private static byte[] Unsigned()
    {
        using var document = PdfDocument.Create();
        document.AddBlankPage(595, 842);
        using (var canvas = document.DrawOnPage(0))
        {
            canvas.DrawText("Contrat", PdfStandardFont.Helvetica, 18, 72, 760);
        }

        using var output = new MemoryStream();
        document.Save(output);
        return output.ToArray();
    }

    private static byte[] Sign(byte[] file, X509Certificate2 certificate, PdfSignatureOptions options)
    {
        using var document = PdfDocument.Open(file);
        using var output = new MemoryStream();
        document.Sign(output, certificate, options);
        return output.ToArray();
    }

    /// <summary>The CMS of the last signature, decoded by .NET over the bytes its /ByteRange lists.</summary>
    private static SignedCms DotNetCms(byte[] file)
    {
        using var document = PdfDocument.Open(file);
        var signature = (PdfDictionary)document.Form.Fields.Last(f => f.Kind == Thor.Pdf.Forms.PdfFieldKind.Signature).Inherited("V")!;
        var range = ((PdfArray)document.Resolve(signature["ByteRange"])!).Cast<PdfNumber>().Select(n => (int)n.Value).ToArray();
        var signed = file[..range[1]].Concat(file.AsSpan(range[2], range[3]).ToArray()).ToArray();
        var cms = new SignedCms(new ContentInfo(signed), detached: true);
        cms.Decode(new AsnReader(((PdfString)document.Resolve(signature["Contents"])!).Bytes.ToArray(), AsnEncodingRules.BER).ReadEncodedValue().Span);
        return cms;
    }

    /// <summary>A time stamp authority: answers a request with a token for its imprint (or <paramref name="imprint"/>), at <paramref name="time"/>.</summary>
    private static Func<byte[], byte[]> Tsa(DateTimeOffset time, byte[]? imprint = null, int status = 0) => request =>
    {
        Assert.True(Rfc3161TimestampRequest.TryDecode(request, out var parsed, out _));
        var response = new AsnWriter(AsnEncodingRules.DER);
        using (response.PushSequence())
        {
            using (response.PushSequence())
            {
                response.WriteInteger(status);
            }

            if (status is 0 or 1)
            {
                var info = new Rfc3161TimestampTokenInfo(new Oid("1.2.3.4"), parsed!.HashAlgorithmId, imprint ?? parsed.GetMessageHash(), new byte[] { 1, 2 }, time, nonce: parsed.GetNonce());
                var cms = new SignedCms(new ContentInfo(new Oid("1.2.840.113549.1.9.16.1.4"), info.Encode()));
                var signer = new CmsSigner(TimestampSigner) { IncludeOption = X509IncludeOption.EndCertOnly };
                signer.SignedAttributes.Add(new AsnEncodedData("1.2.840.113549.1.9.16.2.47", SigningCertificateV2(TimestampSigner)));
                cms.ComputeSignature(signer);
                response.WriteEncodedValue(cms.Encode());
            }
        }

        return response.Encode();
    };

    /// <summary>The ESS signing-certificate-v2 attribute value (RFC 5035) RFC 3161 asks a token to carry.</summary>
    private static byte[] SigningCertificateV2(X509Certificate2 certificate)
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        using (writer.PushSequence())
        using (writer.PushSequence())
        {
            writer.WriteOctetString(SHA256.HashData(certificate.RawData));
        }

        return writer.Encode();
    }

    [Fact]
    public void TheChain_IsWrittenBesideTheSignersCertificate()
    {
        var signed = Sign(Unsigned(), Signer, new PdfSignatureOptions { Chain = [Authority, Signer] });

        using var document = PdfDocument.Open(signed);
        Assert.Equal(PdfSignatureStatus.Valid, Assert.Single(document.Signatures).Status);
        var cms = DotNetCms(signed);
        Assert.Equal(2, cms.Certificates.Count);
        Assert.Contains(cms.Certificates.Cast<X509Certificate2>(), c => c.Thumbprint == Authority.Thumbprint);
    }

    [Fact]
    public void ATimestamp_IsAddedAndRead_AndDotNetChecksItAgainstTheSignature()
    {
        // Now, to the second: the authority's certificate, made for this run, must be valid then.
        var time = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        var signed = Sign(Unsigned(), Signer, new PdfSignatureOptions { TimestampTransport = Tsa(time) });

        using var document = PdfDocument.Open(signed);
        var signature = Assert.Single(document.Signatures);
        Assert.Equal(PdfSignatureStatus.Valid, signature.Status);
        Assert.Equal(time, signature.Timestamp);
        var signer = DotNetCms(signed).SignerInfos[0];
        signer.CheckSignature(true);
        var attribute = signer.UnsignedAttributes.Cast<CryptographicAttributeObject>().Single(a => a.Oid.Value == "1.2.840.113549.1.9.16.2.14");
        Assert.True(Rfc3161TimestampToken.TryDecode(attribute.Values[0].RawData, out var token, out _));
        Assert.True(token!.VerifySignatureForSignerInfo(signer, out _));
    }

    [Fact]
    public void ATimestampForSomethingElse_OrRefused_FailsTheSignature_AndWritesNothing()
    {
        using var document = PdfDocument.Open(Unsigned());
        using var output = new MemoryStream();
        Assert.Throws<PdfException>(() => document.Sign(output, Signer, new PdfSignatureOptions { TimestampTransport = Tsa(DateTimeOffset.UtcNow, imprint: new byte[32]) }));
        Assert.Throws<PdfException>(() => document.Sign(output, Signer, new PdfSignatureOptions { TimestampTransport = Tsa(DateTimeOffset.UtcNow, status: 2) }));
        Assert.Equal(0, output.Length);
    }

    [Fact]
    public void ACertificationSignature_SaysWhatMayChange_AndComesFirst()
    {
        var certified = Sign(Unsigned(), Signer, new PdfSignatureOptions { Certification = PdfCertification.FormFilling });

        using (var document = PdfDocument.Open(certified))
        {
            var signature = Assert.Single(document.Signatures);
            Assert.Equal(PdfSignatureStatus.Valid, signature.Status);
            Assert.Equal(PdfCertification.FormFilling, signature.Certification);
            var perms = Assert.IsType<PdfDictionary>(document.Resolve(document.Catalog["Perms"]));
            Assert.IsType<PdfReference>(perms["DocMDP"]);
            Assert.Throws<InvalidOperationException>(() => document.Sign(new MemoryStream(), Signer, new PdfSignatureOptions { Certification = PdfCertification.NoChanges }));
        }

        var approved = Sign(certified, Signer, new PdfSignatureOptions());
        using var twice = PdfDocument.Open(approved);
        Assert.Equal([PdfCertification.FormFilling, null], twice.Signatures.Select(s => s.Certification));
        Assert.All(twice.Signatures, s => Assert.Equal(PdfSignatureStatus.Valid, s.Status));
    }

    [Fact]
    public void RsaPss_IsSignedAndChecked_HereAndByDotNet()
    {
        var signed = Sign(Unsigned(), Signer, new PdfSignatureOptions { RsaPss = true });

        using var document = PdfDocument.Open(signed);
        Assert.Equal(PdfSignatureStatus.Valid, Assert.Single(document.Signatures).Status);
        var signer = DotNetCms(signed).SignerInfos[0];
        Assert.Equal("1.2.840.113549.1.1.10", signer.SignatureAlgorithm.Value);
        signer.CheckSignature(true);
    }

    /// <summary>
    /// A detached CMS signed with DSA and SHA-256, written here by hand: .NET's SignedCms signs DSA with SHA-1 only, and
    /// Windows will not pair a 2048-bit DSA key with its certificate.
    /// </summary>
    private static byte[] DsaCms(byte[] digest, X509Certificate2 certificate, DSA key)
    {
        var attributes = new AsnWriter(AsnEncodingRules.DER);
        using (attributes.PushSetOf())
        {
            foreach (var (oid, value) in new[] { ("1.2.840.113549.1.9.3", (Action<AsnWriter>)(w => w.WriteObjectIdentifier("1.2.840.113549.1.7.1"))), ("1.2.840.113549.1.9.4", w => w.WriteOctetString(digest)) })
            {
                using (attributes.PushSequence())
                {
                    attributes.WriteObjectIdentifier(oid);
                    using (attributes.PushSetOf())
                    {
                        value(attributes);
                    }
                }
            }
        }

        var signed = attributes.Encode();
        var signature = key.SignData(signed, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        signed[0] = 0xA0;
        var context0 = new Asn1Tag(TagClass.ContextSpecific, 0, true);
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            writer.WriteObjectIdentifier("1.2.840.113549.1.7.2");
            using (writer.PushSequence(context0))
            using (writer.PushSequence())
            {
                writer.WriteInteger(1);
                using (writer.PushSetOf())
                using (writer.PushSequence())
                {
                    writer.WriteObjectIdentifier("2.16.840.1.101.3.4.2.1");
                }

                using (writer.PushSequence())
                {
                    writer.WriteObjectIdentifier("1.2.840.113549.1.7.1");
                }

                using (writer.PushSetOf(context0))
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
                        writer.WriteInteger(new System.Numerics.BigInteger(certificate.GetSerialNumber())); // Little-endian, as given.
                    }

                    using (writer.PushSequence())
                    {
                        writer.WriteObjectIdentifier("2.16.840.1.101.3.4.2.1");
                    }

                    writer.WriteEncodedValue(signed);
                    using (writer.PushSequence())
                    {
                        writer.WriteObjectIdentifier("2.16.840.1.101.3.4.3.2");
                    }

                    writer.WriteOctetString(signature);
                }
            }
        }

        return writer.Encode();
    }

    [Fact]
    public void ADsaSignature_IsChecked()
    {
        using var key = DSA.Create(2048);
        var certificate = Issued(key, "CN=Thor.Pdf test DSA signer");
        var signed = Sign(Unsigned(), Signer, new PdfSignatureOptions { Chain = [Authority, TimestampSigner] }); // Room for the larger CMS.
        using var document = PdfDocument.Open(signed);
        var signature = (PdfDictionary)document.Form.Fields.Single(f => f.Kind == Thor.Pdf.Forms.PdfFieldKind.Signature).Inherited("V")!;
        var range = ((PdfArray)document.Resolve(signature["ByteRange"])!).Cast<PdfNumber>().Select(n => (int)n.Value).ToArray();
        var cms = DsaCms(SHA256.HashData([.. signed[..range[1]], .. signed.AsSpan(range[2], range[3])]), certificate, key);
        var hex = System.Text.Encoding.ASCII.GetBytes(Convert.ToHexString(cms));
        var room = range[2] - range[1] - 2;
        Assert.True(hex.Length <= room, $"{hex.Length} > {room}");
        var replaced = (byte[])signed.Clone();
        replaced.AsSpan(range[1] + 1, room).Fill((byte)'0');
        hex.CopyTo(replaced, range[1] + 1);

        using var reread = PdfDocument.Open(replaced);
        Assert.Equal(PdfSignatureStatus.Valid, Assert.Single(reread.Signatures).Status);
        replaced[100] ^= 1;
        using var changed = PdfDocument.Open(replaced);
        Assert.Equal(PdfSignatureStatus.Modified, Assert.Single(changed.Signatures).Status);
    }

    [Fact]
    public void ValidationData_GoesInTheSecurityStore_AndKeepsTheSignatureValid()
    {
        byte[] crl = [0x30, 0x03, 0x02, 0x01, 0x01];
        using var document = PdfDocument.Open(Sign(Unsigned(), Signer, new PdfSignatureOptions()));
        document.AddValidationData([Signer, Authority], [crl]);
        document.AddValidationData([Authority], [crl], [[0x30, 0x00]]);
        Assert.Throws<ArgumentException>(() => document.AddValidationData(crls: [[0x04, 0x00]]));
        using var output = new MemoryStream();
        document.Save(output, new PdfSaveOptions { Incremental = true });

        using var reread = PdfDocument.Open(output.ToArray());
        var signature = Assert.Single(reread.Signatures);
        Assert.Equal(PdfSignatureStatus.Valid, signature.Status);
        Assert.False(signature.CoversWholeDocument);
        var store = Assert.IsType<PdfDictionary>(reread.Resolve(reread.Catalog["DSS"]));
        Assert.Equal(2, Assert.IsType<PdfArray>(store["Certs"]).Count);
        var crls = Assert.IsType<PdfArray>(store["CRLs"]);
        Assert.Equal(crl, Assert.IsType<PdfStream>(reread.Resolve(Assert.Single(crls))).GetData());
        Assert.Single(Assert.IsType<PdfArray>(store["OCSPs"]));
    }
}
