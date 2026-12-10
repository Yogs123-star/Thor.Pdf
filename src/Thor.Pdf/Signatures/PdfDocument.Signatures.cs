// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Thor.Pdf.Forms;
using Thor.Pdf.Model;
using Thor.Pdf.Signatures;

namespace Thor.Pdf.Document;

public sealed partial class PdfDocument
{
    private const int ByteRangePlaceholder = 1_000_000_000;

    /// <summary>Bytes kept in /Contents for a time stamp token: the token, the authority's certificates and some to spare.</summary>
    private const int TimestampRoom = 16_384;

    /// <summary>
    /// Signs the document (ISO 32000-1, 12.8): writes the opened file unchanged, then an incremental update holding the
    /// edits made so far and a signature, a detached CMS (<c>/adbe.pkcs7.detached</c>, SHA-256, RSA PKCS #1 v1.5 or
    /// PSS, or ECDSA) over every byte of the result but the signature itself (<c>/ByteRange</c>). The field is
    /// <see cref="PdfSignatureOptions.FieldName"/>, a visible one added at <see cref="PdfSignatureOptions.Rectangle"/>, or an
    /// invisible one added to the first page; a field with a rectangle gets an appearance showing
    /// <see cref="PdfSignatureOptions.Text"/>. An encrypted document is signed with its own encryption, the signature's
    /// <c>/Contents</c> left in clear as the standard asks. The CMS holds the signer's certificate and
    /// <see cref="PdfSignatureOptions.Chain"/>, and a time stamp from <see cref="PdfSignatureOptions.TimestampServer"/>
    /// when given; revocation data is added after signing by <see cref="AddValidationData"/>. Sign last: later edits go in later updates,
    /// which leave this signature valid but not covering the whole file. The document in memory holds the signed field
    /// with an empty signature: open the written file to go on. When signing fails, the field is left without a
    /// signature (an invisible field added for it stays, empty).
    /// </summary>
    /// <param name="stream">A writable stream; the file is written from its current position, all at once.</param>
    /// <param name="certificate">The signer's certificate, with its RSA or ECDSA private key.</param>
    /// <param name="options">The field and what the signature dictionary says; null for <see cref="PdfSignatureOptions.Default"/>.</param>
    /// <exception cref="ArgumentException">
    /// The certificate has no RSA or ECDSA private key; or the field named is not an empty signature field.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The document was redacted, or was repaired when it was opened (see
    /// <see cref="PdfSaveOptions.Incremental"/>); or a certification is asked for a document already signed or
    /// certified. Nothing is written then.
    /// </exception>
    /// <exception cref="PdfException">The time stamp authority cannot be reached, refuses, or answers wrongly. Nothing is written then.</exception>
    /// <exception cref="ObjectDisposedException">The document was disposed.</exception>
    public void Sign(Stream stream, X509Certificate2 certificate, PdfSignatureOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(certificate);
        ThrowIfDisposed();
        options ??= PdfSignatureOptions.Default;
        if (!Cms.CanSign(certificate))
        {
            throw new ArgumentException("The certificate has no RSA or ECDSA private key.", nameof(certificate));
        }

        if (options.Certification is { } level && !Enum.IsDefined(level))
        {
            throw new ArgumentOutOfRangeException(nameof(options), level, "Unknown certification level.");
        }

        if (_redacted || Reader.WasRecovered)
        {
            throw new InvalidOperationException("The document was redacted or repaired: it cannot be updated incrementally, so it cannot be signed. Save it whole, open the file and sign that.");
        }

        if (options.Certification is not null && (Signatures.Count > 0 || Resolve(Catalog["Perms"]) is PdfDictionary { Count: > 0 }))
        {
            throw new InvalidOperationException("A certification signature is the first signature of a document: this one is already signed or certified.");
        }

        // A trial signature, before anything changes: a key that cannot sign (a cancelled PIN…) fails here. Its size,
        // plus room for an ECDSA signature a few bytes longer and for a time stamp token, is the room kept in /Contents.
        var contentsSize = Cms.Sign(new byte[32], certificate, options.Chain, options.RsaPss).Length + 64
            + (options.TimestampServer is null && options.TimestampTransport is null ? 0 : TimestampRoom);
        var signature = new PdfDictionary
        {
            ["Type"] = new PdfName("Sig"),
            ["Filter"] = new PdfName("Adobe.PPKLite"),
            ["SubFilter"] = new PdfName("adbe.pkcs7.detached"),
            ["ByteRange"] = new PdfArray([new PdfNumber(0), new PdfNumber(ByteRangePlaceholder), new PdfNumber(ByteRangePlaceholder), new PdfNumber(ByteRangePlaceholder)]),
            ["Contents"] = new PdfString(new byte[contentsSize], isHex: true),
            ["M"] = new PdfString(PdfDate.Format(options.SigningTime ?? DateTimeOffset.Now)),
        };
        AddText(signature, "Name", options.Name);
        AddText(signature, "Reason", options.Reason);
        AddText(signature, "Location", options.Location);
        AddText(signature, "ContactInfo", options.ContactInfo);
        if (options.Certification is { } certification)
        {
            signature["Reference"] = new PdfArray([new PdfDictionary
            {
                ["Type"] = new PdfName("SigRef"),
                ["TransformMethod"] = new PdfName("DocMDP"),
                ["TransformParams"] = new PdfDictionary
                {
                    ["Type"] = new PdfName("TransformParams"),
                    ["P"] = new PdfNumber((int)certification),
                    ["V"] = new PdfName("1.2"),
                },
            }]);
        }

        PdfFormField? field = null;
        try
        {
            lock (_editsSync)
            {
                field = Form.SignatureField(options.FieldName, options.Rectangle is { } area ? (options.PageIndex, area) : null);
                DrawSignatureAppearance(field, options, certificate);
                var signatureReference = AddObject(signature);
                field.Dictionary["V"] = signatureReference;
                if (options.Certification is not null)
                {
                    Catalog["Perms"] = new PdfDictionary { ["DocMDP"] = signatureReference };
                }

                using var buffer = new MemoryStream();
                WriteTo(buffer, new PdfSaveOptions { Incremental = true });
                stream.Write(Signed(buffer.ToArray(), contentsSize, certificate, options));
            }
        }
        catch
        {
            // The field stays, empty again, so that a later save or signature does not carry a half-made one. The
            // signature dictionary, added already, is left without its placeholders: a later signature looks for its own once.
            field?.Dictionary.Remove("V");
            signature.Remove("ByteRange");
            signature.Remove("Contents");
            if (options.Certification is not null)
            {
                Catalog.Remove("Perms");
            }

            throw;
        }
    }

