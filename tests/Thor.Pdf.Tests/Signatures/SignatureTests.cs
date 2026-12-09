// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Thor.Pdf.Document;
using Thor.Pdf.Drawing;
using Thor.Pdf.Forms;
using Thor.Pdf.Geometry;
using Thor.Pdf.Model;
using Thor.Pdf.Signatures;

namespace Thor.Pdf.Tests.Signatures;

/// <summary>
/// Documents signed in an incremental update, checked by our reader and by .NET's own CMS (<see cref="SignedCms"/>). The
/// certificates are self-signed, made for each run. Set THORPDF_SIGN_DIR to also write the signed files there.
/// </summary>
public sealed class SignatureTests
{
    private static readonly X509Certificate2 Rsa = SelfSigned(RSA.Create(2048));
    private static readonly X509Certificate2 Ecdsa = SelfSigned(ECDsa.Create(ECCurve.NamedCurves.nistP256));

    private static X509Certificate2 SelfSigned(AsymmetricAlgorithm key)
    {
        var name = new X500DistinguishedName("CN=Thor.Pdf test signer, O=Test only");
        var request = key is RSA rsa
            ? new CertificateRequest(name, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            : new CertificateRequest(name, (ECDsa)key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation, critical: true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, critical: false));
        var now = DateTimeOffset.UtcNow;
        return request.CreateSelfSigned(now.AddDays(-1), now.AddYears(2));
    }

    private static byte[] Unsigned(Action<PdfDocument>? edit = null, PdfSaveOptions? options = null)
    {
        using var document = PdfDocument.Create();
        document.AddBlankPage(595, 842);
        using (var canvas = document.DrawOnPage(0))
        {
            canvas.DrawText("Contrat signé", PdfStandardFont.Helvetica, 18, 72, 760);
        }

        edit?.Invoke(document);
        using var output = new MemoryStream();
        document.Save(output, options);
        return output.ToArray();
    }

    private static byte[] Signed(byte[] file, X509Certificate2 certificate, PdfSignatureOptions? options = null, string? sample = null)
    {
        using var document = PdfDocument.Open(file);
        using var output = new MemoryStream();
        document.Sign(output, certificate, options);
        var signed = output.ToArray();
        if (sample is not null && Environment.GetEnvironmentVariable("THORPDF_SIGN_DIR") is { Length: > 0 } folder)
        {
            File.WriteAllBytes(Path.Combine(folder, sample + ".pdf"), signed);
        }

        return signed;
    }

    private static IReadOnlyList<PdfSignature> SignaturesOf(byte[] file)
    {
        using var document = PdfDocument.Open(file);
        return document.Signatures;
    }

    /// <summary>The /ByteRange of the last signature dictionary, read from the bytes.</summary>
    private static long[] ByteRange(byte[] file)
    {
        var text = Encoding.Latin1.GetString(file);
        var at = text.LastIndexOf("/ByteRange", StringComparison.Ordinal);
        var open = text.IndexOf('[', at);
        return [.. text[(open + 1)..text.IndexOf(']', open)].Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(long.Parse)];
    }

    /// <summary>The CMS in /Contents, without the zeros that pad it.</summary>
    private static byte[] Cms(byte[] file, long[] range)
    {
        var hex = Encoding.ASCII.GetString(file, (int)range[1] + 1, (int)(range[2] - range[1] - 2));
        return new System.Formats.Asn1.AsnReader(Convert.FromHexString(hex), System.Formats.Asn1.AsnEncodingRules.BER).ReadEncodedValue().ToArray();
    }

    private static byte[] SignedBytes(byte[] file, long[] range) =>
        [.. file.AsSpan(0, (int)range[1]), .. file.AsSpan((int)range[2], (int)range[3])];

    [Fact]
    public void RsaSignature_IsValid_CoversTheFile_AndKeepsTheOriginalBytes()
    {
        var original = Unsigned();
        var time = new DateTimeOffset(2026, 11, 28, 16, 30, 0, TimeSpan.FromHours(1));
        var signed = Signed(original, Rsa, new PdfSignatureOptions { Reason = "Accord", Location = "Paris", Name = "Alex", SigningTime = time }, "signe-rsa");

        Assert.True(signed.AsSpan(0, original.Length).SequenceEqual(original));
        var signature = Assert.Single(SignaturesOf(signed));
        Assert.Equal(PdfSignatureStatus.Valid, signature.Status);
        Assert.True(signature.CoversWholeDocument);
        Assert.Equal("Signature1", signature.FieldName);
        Assert.Equal(Rsa.Thumbprint, signature.Certificate?.Thumbprint);
        Assert.Equal(("Alex", "Accord", "Paris"), (signature.Name, signature.Reason, signature.Location));
        Assert.Equal(time, signature.SigningTime);
        Assert.Equal("adbe.pkcs7.detached", signature.SubFilter);

        Assert.Matches(@"/ByteRange \[0 \d+ \d+ \d+\] +/Contents <[0-9A-F]+>", Encoding.Latin1.GetString(signed));
        var range = ByteRange(signed);
        Assert.Equal(0, range[0]);
        Assert.Equal(signed.Length, range[2] + range[3]);
        Assert.Equal((byte)'<', signed[range[1]]);
        Assert.Equal((byte)'>', signed[range[2] - 1]);
    }

