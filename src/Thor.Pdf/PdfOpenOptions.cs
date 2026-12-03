// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

namespace Thor.Pdf;

/// <summary>Password, safety limits and caching applied while reading a document. The defaults suit untrusted files.</summary>
public sealed class PdfOpenOptions
{
    /// <summary>The options used when none are given.</summary>
    public static PdfOpenOptions Default { get; } = new();

    /// <summary>
    /// The user or owner password of an encrypted document. When null or empty, the empty user password is tried,
    /// which opens the many documents that are encrypted only to restrict printing or copying.
    /// Those restrictions are reported by <see cref="Document.PdfDocument.Permissions"/>, not enforced.
    /// </summary>
    public string? Password { get; init; }

    /// <summary>Largest size, in bytes, that a single stream may decode to. Protects against decompression bombs.</summary>
    public long MaxDecodedStreamBytes { get; init; } = 256L * 1024 * 1024;

    /// <summary>Largest total size, in bytes, of the content decoded for one page, form XObjects included.</summary>
    public long MaxPageContentBytes { get; init; } = 256L * 1024 * 1024;

    /// <summary>Largest number of content stream operators run for one page, form XObjects included.</summary>
    public int MaxOperationsPerPage { get; init; } = 10_000_000;

    /// <summary>Largest number of glyphs read on one page.</summary>
    public int MaxGlyphsPerPage { get; init; } = 2_000_000;

    /// <summary>Deepest nesting of form XObjects followed while reading page content.</summary>
    public int MaxFormXObjectDepth { get; init; } = 16;

    /// <summary>
    /// When true (the default), the text of a page is kept after it is first read, so later searches are fast.
    /// Set it to false to keep memory flat while searching very large documents once.
    /// </summary>
    public bool CachePageText { get; init; } = true;

    internal void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxDecodedStreamBytes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxPageContentBytes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxOperationsPerPage);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxGlyphsPerPage);
        ArgumentOutOfRangeException.ThrowIfNegative(MaxFormXObjectDepth);
    }
}
