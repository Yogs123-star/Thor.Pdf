// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Buffers.Binary;
using System.Security.Cryptography;
using Thor.Pdf.Objects;

namespace Thor.Pdf.Security;

/// <summary>
/// The encryption a save writes instead of the one read: a new one, or none. <see cref="Encryptor"/> and
/// <see cref="Dictionary"/> are both null to write the document in clear.
/// </summary>
internal sealed record NewEncryption(ObjectDecryptor? Encryptor, PdfDictionary? Dictionary)
{
    /// <summary>Writes the document in clear.</summary>
    public static NewEncryption None { get; } = new(null, null);
}

/// <summary>
/// Makes the encryption dictionary of the standard security handler, revision 6, and the file key it protects
/// (ISO 32000-2, 7.6.4.4, algorithms 8, 9 and 10).
/// </summary>
internal static class StandardEncryption
{
    private const int Revision = 6;

    /// <summary>A new random file key protected by the passwords of <paramref name="encryption"/>.</summary>
    public static NewEncryption Create(PdfEncryption encryption)
    {
        var fileKey = RandomNumberGenerator.GetBytes(32);
        var user = StandardSecurityHandler.PasswordBytes(encryption.UserPassword);
        var owner = encryption.OwnerPassword.Length == 0 ? RandomNumberGenerator.GetBytes(32) : StandardSecurityHandler.PasswordBytes(encryption.OwnerPassword);

        // Algorithm 8: /U is the hash of the user password with a validation salt, then both salts; /UE the file key
        // wrapped with the hash made with the key salt.
        // The two hashes of each step are independent and run at once.
        var userSalts = RandomNumberGenerator.GetBytes(16);
        var (userHash, userKeyHash) = StandardSecurityHandler.Both(
            () => StandardSecurityHandler.Hash(Revision, user, userSalts.AsSpan(0, 8), []),
            () => StandardSecurityHandler.Hash(Revision, user, userSalts.AsSpan(8, 8), []),
            Revision);
        byte[] u = [.. userHash, .. userSalts];
        var ue = Wrap(userKeyHash, fileKey);

        // Algorithm 9: the same for the owner password, the 48 bytes of /U hashed in.
        var ownerSalts = RandomNumberGenerator.GetBytes(16);
        var (ownerHash, ownerKeyHash) = StandardSecurityHandler.Both(
            () => StandardSecurityHandler.Hash(Revision, owner, ownerSalts.AsSpan(0, 8), u),
            () => StandardSecurityHandler.Hash(Revision, owner, ownerSalts.AsSpan(8, 8), u),
            Revision);
        byte[] o = [.. ownerHash, .. ownerSalts];
        var oe = Wrap(ownerKeyHash, fileKey);

        var p = P(encryption.Permissions);
        var dictionary = Dictionary(new()
        {
            ["Filter"] = new PdfName("Standard"),
            ["V"] = Integer(5),
            ["R"] = Integer(Revision),
            ["Length"] = Integer(256),
            ["CF"] = Dictionary(new()
            {
                ["StdCF"] = Dictionary(new() { ["AuthEvent"] = new PdfName("DocOpen"), ["CFM"] = new PdfName("AESV3"), ["Length"] = Integer(32) }),
            }),
            ["StmF"] = new PdfName("StdCF"),
            ["StrF"] = new PdfName("StdCF"),
            ["O"] = new PdfString(o, isHex: true),
            ["U"] = new PdfString(u, isHex: true),
            ["OE"] = new PdfString(oe, isHex: true),
            ["UE"] = new PdfString(ue, isHex: true),
            ["P"] = Integer(p),
            ["Perms"] = new PdfString(Perms(fileKey, p), isHex: true),
            ["EncryptMetadata"] = PdfBoolean.True,
        });
        // shortcut: a stream of the file read with its own named /Crypt filter (not Identity) is written in clear, its
        // /Crypt entry kept; map such names to StdCF if a file holding one turns up.
        var encryptor = new ObjectDecryptor(fileKey, CryptMethod.Aes256, CryptMethod.Aes256, new() { ["StdCF"] = CryptMethod.Aes256 }, encryptMetadata: true);
        return new NewEncryption(encryptor, dictionary);
    }

    /// <summary>
    /// /P (ISO 32000-2, table 22): the permission bits, bits 7 and 8 and 13 to 32 set as required, bits 1 and 2 clear.
    /// </summary>
    internal static int P(PdfPermissions permissions) => unchecked((int)(0xFFFFF0C0u | (uint)(permissions & PdfPermissions.All)));

    /// <summary>Algorithm 10: /P, four 0xFF bytes, 'T' for encrypted metadata, "adb" and four random bytes, AES-256 in ECB mode.</summary>
    private static byte[] Perms(byte[] fileKey, int p)
    {
        var block = new byte[16];
        BinaryPrimitives.WriteInt32LittleEndian(block, p);
        block.AsSpan(4, 4).Fill(0xFF);
        block[8] = (byte)'T';
        "adb"u8.CopyTo(block.AsSpan(9));
        RandomNumberGenerator.Fill(block.AsSpan(12));
        using var aes = Aes.Create();
        aes.Key = fileKey;
        return aes.EncryptEcb(block, PaddingMode.None);
    }

    /// <summary>/UE and /OE: the file key in AES-256, CBC mode, zero IV, no padding.</summary>
    private static byte[] Wrap(byte[] key, byte[] fileKey)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        return aes.EncryptCbc(fileKey, new byte[16], PaddingMode.None);
    }

    private static PdfNumber Integer(int value) => new(value, isInteger: true);

    private static PdfDictionary Dictionary(Dictionary<string, PdfObject> entries) => new(new Dictionary<string, PdfObject>(entries, StringComparer.Ordinal));
}
