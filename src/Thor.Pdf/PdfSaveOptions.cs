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
    /// Whether objects are packed, compressed, into object streams: <see cref="PdfObjectStreams.AsOpened"/>, the
    /// default, does as the opened file did; <see cref="PdfObjectStreams.Always"/> writes a smaller file that needs a
    /// PDF 1.5 reader; <see cref="PdfObjectStreams.Never"/> writes every object plainly.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not one of <see cref="PdfObjectStreams"/>.</exception>
    public PdfObjectStreams ObjectStreams
    {
        get;
        init
        {
            if (!Enum.IsDefined(value))
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "Unknown object stream mode.");
            }

            field = value;
        }
    }

    /// <summary>
    /// True to write an incremental update (ISO 32000-1, 7.5.6): the bytes of the opened file unchanged, followed by
    /// the objects that differ from it, the objects no longer used marked free, and a cross-reference section of the
    /// same kind as the file's last one (a table or a stream), linked to it by /Prev. The file's earlier versions stay
    /// in it, and digital signatures over them still verify. Nothing is appended when nothing changed. A file repaired
    /// when it was opened, or with bytes before its <c>%PDF</c> header, cannot be updated this way, and the option cannot be combined with <see cref="ObjectStreams"/> set to <see cref="PdfObjectStreams.Always"/>.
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

    /// <summary>
    /// True to Flate-compress, at <see cref="Document.PdfDocument.CompressionLevel"/>, the streams the document stores
    /// without a filter, such as those of a file saved uncompressed: page content, fonts, images. XMP metadata stays
    /// uncompressed, and a stream is kept as it is when compressing does not make it smaller. Ignored by an
    /// <see cref="Incremental"/> update, which rewrites nothing of the file. False by default: the streams keep their bytes.
    /// </summary>
    public bool CompressStreams { get; init; }

    /// <summary>
    /// True to write a linearized file (ISO 32000-1, Annex F, "fast web view"): the first page and the hint tables
    /// come first, so that a viewer reading over the network shows the first page before the rest arrives, and jumps
    /// to any page. Written without object streams; cannot be combined with <see cref="Incremental"/> or encryption
    /// (a document opened encrypted needs <see cref="RemoveEncryption"/>).
    /// </summary>
    public bool Linearize { get; init; }
}