    [Fact]
    public void OurSignature_IsCheckedByDotNetCms()
    {
        foreach (var certificate in new[] { Rsa, Ecdsa })
        {
            var signed = Signed(Unsigned(), certificate);
            var range = ByteRange(signed);
            var cms = new SignedCms(new ContentInfo(SignedBytes(signed, range)), detached: true);
            cms.Decode(Cms(signed, range));
            cms.CheckSignature(verifySignatureOnly: true);
            Assert.Equal(certificate.Thumbprint, cms.SignerInfos[0].Certificate?.Thumbprint);
        }
    }

    [Fact]
    public void SignatureMadeByDotNetCms_IsValidHere()
    {
        var signed = Signed(Unsigned(), Rsa);
        var range = ByteRange(signed);
        var cms = new SignedCms(new ContentInfo(SignedBytes(signed, range)), detached: true);
        cms.ComputeSignature(new CmsSigner(SubjectIdentifierType.SubjectKeyIdentifier, Rsa) { DigestAlgorithm = new Oid("2.16.840.1.101.3.4.2.3") });
        var hex = Encoding.ASCII.GetBytes(Convert.ToHexString(cms.Encode()));
        var room = (int)(range[2] - range[1] - 2);
        Assert.True(hex.Length <= room);
        var replaced = (byte[])signed.Clone();
        replaced.AsSpan((int)range[1] + 1, room).Fill((byte)'0');
        hex.CopyTo(replaced, (int)range[1] + 1);

        Assert.Equal(PdfSignatureStatus.Valid, Assert.Single(SignaturesOf(replaced)).Status);
    }

    [Fact]
    public void EcdsaSignature_IsValid()
    {
        var signature = Assert.Single(SignaturesOf(Signed(Unsigned(), Ecdsa, sample: "signe-ecdsa")));
        Assert.Equal(PdfSignatureStatus.Valid, signature.Status);
        Assert.Equal(Ecdsa.Thumbprint, signature.Certificate?.Thumbprint);
    }

    [Fact]
    public void ChangedByte_InTheSignedRange_IsModified()
    {
        var signed = Signed(Unsigned(), Rsa);
        var text = Encoding.Latin1.GetString(signed);
        var tampered = (byte[])signed.Clone();
        tampered[text.IndexOf("/MediaBox", StringComparison.Ordinal) + 1] = (byte)'m'; // Still a well-formed file.
        Assert.Equal(PdfSignatureStatus.Modified, Assert.Single(SignaturesOf(tampered)).Status);

        var range = ByteRange(signed);
        var badSignature = (byte[])signed.Clone();
        var last = (int)range[1] + (2 * Cms(signed, range).Length); // The last hex digit of the signature value.
        badSignature[last] = badSignature[last] == (byte)'0' ? (byte)'1' : (byte)'0';
        Assert.Equal(PdfSignatureStatus.InvalidSignature, Assert.Single(SignaturesOf(badSignature)).Status);

        var padded = (byte[])signed.Clone();
        padded[(int)range[2] - 2] = (byte)'1'; // In the zeros after the CMS, which are not part of it.
        Assert.Equal(PdfSignatureStatus.Valid, Assert.Single(SignaturesOf(padded)).Status);
    }

    [Fact]
    public void UpdateAfterSigning_LeavesTheSignatureValid_ButNotCovering()
    {
        var signed = Signed(Unsigned(), Rsa);
        using var document = PdfDocument.Open(signed);
        document.Info.Title = "Modifié après";
        using var output = new MemoryStream();
        document.Save(output, new PdfSaveOptions { Incremental = true });

        var signature = Assert.Single(SignaturesOf(output.ToArray()));
        Assert.Equal(PdfSignatureStatus.Valid, signature.Status);
        Assert.False(signature.CoversWholeDocument);
    }

