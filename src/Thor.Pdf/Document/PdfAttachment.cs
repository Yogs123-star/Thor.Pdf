// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Thor.Pdf.Model;

namespace Thor.Pdf.Document;

/// <summary>How an embedded file relates to the document (ISO 32000-2, 14.13, <c>/AFRelationship</c>).</summary>
public enum PdfAttachmentRelationship
{
    /// <summary>Not said, or a value this library does not name.</summary>
    Unspecified,

    /// <summary>The original the document was made from.</summary>
    Source,

    /// <summary>Data the document shows, such as the values behind a table or a chart.</summary>
    Data,

    /// <summary>Another form of the document's content, such as the XML of a Factur-X or ZUGFeRD invoice.</summary>
    Alternative,

    /// <summary>A file that completes the document.</summary>
    Supplement,
}

/// <summary>A file embedded in a document, listed by <see cref="PdfDocument.Attachments"/>.</summary>
public sealed class PdfAttachment
{
    private readonly PdfDocument _document;
    private readonly PdfDictionary _specification;

    internal PdfAttachment(PdfDocument document, string name, PdfDictionary specification)
    {
        _document = document;
        _specification = specification;
        Name = name;
        Description = (document.Resolve(specification["Desc"]) as PdfString)?.Text;
        Relationship = (specification["AFRelationship"] as PdfName)?.Value switch
        {
            "Source" => PdfAttachmentRelationship.Source,
            "Data" => PdfAttachmentRelationship.Data,
            "Alternative" => PdfAttachmentRelationship.Alternative,
            "Supplement" => PdfAttachmentRelationship.Supplement,
            _ => PdfAttachmentRelationship.Unspecified,
        };
        MimeType = (EmbeddedFile()?.Dictionary["Subtype"] as PdfName)?.Value;
    }

    /// <summary>The name the document lists the file under.</summary>
    public string Name { get; }

    /// <summary>The MIME type (<c>/Subtype</c> of the embedded file), or null when the file does not give one.</summary>
    public string? MimeType { get; }

    /// <summary>The description (<c>/Desc</c>), or null.</summary>
    public string? Description { get; }

    /// <summary>How the file relates to the document.</summary>
    public PdfAttachmentRelationship Relationship { get; }

    /// <summary>The file's content, decoded.</summary>
    /// <returns>The bytes, empty when the specification holds no embedded file.</returns>
    /// <exception cref="PdfException">The embedded file cannot be decoded.</exception>
    public byte[] GetData() => EmbeddedFile()?.GetData() ?? [];

    /// <summary>The embedded file stream: the <c>/UF</c> entry of <c>/EF</c>, else its <c>/F</c>.</summary>
    private PdfStream? EmbeddedFile() =>
        _document.Resolve(_specification["EF"]) is PdfDictionary files
            ? (_document.Resolve(files["UF"]) as PdfStream ?? _document.Resolve(files["F"]) as PdfStream)
            : null;
}
