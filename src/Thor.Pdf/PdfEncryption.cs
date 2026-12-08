// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

namespace Thor.Pdf;

/// <summary>
/// How <see cref="Document.PdfDocument.Save(Stream, PdfSaveOptions?)"/> encrypts a document: AES-256 with the standard
/// security handler, revision 6 (ISO 32000-2, 7.6.4), which Acrobat and current readers open. Each save draws a new
/// random file key. Immutable.
/// </summary>
public sealed class PdfEncryption
{
    /// <summary>Encrypts with these passwords and permissions.</summary>
    /// <param name="userPassword">The password that opens the document with <paramref name="permissions"/> only; empty
    /// for a document that opens without a password but keeps its restrictions.</param>
    /// <param name="ownerPassword">The password that opens the document with every permission; empty for a random one
    /// that is never shown, so that the restrictions cannot be lifted by a password.</param>
    /// <param name="permissions">What a reader opening the document with the user password may do.</param>
    /// <remarks>A password is used as at most 127 bytes of UTF-8 (ISO 32000-2, 7.6.4.3.3).</remarks>
    /// <exception cref="ArgumentNullException">A password is null.</exception>
    /// <exception cref="ArgumentException">A password holds an unpaired surrogate character.</exception>
    public PdfEncryption(string userPassword, string ownerPassword, PdfPermissions permissions = PdfPermissions.All)
    {
        ArgumentNullException.ThrowIfNull(userPassword);
        ArgumentNullException.ThrowIfNull(ownerPassword);
        if (!CanNormalize(userPassword) || !CanNormalize(ownerPassword))
        {
            throw new ArgumentException("A password holds an unpaired surrogate character.");
        }

        UserPassword = userPassword;
        OwnerPassword = ownerPassword;

        // High-quality printing means nothing without printing (ISO 32000-2, table 22, bit 12).
        permissions &= PdfPermissions.All;
        Permissions = permissions.HasFlag(PdfPermissions.Print) ? permissions : permissions & ~PdfPermissions.PrintHighQuality;
    }

    private static bool CanNormalize(string password)
    {
        try
        {
            _ = password.Normalize(System.Text.NormalizationForm.FormKC);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>The password that opens the document with <see cref="Permissions"/>.</summary>
    public string UserPassword { get; }

    /// <summary>The password that opens the document with every permission; empty for a random one.</summary>
    public string OwnerPassword { get; }

    /// <summary>What a reader opening the document with the user password may do.</summary>
    public PdfPermissions Permissions { get; }
}
