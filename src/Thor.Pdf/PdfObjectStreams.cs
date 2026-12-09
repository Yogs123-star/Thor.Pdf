// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

namespace Thor.Pdf;

/// <summary>Whether a save packs objects into object streams (<see cref="PdfSaveOptions.ObjectStreams"/>).</summary>
public enum PdfObjectStreams
{
    /// <summary>Do as the opened file did: object streams when some of its objects were in one, repaired files included.</summary>
    AsOpened,

    /// <summary>
    /// Write a smaller file: every object that may be (all but streams and the encryption dictionary) goes, compressed,
    /// into object streams, and the cross-reference table becomes a compressed cross-reference stream
    /// (ISO 32000-1, 7.5.7 and 7.5.8). Such a file needs a PDF 1.5 reader; a lower header version is raised to 1.5.
    /// </summary>
    Always,

    /// <summary>Write every object plainly, with a classic cross-reference table.</summary>
    Never,
}