    [Fact]
    public void SecondSignature_KeepsTheFirstValid()
    {
        var once = Signed(Unsigned(), Rsa);
        var twice = Signed(once, Ecdsa, new PdfSignatureOptions { Reason = "Contreseing" }, "signe-deux-fois");

        var signatures = SignaturesOf(twice);
        Assert.Equal(["Signature1", "Signature2"], signatures.Select(s => s.FieldName));
        Assert.All(signatures, s => Assert.Equal(PdfSignatureStatus.Valid, s.Status));
        Assert.Equal([false, true], signatures.Select(s => s.CoversWholeDocument));

        // Only the form, the field and the page's annotations change: readers flag a rewritten page tree or catalog.
        var update = Encoding.Latin1.GetString(twice, once.Length, twice.Length - once.Length);
        Assert.DoesNotContain("/Type /Pages", update, StringComparison.Ordinal);
        Assert.DoesNotContain("/Type /Catalog", update, StringComparison.Ordinal);
    }

    [Fact]
    public void VisibleField_IsAddedEmpty_ThenSignedByName()
    {
        var withField = Unsigned(document => document.Form.AddSignatureField(0, "signature", new PdfRectangle(72, 100, 272, 160)));
        using (var document = PdfDocument.Open(withField))
        {
            var field = Assert.Single(document.Form.Fields);
            Assert.Equal(PdfFieldKind.Signature, field.Kind);
            Assert.Empty(document.Signatures);
            // Acrobat fails when the signed field is clicked if its appearance has no /Resources.
            var widget = (PdfDictionary)document.Resolve(field.Widgets[0]);
            var normal = (PdfStream)document.Resolve(((PdfDictionary)document.Resolve(widget["AP"]))["N"]);
            Assert.IsType<PdfDictionary>(document.Resolve(normal.Dictionary["Resources"]));
        }

        var signed = Signed(withField, Rsa, new PdfSignatureOptions { FieldName = "signature" }, "signe-champ-visible");
        var signature = Assert.Single(SignaturesOf(signed));
        Assert.Equal(("signature", PdfSignatureStatus.Valid), (signature.FieldName, signature.Status));

        using var reread = PdfDocument.Open(signed);
        Assert.Equal(3, (reread.Resolve(reread.Resolve(reread.Catalog["AcroForm"]) is PdfDictionary form ? form["SigFlags"] : null) as PdfNumber)?.Value);
        Assert.Throws<ArgumentException>(() => reread.Sign(new MemoryStream(), Rsa, new PdfSignatureOptions { FieldName = "signature" }));
    }

    [Fact]
    public void FileWithCrossReferenceStream_IsSigned()
    {
        var compact = Unsigned(options: new PdfSaveOptions { ObjectStreams = PdfObjectStreams.Always });
        Assert.Equal(PdfSignatureStatus.Valid, Assert.Single(SignaturesOf(Signed(compact, Rsa, sample: "signe-flux-xref"))).Status);
    }

