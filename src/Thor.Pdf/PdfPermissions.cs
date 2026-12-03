// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

namespace Thor.Pdf;

/// <summary>
/// What the author of an encrypted document allows its user to do (ISO 32000-1, 7.6.3.2, table 22); the values are
/// the bits of the /P entry. Thor.Pdf reports these permissions and does not enforce them: honoring them is up to the
/// application. A document that is not encrypted, or that was opened with its owner password, has <see cref="All"/>.
/// </summary>
[Flags]
public enum PdfPermissions
{
    /// <summary>Nothing beyond viewing.</summary>
    None = 0,

    /// <summary>Print the document, at low resolution unless <see cref="PrintHighQuality"/> is also set.</summary>
    Print = 1 << 2,

    /// <summary>Change the document in other ways than <see cref="Annotate"/>, <see cref="FillForms"/> and <see cref="Assemble"/>.</summary>
    Modify = 1 << 3,

    /// <summary>Copy or extract text and graphics.</summary>
    CopyContent = 1 << 4,

    /// <summary>Add or change annotations, and fill in form fields.</summary>
    Annotate = 1 << 5,

    /// <summary>Fill in existing form fields, signature fields included, even without <see cref="Annotate"/>.</summary>
    FillForms = 1 << 8,

    /// <summary>Extract text and graphics for accessibility, even without <see cref="CopyContent"/>.</summary>
    ExtractForAccessibility = 1 << 9,

    /// <summary>Insert, rotate or delete pages and create bookmarks or thumbnails, even without <see cref="Modify"/>.</summary>
    Assemble = 1 << 10,

    /// <summary>Print at full quality. Only set together with <see cref="Print"/>.</summary>
    PrintHighQuality = 1 << 11,

    /// <summary>Every permission.</summary>
    All = Print | Modify | CopyContent | Annotate | FillForms | ExtractForAccessibility | Assemble | PrintHighQuality,
}
