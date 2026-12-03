// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using Thor.Pdf.Model;

namespace Thor.Pdf.Document;

/// <summary>
/// The document information (ISO 32000-1, 14.3.3) kept in step with the XMP metadata of the catalog (14.3.2).
/// A value is read from the document information dictionary, else from the XMP packet. Setting a value writes it in the
/// dictionary, made when the document has none, and in the XMP packet when the document has one; null removes it from
/// both. No date is set by itself on save: set <see cref="ModificationDate"/> when it should change.
/// </summary>
/// <remarks>
/// The XMP packet is changed only when it is well-formed XML with an <c>rdf:RDF</c> element; it is stored again without
/// compression, so that tools that do not read PDF can find it, and the other languages of a title or subject are kept.
/// Members are not thread-safe with changes made to the same objects through <see cref="PdfDocument.GetObject"/>.
/// </remarks>
public sealed class PdfDocumentInfo
{
    private static readonly XmpProperty TitleXmp = new(XmpProperty.DublinCore, "dc", "title", XmpKind.Alternative);
    private static readonly XmpProperty AuthorXmp = new(XmpProperty.DublinCore, "dc", "creator", XmpKind.Sequence);
    private static readonly XmpProperty SubjectXmp = new(XmpProperty.DublinCore, "dc", "description", XmpKind.Alternative);
    private static readonly XmpProperty KeywordsXmp = new(XmpProperty.Pdf, "pdf", "Keywords", XmpKind.Text);
    private static readonly XmpProperty CreatorXmp = new(XmpProperty.Basic, "xmp", "CreatorTool", XmpKind.Text);
    private static readonly XmpProperty ProducerXmp = new(XmpProperty.Pdf, "pdf", "Producer", XmpKind.Text);
    private static readonly XmpProperty CreationDateXmp = new(XmpProperty.Basic, "xmp", "CreateDate", XmpKind.Date);
    private static readonly XmpProperty ModificationDateXmp = new(XmpProperty.Basic, "xmp", "ModifyDate", XmpKind.Date);

    private readonly PdfDocument _document;

    internal PdfDocumentInfo(PdfDocument document) => _document = document;

    /// <summary>The title: /Title, or <c>dc:title</c>.</summary>
    /// <exception cref="InvalidOperationException">The catalog was replaced by an object that is not a dictionary.</exception>
    /// <exception cref="ObjectDisposedException">The document was disposed.</exception>
    public string? Title
    {
        get => GetText("Title", TitleXmp);
        set => SetText("Title", TitleXmp, value);
    }

    /// <summary>The author: /Author, or the items of <c>dc:creator</c> joined by commas.</summary>
    /// <exception cref="InvalidOperationException">The catalog was replaced by an object that is not a dictionary.</exception>
    /// <exception cref="ObjectDisposedException">The document was disposed.</exception>
    public string? Author
    {
        get => GetText("Author", AuthorXmp);
        set => SetText("Author", AuthorXmp, value);
    }

    /// <summary>The subject: /Subject, or <c>dc:description</c>.</summary>
    /// <exception cref="InvalidOperationException">The catalog was replaced by an object that is not a dictionary.</exception>
    /// <exception cref="ObjectDisposedException">The document was disposed.</exception>
    public string? Subject
    {
        get => GetText("Subject", SubjectXmp);
        set => SetText("Subject", SubjectXmp, value);
    }

    /// <summary>The keywords: /Keywords, or <c>pdf:Keywords</c>.</summary>
    /// <exception cref="InvalidOperationException">The catalog was replaced by an object that is not a dictionary.</exception>
    /// <exception cref="ObjectDisposedException">The document was disposed.</exception>
    public string? Keywords
    {
        get => GetText("Keywords", KeywordsXmp);
        set => SetText("Keywords", KeywordsXmp, value);
    }

    /// <summary>The application the original content was made with: /Creator, or <c>xmp:CreatorTool</c>.</summary>
    /// <exception cref="InvalidOperationException">The catalog was replaced by an object that is not a dictionary.</exception>
    /// <exception cref="ObjectDisposedException">The document was disposed.</exception>
    public string? Creator
    {
        get => GetText("Creator", CreatorXmp);
        set => SetText("Creator", CreatorXmp, value);
    }

    /// <summary>The application that wrote the PDF: /Producer, or <c>pdf:Producer</c>.</summary>
    /// <exception cref="InvalidOperationException">The catalog was replaced by an object that is not a dictionary.</exception>
    /// <exception cref="ObjectDisposedException">The document was disposed.</exception>
    public string? Producer
    {
        get => GetText("Producer", ProducerXmp);
        set => SetText("Producer", ProducerXmp, value);
    }