    [Fact]
    public void FormFixture_IsSigned_AndItsFieldsKept()
    {
        var fixture = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "latex-form.pdf"));
        var signed = Signed(fixture, Rsa, sample: "signe-formulaire");

        Assert.Equal(PdfSignatureStatus.Valid, Assert.Single(SignaturesOf(signed)).Status);
        using var document = PdfDocument.Open(signed);
        Assert.Contains(document.Form.Fields, field => field.Name == "personne.nom");
    }

    [Fact]
    public void CertificateWithoutPrivateKey_IsRefused_AndNothingWritten()
    {
        using var publicOnly = X509CertificateLoader.LoadCertificate(Rsa.RawData);
        using var document = PdfDocument.Open(Unsigned());
        using var output = new MemoryStream();

        Assert.Throws<ArgumentException>(() => document.Sign(output, publicOnly));
        Assert.Equal(0, output.Length);
        Assert.Empty(document.Form.Fields);
    }

    [Fact]
    public void LongIssuerName_GetsRoomForItsCms()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest(new X500DistinguishedName("CN=Test, O=" + new string('x', 4000)), key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var now = DateTimeOffset.UtcNow;
        using var certificate = request.CreateSelfSigned(now.AddDays(-1), now.AddYears(1));

        Assert.Equal(PdfSignatureStatus.Valid, Assert.Single(SignaturesOf(Signed(Unsigned(), certificate))).Status);
    }

    [Fact]
    public void Sha1Digest_IsUnsupported()
    {
        var signed = Signed(Unsigned(), Rsa);
        var range = ByteRange(signed);
        var cms = new SignedCms(new ContentInfo(SignedBytes(signed, range)), detached: true);
        cms.ComputeSignature(new CmsSigner(Rsa) { DigestAlgorithm = new Oid("1.3.14.3.2.26") });
        var hex = Encoding.ASCII.GetBytes(Convert.ToHexString(cms.Encode()));
        var replaced = (byte[])signed.Clone();
        replaced.AsSpan((int)range[1] + 1, (int)(range[2] - range[1] - 2)).Fill((byte)'0');
        hex.CopyTo(replaced, (int)range[1] + 1);

        Assert.Equal(PdfSignatureStatus.Unsupported, Assert.Single(SignaturesOf(replaced)).Status);
    }

    [Fact]
    public void ByteRange_ThatLeavesOutAnotherString_IsMalformed()
    {
        // The /ID string of the trailer is hexadecimal too: a range around it leaves the real /Contents signed.
        var signed = Signed(Unsigned(), Rsa);
        var text = Encoding.Latin1.GetString(signed);
        var id = text.LastIndexOf("/ID [<", StringComparison.Ordinal) + 5;
        var idEnd = text.IndexOf('>', id) + 1;
        var range = ByteRange(signed);
        var shifted = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"[0 {id} {idEnd} {signed.Length - idEnd}]");
        var at = text.LastIndexOf("/ByteRange ", StringComparison.Ordinal) + 11;
        var width = text.IndexOf("/Contents", at, StringComparison.Ordinal) - at - 1;
        var tampered = (byte[])signed.Clone();
        Encoding.ASCII.GetBytes(shifted.PadRight(width)).CopyTo(tampered, at);

        Assert.True(range[1] < id);
        Assert.Equal(PdfSignatureStatus.Malformed, Assert.Single(SignaturesOf(tampered)).Status);
    }

    [Fact]
    public void UnknownSubFilter_IsUnsupported()
    {
        var signed = Signed(Unsigned(), Rsa);
        var text = Encoding.Latin1.GetString(signed);
        var replaced = Encoding.Latin1.GetBytes(text.Replace("/adbe.pkcs7.detached", "/adbe.pkcs7.sha1\n   ", StringComparison.Ordinal));
        Assert.Equal(PdfSignatureStatus.Unsupported, Assert.Single(SignaturesOf(replaced)).Status);
    }

    [Theory]
    [InlineData("aes-256-r6.pdf", "owner")]
    [InlineData("aes-128.pdf", "owner")]
    [InlineData("rc4-128.pdf", "owner")]
    public void AnEncryptedDocument_IsSigned_WithItsContentsInClear(string fixture, string password)
    {
        using var document = PdfDocument.Open(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Encrypted", fixture), new PdfOpenOptions { Password = password });
        using var output = new MemoryStream();
        document.Sign(output, Rsa, new PdfSignatureOptions { Reason = "Accord" });
        var signed = output.ToArray();

        using var reread = PdfDocument.Open(signed, new PdfOpenOptions { Password = password });
        var signature = Assert.Single(reread.Signatures);
        Assert.Equal(PdfSignatureStatus.Valid, signature.Status);
        Assert.Equal("Accord", signature.Reason);
        Assert.Contains("Facture", reread.ExtractText(), StringComparison.Ordinal);

        // The CMS is readable in the file's bytes: /Contents was not encrypted.
        var range = ByteRange(signed);
        var hex = System.Text.Encoding.ASCII.GetString(signed, (int)range[1] + 1, 8);
        Assert.StartsWith("3082", hex, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AVisibleSignature_HasAnAppearanceInItsRectangle()
    {
        var signed = Signed(Unsigned(), Rsa, new PdfSignatureOptions
        {
            Rectangle = new PdfRectangle(350, 50, 550, 110),
            Reason = "Accord",
            Location = "Lyon",
        }, "visible");

        using var reread = PdfDocument.Open(signed);
        Assert.Equal(PdfSignatureStatus.Valid, Assert.Single(reread.Signatures).Status);
        var field = Assert.Single(reread.Form.Fields);
        var widget = Assert.IsType<PdfDictionary>(reread.Resolve(field.Widgets[0]));
        Assert.Equal([350.0, 50.0, 550.0, 110.0], Assert.IsType<PdfArray>(widget["Rect"]).Select(n => ((PdfNumber)n).Value));
        var appearance = Assert.IsType<PdfStream>(reread.Resolve(Assert.IsType<PdfDictionary>(widget["AP"])["N"]));
        Assert.Contains("Tj", System.Text.Encoding.ASCII.GetString(appearance.GetData()), StringComparison.Ordinal);
        Assert.Contains("Digitally signed by", reread.ExtractText(), StringComparison.Ordinal);
        Assert.Contains("Reason: Accord", reread.ExtractText(), StringComparison.Ordinal);
    }

    [Fact]
    public void AnEmptyFieldWithARectangle_ShowsTheGivenText_WhenSigned()
    {
        var file = Unsigned(document => document.Form.AddSignatureField(0, "Client", new PdfRectangle(72, 72, 272, 132)));
        var signed = Signed(file, Rsa, new PdfSignatureOptions { FieldName = "Client", Text = "Bon pour accord" });

        using var reread = PdfDocument.Open(signed);
        Assert.Equal(PdfSignatureStatus.Valid, Assert.Single(reread.Signatures).Status);
        Assert.Contains("Bon pour accord", reread.ExtractText(), StringComparison.Ordinal);
    }
}
