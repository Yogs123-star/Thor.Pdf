// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using Thor.Pdf.Geometry;
using Thor.Pdf.Model;

namespace Thor.Pdf.Forms;

/// <summary>Signature fields (ISO 32000-1, 12.7.4.5).</summary>
public sealed partial class PdfForm
{
    /// <summary>
    /// Adds an empty signature field to a page: a white box with a black border, where
    /// <see cref="Document.PdfDocument.Sign"/> (with <see cref="Signatures.PdfSignatureOptions.FieldName"/>) or a reader puts
    /// a signature. See <see cref="AddTextField"/> for the form and the checks.
    /// </summary>
    /// <param name="pageIndex">The page's place, from 0.</param>
    /// <param name="name">The field's full name, that no field of the form has; a dotted name such as <c>client.nom</c> puts the field under its parent fields, made when the form has none.</param>
    /// <param name="rectangle">Where the field is on the page.</param>
    /// <returns>The new field.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="pageIndex"/> is out of range.</exception>
    /// <exception cref="ArgumentException">The name or one of its dotted parts is empty, or the name is taken (by a field, its parent or its kid); or the rectangle is empty or not finite.</exception>
    public PdfFormField AddSignatureField(int pageIndex, string name, PdfRectangle rectangle) =>
        Create(pageIndex, name, Field("Sig", 0, TextAppearance), [rectangle], created => created.DrawEmpty(null));

    /// <summary>
    /// The empty signature field named <paramref name="name"/>, or a new invisible one on the first page of that name (or
    /// of the first free name <c>SignatureN</c>); the form is marked as holding signatures, in an append-only file
    /// (<c>/SigFlags 3</c>).
    /// </summary>
    /// <param name="name">The field's name; null for the first free <c>SignatureN</c>.</param>
    /// <param name="visible">Where a new field shows; null for an invisible one on the first page.</param>
    /// <exception cref="ArgumentException">The field of that name is not a signature field, or is already signed.</exception>
    internal PdfFormField SignatureField(string? name, (int PageIndex, PdfRectangle Rectangle)? visible = null)
    {
        var fields = Fields;
        if (name is not null && fields.FirstOrDefault(field => field.Name == name) is { } existing)
        {
            if (existing.Kind != PdfFieldKind.Signature || existing.Inherited("V") is PdfDictionary)
            {
                throw new ArgumentException($"The field {name} is not an empty signature field.", nameof(name));
            }

            AcroForm!["SigFlags"] = new PdfNumber(3);
            return existing;
        }

        name ??= Enumerable.Range(1, fields.Count + 1)
            .Select(i => string.Create(CultureInfo.InvariantCulture, $"Signature{i}"))
            .First(candidate => !fields.Any(field => field.Name == candidate || field.Name.StartsWith(candidate + ".", StringComparison.Ordinal)));
        var created = visible is { } place
            ? Create(place.PageIndex, name, new PdfDictionary { ["FT"] = new PdfName("Sig") }, [place.Rectangle], _ => { })
            : Create(0, name, new PdfDictionary { ["FT"] = new PdfName("Sig") }, [new PdfRectangle(0, 0, 0, 0)], _ => { }, invisible: true);
        AcroForm!["SigFlags"] = new PdfNumber(3);
        return created;
    }
}