    /// <summary>When the document was created: /CreationDate, or <c>xmp:CreateDate</c>; written to the second.</summary>
    /// <exception cref="InvalidOperationException">The catalog was replaced by an object that is not a dictionary.</exception>
    /// <exception cref="ObjectDisposedException">The document was disposed.</exception>
    public DateTimeOffset? CreationDate
    {
        get => GetDate("CreationDate", CreationDateXmp);
        set => SetDate("CreationDate", CreationDateXmp, value);
    }

    /// <summary>When the document was last changed: /ModDate, or <c>xmp:ModifyDate</c>; written to the second.</summary>
    /// <exception cref="InvalidOperationException">The catalog was replaced by an object that is not a dictionary.</exception>
    /// <exception cref="ObjectDisposedException">The document was disposed.</exception>
    public DateTimeOffset? ModificationDate
    {
        get => GetDate("ModDate", ModificationDateXmp);
        set => SetDate("ModDate", ModificationDateXmp, value);
    }

    /// <summary>
    /// The editable document information dictionary, for other entries; made empty when the document has none. Entries
    /// changed here are not written to the XMP packet.
    /// </summary>
    /// <exception cref="ObjectDisposedException">The document was disposed.</exception>
    public Model.PdfDictionary Dictionary
    {
        get
        {
            lock (_document.EditSync)
            {
                return _document.Edits.InfoCreating();
            }
        }
    }

    private static string FormatXmpDate(DateTimeOffset date) => date.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);

    /// <summary>An XMP date (ISO 8601, any precision from the year down); a date without offset is taken as UTC.</summary>
    private static DateTimeOffset? ParseXmpDate(string? text) =>
        text is not null && DateTimeOffset.TryParseExact(text.Trim(), XmpDateFormats, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date)
            ? date : null;

    private static readonly string[] XmpDateFormats =
    [
        "yyyy", "yyyy-MM", "yyyy-MM-dd",
        "yyyy-MM-dd'T'HH:mmK", "yyyy-MM-dd'T'HH:mm:ssK", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK",
        "yyyy-MM-dd'T'HH:mm", "yyyy-MM-dd'T'HH:mm:ss", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF",
    ];

    private static DateTimeOffset Truncate(DateTimeOffset date) => date.AddTicks(-(date.Ticks % TimeSpan.TicksPerSecond));

    private string? GetText(string key, XmpProperty xmp)
    {
        lock (_document.EditSync)
        {
            return InfoEntry(key) is { } text ? text : ReadXmp(xmp);
        }
    }

    private DateTimeOffset? GetDate(string key, XmpProperty xmp)
    {
        lock (_document.EditSync)
        {
            return (InfoEntry(key) is { } text ? PdfDate.Parse(text) : null) ?? ParseXmpDate(ReadXmp(xmp));
        }
    }

    private void SetText(string key, XmpProperty xmp, string? value)
    {
        lock (_document.EditSync)
        {
            SetInfoEntry(key, value is null ? null : new Model.PdfString(value));
            WriteXmp(xmp, value);
        }
    }

    private void SetDate(string key, XmpProperty xmp, DateTimeOffset? value)
    {
        DateTimeOffset? date = value is { } given ? Truncate(given) : null;
        lock (_document.EditSync)
        {
            SetInfoEntry(key, date is { } d ? new Model.PdfString(PdfDate.Format(d)) : null);
            WriteXmp(xmp, date is { } x ? FormatXmpDate(x) : null);
        }
    }

    /// <summary>The text of a document information entry; null when it is absent, not a string, or unreadable.</summary>
    private string? InfoEntry(string key)
    {
        try
        {
            return _document.Edits.Info is { } info && _document.Resolve(info[key]) is Model.PdfString text ? text.Text : null;
        }
        catch (PdfException)
        {
            return null;
        }
    }

    private void SetInfoEntry(string key, Model.PdfObject? value)
    {
        if (value is null)
        {
            _document.Edits.Info?.Remove(key);
        }
        else
        {
            _document.Edits.InfoCreating()[key] = value;
        }
    }

    /// <summary>The catalog's metadata stream and its parsed packet; null when there is none, or it cannot be read or parsed.</summary>
    private (Model.PdfStream Stream, System.Xml.Linq.XDocument Packet)? LoadXmp()
    {
        try
        {
            return _document.Resolve(_document.Catalog["Metadata"]) is Model.PdfStream stream && XmpPacket.Load(stream.GetData()) is { } packet
                ? (stream, packet) : null;
        }
        catch (PdfException)
        {
            return null;
        }
    }

    private string? ReadXmp(XmpProperty property) => LoadXmp() is { } xmp ? XmpPacket.Read(xmp.Packet, property) : null;

    private void WriteXmp(XmpProperty property, string? value)
    {
        if (LoadXmp() is { } xmp && XmpPacket.Write(xmp.Packet, property, value))
        {
            xmp.Stream.SetData(XmpPacket.Save(xmp.Packet), compress: false);
        }
    }
}