    /// <summary>
    /// Adds validation data to the document security store (<c>/DSS</c>, ISO 32000-2, 12.8.4.3), so that the signatures
    /// can be checked long after signing (PAdES LTV): the certificates of their chains, and the revocation data (CRLs,
    /// OCSP responses) of those certificates, each as stored by its authority (fetch a CRL from the certificate's CRL
    /// distribution point). What the store already holds is not added twice. Save with
    /// <see cref="PdfSaveOptions.Incremental"/> afterwards, so that the signatures stay valid.
    /// </summary>
    /// <param name="certificates">Certificates to add; null for none.</param>
    /// <param name="crls">DER certificate revocation lists to add; null for none.</param>
    /// <param name="ocspResponses">DER OCSP responses to add; null for none.</param>
    /// <exception cref="ArgumentException">A CRL or OCSP response is empty or not a DER sequence, or an item is null.</exception>
    /// <exception cref="ObjectDisposedException">The document was disposed.</exception>
    public void AddValidationData(IEnumerable<X509Certificate2>? certificates = null, IEnumerable<byte[]>? crls = null, IEnumerable<byte[]>? ocspResponses = null)
    {
        ThrowIfDisposed();
        var certificateData = (certificates ?? []).Select(c => (c ?? throw new ArgumentException("A certificate is null.", nameof(certificates))).RawData).ToList();
        var crlData = Der(crls, nameof(crls));
        var ocspData = Der(ocspResponses, nameof(ocspResponses));
        lock (_editsSync)
        {
            if (Resolve(Catalog["DSS"]) is not PdfDictionary store)
            {
                store = new PdfDictionary { ["Type"] = new PdfName("DSS") };
                Catalog["DSS"] = AddObject(store);
            }

            AddToStore(store, "Certs", certificateData);
            AddToStore(store, "CRLs", crlData);
            AddToStore(store, "OCSPs", ocspData);
        }
    }

    private static List<byte[]> Der(IEnumerable<byte[]>? items, string paramName) =>
        [.. (items ?? []).Select(item => item is { Length: > 1 } && item[0] == 0x30 ? item : throw new ArgumentException("Revocation data is a DER sequence.", paramName))];

    /// <summary>Adds a stream for each of <paramref name="items"/> the array <paramref name="key"/> of the store does not hold yet.</summary>
    private void AddToStore(PdfDictionary store, string key, List<byte[]> items)
    {
        if (items.Count == 0)
        {
            return;
        }

        if (Resolve(store[key]) is not PdfArray array)
        {
            store[key] = array = [];
        }

        var held = array.Select(Resolve).OfType<PdfStream>().Select(stream => Convert.ToHexString(SHA256.HashData(stream.GetData()))).ToHashSet(StringComparer.Ordinal);
        foreach (var item in items)
        {
            if (held.Add(Convert.ToHexString(SHA256.HashData(item))))
            {
                var stream = new PdfStream();
                stream.SetData(item, CompressionLevel);
                array.Add(AddObject(stream));
            }
        }
    }

