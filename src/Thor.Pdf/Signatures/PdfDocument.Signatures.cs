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

    /// <summary>
    /// Signs the document (ISO 32000-1, 12.8): writes the opened file unchanged, then an incremental update holding the
    /// edits made so far and a signature, a detached CMS (<c>/adbe.pkcs7.detached</c>, SHA-256, RSA PKCS #1 v1.5 or
    /// ECDSA) over every byte of the result but the signature itself (<c>/ByteRange</c>). The field is
    /// <see cref="PdfSignatureOptions.FieldName"/>, a visible one added at <see cref="PdfSignatureOptions.Rectangle"/>, or an
    /// invisible one added to the first page; a field with a rectangle gets an appearance showing
    /// <see cref="PdfSignatureOptions.Text"/>. An encrypted document is signed with its own encryption, the signature's
    /// <c>/Contents</c> left in clear as the standard asks. Only the signer's
    /// certificate goes in the CMS, without time stamp or revocation data. Sign last: later edits go in later updates,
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
    /// <see cref="PdfSaveOptions.Incremental"/>). Nothing is written then.
    /// </exception>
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

        if (_redacted || Reader.WasRecovered)
        {
            throw new InvalidOperationException("The document was redacted or repaired: it cannot be updated incrementally, so it cannot be signed. Save it whole, open the file and sign that.");
        }

        // A trial signature, before anything changes: a key that cannot sign (a cancelled PIN…) fails here. Its size,
        // plus room for an ECDSA signature a few bytes longer, is the room kept in /Contents.
        var contentsSize = Cms.Sign(new byte[32], certificate).Length + 64;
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

        PdfFormField? field = null;
        try
        {
            lock (_editsSync)
            {
                field = Form.SignatureField(options.FieldName, options.Rectangle is { } area ? (options.PageIndex, area) : null);
                DrawSignatureAppearance(field, options, certificate);
                field.Dictionary["V"] = AddObject(signature);
                using var buffer = new MemoryStream();
                WriteTo(buffer, new PdfSaveOptions { Incremental = true });
                stream.Write(Signed(buffer.ToArray(), contentsSize, certificate));
            }
        }
        catch
        {
            // The field stays, empty again, so that a later save or signature does not carry a half-made one.
            field?.Dictionary.Remove("V");
            throw;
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
    private byte[] Signed(byte[] file, int contentsSize, X509Certificate2 certificate)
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
        var cms = Cms.Sign(digest, certificate);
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
        var (status, certificate, whole) = subFilter is "adbe.pkcs7.detached" or "ETSI.CAdES.detached"
            ? CheckBytes(signature)
            : (PdfSignatureStatus.Unsupported, null, false);
        return new PdfSignature(name, status, certificate, whole)
        {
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
    private (PdfSignatureStatus, X509Certificate2?, bool) CheckBytes(PdfDictionary signature)
    {
        var data = Reader.Data.Span;
        if (Resolve(signature["ByteRange"]) is not PdfArray { Count: 4 } array
            || array.Select(Resolve).OfType<PdfNumber>().Select(n => n.Value).ToArray() is not [0, var first, var second, var length]
            || first < 1 || second <= first + 1 || length < 0 || second + length > data.Length
            || first != Math.Floor(first) || second != Math.Floor(second) || length != Math.Floor(length)
            || data[(int)first] != '<' || data[(int)second - 1] != '>')
        {
            return (PdfSignatureStatus.Malformed, null, false);
        }

        int start = (int)first, end = (int)second, count = (int)length;
        byte[] cms;
        try
        {
            cms = Convert.FromHexString(Encoding.ASCII.GetString(data[(start + 1)..(end - 1)]).Trim());
        }
        catch (FormatException)
        {
            return (PdfSignatureStatus.Malformed, null, false);
        }

        // The bytes left out must be the dictionary's own /Contents, not some other string a shifted range points at.
        if (Resolve(signature["Contents"]) is not PdfString own || !own.Bytes.SequenceEqual(cms))
        {
            return (PdfSignatureStatus.Malformed, null, false);
        }

        var file = Reader.Data;
        var (status, certificate) = Cms.Verify(cms, hash =>
        {
            using var digest = IncrementalHash.CreateHash(hash);
            digest.AppendData(file.Span[..start]);
            digest.AppendData(file.Span.Slice(end, count));
            return digest.GetHashAndReset();
        });
        return (status, certificate, end + count == data.Length);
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
