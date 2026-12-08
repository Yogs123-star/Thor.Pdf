// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

namespace Thor.Pdf;

/// <summary>How a document is written by <see cref="Document.PdfDocument.Save(Stream, PdfSaveOptions?)"/>.</summary>
public sealed class PdfSaveOptions
{
    /// <summary>
    /// The options used when none are given: object streams when the opened file had some, else a classic
    /// cross-reference table, every object written plainly.
    /// </summary>
    public static PdfSaveOptions Default { get; } = new();

    /// <summary>
    /// True to write a smaller file: every object that may be (all but streams and the encryption dictionary) goes,
    /// compressed, into object streams, and the cross-reference table becomes a compressed cross-reference stream
    /// (ISO 32000-1, 7.5.7 and 7.5.8). Such a file needs a PDF 1.5 reader; a lower header version is raised to 1.5.
    /// False to write every object plainly, with a classic cross-reference table. Null, the default, to do as the
    /// opened file did: object streams when some of its objects were in one, repaired files included.
    /// </summary>
    public bool? UseObjectStreams { get; init; }

    /// <summary>
    /// True to write an incremental update (ISO 32000-1, 7.5.6): the bytes of the opened file unchanged, followed by
    /// the objects that differ from it, the objects no longer used marked free, and a cross-reference section of the
    /// same kind as the file's last one (a table or a stream), linked to it by /Prev. The file's earlier versions stay
    /// in it, and digital signatures over them still verify. Nothing is appended when nothing changed. A file repaired
    /// when it was opened, or with bytes before its <c>%PDF</c> header, cannot be updated this way, and the option cannot be combined with <see cref="UseObjectStreams"/> set to true.
    /// </summary>
    public bool Incremental { get; init; }

    /// <summary>
    /// The encryption to write, AES-256, in place of the document's own; null to keep the document as it was opened:
    /// encrypted again with its own passwords, or in clear. A header version below 1.7 is raised to 1.7. Changing
    /// the encryption of an opened encrypted document needs its owner password (<see cref="Document.PdfDocument.Permissions"/>
    /// all granted). Cannot be combined with <see cref="Incremental"/> or <see cref="RemoveEncryption"/>, nor used on a
    /// PDF/A document, which may not be encrypted.
    /// </summary>
    public PdfEncryption? Encryption { get; init; }

    /// <summary>
    /// True to write an encrypted document in clear. Needs its owner password (<see cref="Document.PdfDocument.Permissions"/>
    /// all granted); cannot be combined with <see cref="Incremental"/> or <see cref="Encryption"/>. Has no effect on a
    /// document that is not encrypted.
    /// </summary>
    public bool RemoveEncryption { get; init; }
}