    /// <summary>Gives each widget of <paramref name="field"/> with a rectangle an appearance: a border and the signature's text.</summary>
    private void DrawSignatureAppearance(PdfFormField field, PdfSignatureOptions options, X509Certificate2 certificate)
    {
        var font = options.Font ?? Drawing.PdfStandardFont.Helvetica;
        var text = options.Text ?? string.Join('\n', new[]
        {
            "Digitally signed by " + (options.Name ?? certificate.GetNameInfo(X509NameType.SimpleName, forIssuer: false)),
            "Date: " + (options.SigningTime ?? DateTimeOffset.Now).ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture),
            options.Reason is { } reason ? "Reason: " + reason : null,
            options.Location is { } location ? "Location: " + location : null,
        }.OfType<string>());
        foreach (var widgetReference in field.Widgets)
        {
            if (Resolve(widgetReference) is not PdfDictionary widget || Forms.FieldAppearance.Rectangle(this, widget) is not { Width: > 8, Height: > 8 } box)
            {
                continue;
            }

            var (w, h) = (box.Width, box.Height);
            var size = 10.0;
            while (size > 3 && font.BreakLines(text, size, w - 8).Count * size * 1.15 > h - 6)
            {
                size -= 0.5;
            }

            var stream = new PdfStream();
            stream.Dictionary["Type"] = new PdfName("XObject");
            stream.Dictionary["Subtype"] = new PdfName("Form");
            stream.Dictionary["BBox"] = new PdfArray([new PdfNumber(0), new PdfNumber(0), new PdfNumber(w), new PdfNumber(h)]);
            using (var canvas = new Drawing.PdfCanvas(this, stream))
            {
                canvas.SetStrokeColor(Drawing.PdfColor.Gray(0)).SetLineWidth(1).Rectangle(0.5, 0.5, w - 1, h - 1).Stroke();
                canvas.SetFillColor(Drawing.PdfColor.Gray(0)).DrawParagraph(text, font, size, 4, h - 3, w - 8, lineSpacing: 1.15);
            }

            widget["AP"] = new PdfDictionary { ["N"] = AddObject(stream) };
        }
    }

    /// <summary>
    /// <paramref name="file"/> with its signature placeholders filled: the /ByteRange around /Contents, then the CMS
    /// over the bytes it lists.
    /// </summary>
    private byte[] Signed(byte[] file, int contentsSize, X509Certificate2 certificate, PdfSignatureOptions options)
    {
        var original = Reader.Data.Length;
        var placeholder = Encoding.ASCII.GetBytes(string.Create(CultureInfo.InvariantCulture, $"[0 {ByteRangePlaceholder} {ByteRangePlaceholder} {ByteRangePlaceholder}]"));
        var byteRange = Single(file, original, placeholder);
        var contents = Single(file, original, Encoding.ASCII.GetBytes("<" + new string('0', 2 * contentsSize) + ">"));
        var gapEnd = contents + (2 * contentsSize) + 2;
        var range = string.Create(CultureInfo.InvariantCulture, $"[0 {contents} {gapEnd} {file.Length - gapEnd}]");
        if (range.Length > placeholder.Length)
        {
            throw new InvalidOperationException("The file is too large to be signed here.");
        }

        Encoding.ASCII.GetBytes(range.PadRight(placeholder.Length)).CopyTo(file, byteRange);

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(file.AsSpan(0, contents));
        hash.AppendData(file.AsSpan(gapEnd));
        var digest = hash.GetHashAndReset();
        var stamp = options.TimestampServer is null && options.TimestampTransport is null ? null : (Func<byte[], byte[]>)(value => TimestampAuthority.Stamp(value, options));
        var cms = Cms.Sign(digest, certificate, options.Chain, options.RsaPss, stamp);
        if (cms.Length > contentsSize)
        {
            throw new InvalidOperationException("The signature is larger than the room kept for it.");
        }

        Encoding.ASCII.GetBytes(Convert.ToHexString(cms)).CopyTo(file, contents + 1);
        return file;
    }

    /// <summary>
    /// The signatures of the opened file, each checked against the file's bytes: the signed fields of the form, in field
    /// order. Edits made since opening are not seen; whether a signer is trusted is not checked (see <see cref="PdfSignature"/>).
    /// </summary>
    /// <exception cref="PdfException">An object of the form cannot be read.</exception>
    /// <exception cref="InvalidOperationException">The catalog is not a dictionary.</exception>
    /// <exception cref="ObjectDisposedException">The document was disposed.</exception>
    public IReadOnlyList<PdfSignature> Signatures =>
        [.. Form.Fields
            .Where(f => f.Kind == PdfFieldKind.Signature)
            .Select(f => (f.Name, Value: f.Inherited("V") as PdfDictionary))
            .Where(signed => signed.Value is not null)
            .Select(signed => Check(signed.Name, signed.Value!))];

    private PdfSignature Check(string name, PdfDictionary signature)
    {
        var subFilter = (Resolve(signature["SubFilter"]) as PdfName)?.Value;
        var (status, certificate, whole, timestamp) = subFilter is "adbe.pkcs7.detached" or "ETSI.CAdES.detached"
            ? CheckBytes(signature)
            : (PdfSignatureStatus.Unsupported, null, false, null);
        return new PdfSignature(name, status, certificate, whole)
        {
            Timestamp = timestamp,
            Certification = CertificationOf(signature),
            Name = TextOf(signature, "Name"),
            Reason = TextOf(signature, "Reason"),
            Location = TextOf(signature, "Location"),
            SigningTime = TextOf(signature, "M") is { } time ? PdfDate.Parse(time) : null,
            SubFilter = subFilter,
        };
    }

    /// <summary>
    /// Checks a <c>/ByteRange</c> of two runs, from the start of the file and around one hexadecimal string, which is
    /// the CMS; then the CMS over the two runs.
    /// </summary>
    private (PdfSignatureStatus, X509Certificate2?, bool, DateTimeOffset?) CheckBytes(PdfDictionary signature)
    {
        var data = Reader.Data.Span;
        if (Resolve(signature["ByteRange"]) is not PdfArray { Count: 4 } array
            || array.Select(Resolve).OfType<PdfNumber>().Select(n => n.Value).ToArray() is not [0, var first, var second, var length]
            || first < 1 || second <= first + 1 || length < 0 || second + length > data.Length
            || first != Math.Floor(first) || second != Math.Floor(second) || length != Math.Floor(length)
            || data[(int)first] != '<' || data[(int)second - 1] != '>')
        {
            return (PdfSignatureStatus.Malformed, null, false, null);
        }

        int start = (int)first, end = (int)second, count = (int)length;
        byte[] cms;
        try
        {
            cms = Convert.FromHexString(Encoding.ASCII.GetString(data[(start + 1)..(end - 1)]).Trim());
        }
        catch (FormatException)
        {
            return (PdfSignatureStatus.Malformed, null, false, null);
        }

        // The bytes left out must be the dictionary's own /Contents, not some other string a shifted range points at.
        if (Resolve(signature["Contents"]) is not PdfString own || !own.Bytes.SequenceEqual(cms))
        {
            return (PdfSignatureStatus.Malformed, null, false, null);
        }

        var file = Reader.Data;
        var (status, certificate, timestamp) = Cms.Verify(cms, hash =>
        {
            using var digest = IncrementalHash.CreateHash(hash);
            digest.AppendData(file.Span[..start]);
            digest.AppendData(file.Span.Slice(end, count));
            return digest.GetHashAndReset();
        });
        return (status, certificate, end + count == data.Length, timestamp);
    }

    /// <summary>The DocMDP level of the <c>/Reference</c> of <paramref name="signature"/>; null when it has none.</summary>
    private PdfCertification? CertificationOf(PdfDictionary signature)
    {
        if (Resolve(signature["Reference"]) is not PdfArray references)
        {
            return null;
        }

        foreach (var entry in references)
        {
            if (Resolve(entry) is PdfDictionary reference && Resolve(reference["TransformMethod"]) is PdfName { Value: "DocMDP" })
            {
                // P defaults to 2 (ISO 32000-1, table 254).
                var level = Resolve(reference["TransformParams"]) is PdfDictionary parameters && Resolve(parameters["P"]) is PdfNumber p ? p.Value : 2;
                return level is 1 or 2 or 3 ? (PdfCertification)(int)level : null;
            }
        }

        return null;
    }

    private string? TextOf(PdfDictionary dictionary, string key) => (Resolve(dictionary[key]) as PdfString)?.Text;

    private static void AddText(PdfDictionary dictionary, string key, string? value)
    {
        if (value is not null)
        {
            dictionary[key] = new PdfString(value);
        }
    }

    /// <summary>Where <paramref name="pattern"/> is in <paramref name="file"/> after <paramref name="from"/>, where it must be once.</summary>
    private static int Single(byte[] file, int from, byte[] pattern)
    {
        var tail = file.AsSpan(from);
        var at = tail.IndexOf(pattern);
        if (at < 0 || tail[(at + 1)..].IndexOf(pattern) >= 0)
        {
            throw new InvalidOperationException("The signature's placeholder was not written once.");
        }

        return from + at;
    }
}
