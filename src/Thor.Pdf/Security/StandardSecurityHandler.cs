// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Thor.Pdf.Objects;

namespace Thor.Pdf.Security;

/// <summary>
/// Opens a document encrypted by the standard security handler: checks the password and works out the file key.
/// ISO 32000-1, 7.6.3, algorithms 2 to 7, for revisions 2 to 4; ISO 32000-2, 7.6.4.3.3 and 7.6.4.3.4 (algorithms 2.A
/// and 2.B) for revision 6; revision 5, from Adobe's extension level 3, hashes once with SHA-256 instead of 2.B.
/// </summary>
[SuppressMessage("Security", "CA5351:Do Not Use Broken Cryptographic Algorithms", Justification = "ISO 32000-1 prescribes MD5 for these files, which are only read.")]
internal static class StandardSecurityHandler
{
    /// <summary>The bytes that pad a password to 32 bytes up to revision 4 (algorithm 2, step a).</summary>
    private static ReadOnlySpan<byte> Padding =>
    [
        0x28, 0xBF, 0x4E, 0x5E, 0x4E, 0x75, 0x8A, 0x41, 0x64, 0x00, 0x4E, 0x56, 0xFF, 0xFA, 0x01, 0x08,
        0x2E, 0x2E, 0x00, 0xB6, 0xD0, 0x68, 0x3E, 0x80, 0x2F, 0x0C, 0xA9, 0xFE, 0x64, 0x53, 0x69, 0x7A,
    ];

    /// <summary>
    /// Checks <paramref name="password"/>, the user or owner password (null or empty tries the empty one), against the
    /// encryption dictionary <paramref name="encrypt"/>; <paramref name="firstId"/> is the first string of the trailer's
    /// /ID array, or empty.
    /// </summary>
    /// <returns>The decryptor, and the permissions of whoever holds that password.</returns>
    /// <exception cref="PdfEncryptedDocumentException">The password is wrong, or the encryption is not supported or not readable.</exception>
    public static (ObjectDecryptor Decryptor, PdfPermissions Permissions) Open(PdfDictionary encrypt, IPdfObjectResolver resolver, byte[] firstId, string? password)
    {
        var handler = encrypt.GetName("Filter", resolver);
        if (handler != "Standard")
        {
            throw new PdfEncryptedDocumentException(Invariant($"The document is encrypted with the '{handler}' security handler, which Thor.Pdf does not support."));
        }

        var version = encrypt.GetInt("V", resolver, 0);
        var revision = encrypt.GetInt("R", resolver, 0);
        var encryptMetadata = resolver.Resolve(encrypt.Get("EncryptMetadata")) is not PdfBoolean { Value: false };

        // /P may be written unsigned: only its low 32 bits count.
        var p = unchecked((int)(long)encrypt.GetNumber("P", resolver, 0));
        var access = (version, revision) switch
        {
            (1 or 2 or 4, >= 2 and <= 4) => KeyUpToRevision4(ReadInputs(encrypt, resolver, version, revision, p, firstId, encryptMetadata), password),
            (5, 5 or 6) => KeyFromRevision5(encrypt, resolver, revision, password),
            _ => throw new PdfEncryptedDocumentException(Invariant($"The document uses version {version}, revision {revision} of the standard security handler, which Thor.Pdf does not support.")),
        };

        if (access is not { } found)
        {
            throw new PdfEncryptedDocumentException(string.IsNullOrEmpty(password)
                ? "The document needs a password: give it in PdfOpenOptions.Password."
                : "The password does not open the document.");
        }

        var decryptor = version < 4
            ? new ObjectDecryptor(found.Key, CryptMethod.Rc4, CryptMethod.Rc4, [], encryptMetadata: true)
            : CreateWithCryptFilters(found.Key, encrypt, resolver, encryptMetadata);

        // The key of revisions 5 and 6 does not depend on /P: /P counts only when /Perms, encrypted with the key, holds
        // the same value (ISO 32000-2, algorithm 13). Otherwise the file was edited, and nothing is granted.
        if (!found.Owner && version == 5 && !PermsMatch(found.Key, Bytes(encrypt, "Perms", resolver), p))
        {
            return (decryptor, PdfPermissions.None);
        }

        return (decryptor, found.Owner ? PdfPermissions.All : Permissions(p, revision));
    }

    /// <summary>Algorithm 13: /Perms decrypted with the file key holds "adb" at bytes 9 to 11 and /P in its first four bytes.</summary>
    private static bool PermsMatch(byte[] key, byte[] perms, int p)
    {
        if (perms.Length < 16)
        {
            return false;
        }

        using var aes = Aes.Create();
        aes.Key = key;
        var block = aes.DecryptEcb(perms.AsSpan(0, 16), PaddingMode.None);
        return block.AsSpan(9, 3).SequenceEqual("adb"u8) && BinaryPrimitives.ReadInt32LittleEndian(block) == p;
    }

    /// <summary>
    /// The permissions that /P grants (ISO 32000-1, table 22). Revision 2 has only bits 3 to 6, each of which also
    /// covers one of the four bits that revision 3 added.
    /// </summary>
    internal static PdfPermissions Permissions(int p, int revision)
    {
        var granted = (PdfPermissions)p & PdfPermissions.All;
        if (revision == 2)
        {
            return Covering(PdfPermissions.Print, PdfPermissions.PrintHighQuality)
                | Covering(PdfPermissions.Modify, PdfPermissions.Assemble)
                | Covering(PdfPermissions.CopyContent, PdfPermissions.ExtractForAccessibility)
                | Covering(PdfPermissions.Annotate, PdfPermissions.FillForms);
        }

        return granted.HasFlag(PdfPermissions.Print) ? granted : granted & ~PdfPermissions.PrintHighQuality;

        PdfPermissions Covering(PdfPermissions bit, PdfPermissions later) => granted.HasFlag(bit) ? bit | later : PdfPermissions.None;
    }

    /// <summary>Version 4 and later name a crypt filter for strings and one for streams (ISO 32000-1, 7.6.5).</summary>
    private static ObjectDecryptor CreateWithCryptFilters(byte[] key, PdfDictionary encrypt, IPdfObjectResolver resolver, bool encryptMetadata)
    {
        var filters = new Dictionary<string, CryptMethod>(StringComparer.Ordinal);
        foreach (var (name, value) in encrypt.GetDictionary("CF", resolver)?.Entries ?? PdfDictionary.Empty.Entries)
        {
            if (resolver.Resolve(value) is PdfDictionary filter)
            {
                var method = filter.GetName("CFM", resolver);
                filters[name] = method switch
                {
                    null or "None" => CryptMethod.None,
                    "V2" => CryptMethod.Rc4,
                    "AESV2" => CryptMethod.Aes128,
                    "AESV3" => key.Length == 32
                        ? CryptMethod.Aes256
                        : throw new PdfEncryptedDocumentException("The AESV3 crypt filter needs the 256-bit key of revisions 5 and 6."),
                    _ => throw new PdfEncryptedDocumentException(Invariant($"The crypt filter method '{method}' is not supported.")),
                };
            }
        }

        filters["Identity"] = CryptMethod.None;
        return new ObjectDecryptor(key, Method("StrF"), Method("StmF"), filters, encryptMetadata);

        CryptMethod Method(string entry) => filters.GetValueOrDefault(encrypt.GetName(entry, resolver) ?? "Identity", CryptMethod.None);
    }

    private static Inputs ReadInputs(PdfDictionary encrypt, IPdfObjectResolver resolver, int version, int revision, int permissions, byte[] firstId, bool encryptMetadata)
    {
        var owner = Bytes(encrypt, "O", resolver);
        var user = Bytes(encrypt, "U", resolver);
        if (owner.Length < 32 || user.Length < 32)
        {
            throw new PdfEncryptedDocumentException("The encryption dictionary has no valid /O or /U entry.");
        }

        // /Length counts only for versions 2 and 3, in bits, though a few writers give it in bytes; version 4 keys are
        // 128 bits.
        var bits = encrypt.GetInt("Length", resolver, 40);
        var keyLength = revision == 2 ? 5 : version == 4 ? 16 : Math.Clamp(bits < 40 ? bits : bits / 8, 5, 16);
        return new Inputs(revision, keyLength, owner, user, permissions, firstId, encryptMetadata);
    }

    /// <summary>Tries the password as the owner password first, as algorithm 2.A does, so that the owner gets every permission.</summary>
    private static (byte[] Key, bool Owner)? KeyUpToRevision4(in Inputs inputs, string? password)
    {
        // shortcut: Latin-1 stands in for PDFDocEncoding, which differs on a few punctuation marks; encode with
        // PDFDocEncoding if a password using them fails.
        var secret = Encoding.Latin1.GetBytes(password ?? string.Empty);
        if (KeyFromUserPassword(UserPasswordFromOwner(secret, inputs), inputs) is { } ownerKey)
        {
            return (ownerKey, true);
        }

        return KeyFromUserPassword(Pad(secret), inputs) is { } userKey ? (userKey, false) : null;
    }

    /// <summary>Algorithm 2, then algorithm 6: the file key when <paramref name="paddedPassword"/> is the user password.</summary>
    private static byte[]? KeyFromUserPassword(byte[] paddedPassword, in Inputs inputs)
    {
        using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        md5.AppendData(paddedPassword);
        md5.AppendData(inputs.Owner, 0, 32);
        Span<byte> permissions = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(permissions, inputs.Permissions);
        md5.AppendData(permissions);
        md5.AppendData(inputs.FirstId);
        if (inputs.Revision >= 4 && !inputs.EncryptMetadata)
        {
            md5.AppendData([0xFF, 0xFF, 0xFF, 0xFF]);
        }

        var hash = md5.GetHashAndReset();
        for (var i = 0; inputs.Revision >= 3 && i < 50; i++)
        {
            hash = MD5.HashData(hash.AsSpan(0, inputs.KeyLength));
        }

        var key = hash[..inputs.KeyLength];
        if (inputs.Revision == 2)
        {
            return Rc4.Apply(key, Padding).AsSpan().SequenceEqual(inputs.User.AsSpan(0, 32)) ? key : null;
        }

        // Algorithm 5: only the first 16 bytes of /U are defined.
        var value = Rc4.Apply(key, MD5.HashData([.. Padding, .. inputs.FirstId]));
        for (var i = 1; i <= 19; i++)
        {
            value = Rc4.Apply(Xor(key, i), value);
        }

        return value.AsSpan().SequenceEqual(inputs.User.AsSpan(0, 16)) ? key : null;
    }

    /// <summary>Algorithms 3 and 7: the padded user password that /O holds when <paramref name="ownerPassword"/> is the owner password.</summary>
    private static byte[] UserPasswordFromOwner(byte[] ownerPassword, in Inputs inputs)
    {
        var hash = MD5.HashData(Pad(ownerPassword));
        for (var i = 0; inputs.Revision >= 3 && i < 50; i++)
        {
            hash = MD5.HashData(hash);
        }

        var key = hash[..inputs.KeyLength];
        var value = inputs.Owner[..32];
        if (inputs.Revision == 2)
        {
            return Rc4.Apply(key, value);
        }

        for (var i = 19; i >= 0; i--)
        {
            value = Rc4.Apply(Xor(key, i), value);
        }

        return value;
    }

    /// <summary>Algorithm 2.A: tries the password as the owner password, then as the user password.</summary>
    private static (byte[] Key, bool Owner)? KeyFromRevision5(PdfDictionary encrypt, IPdfObjectResolver resolver, int revision, string? password)
    {
        var owner = Bytes(encrypt, "O", resolver);
        var user = Bytes(encrypt, "U", resolver);
        var ownerKey = Bytes(encrypt, "OE", resolver);
        var userKey = Bytes(encrypt, "UE", resolver);
        if (owner.Length < 48 || user.Length < 48 || ownerKey.Length < 32 || userKey.Length < 32)
        {
            throw new PdfEncryptedDocumentException("The encryption dictionary has no valid /O, /U, /OE or /UE entry.");
        }

        var secret = PasswordBytes(password);
        var userData = user[..48];

        // Both checks at once: 2.B takes about a millisecond each, and the user password, the usual one, is tried second.
        var (isOwner, isUser) = Both(
            () => Hash(revision, secret, owner.AsSpan(32, 8), userData).AsSpan().SequenceEqual(owner.AsSpan(0, 32)),
            () => Hash(revision, secret, user.AsSpan(32, 8), []).AsSpan().SequenceEqual(user.AsSpan(0, 32)),
            revision);
        if (isOwner)
        {
            return (Unwrap(Hash(revision, secret, owner.AsSpan(40, 8), userData), ownerKey), true);
        }

        if (isUser)
        {
            return (Unwrap(Hash(revision, secret, user.AsSpan(40, 8), []), userKey), false);
        }

        return null;
    }

    /// <summary>A password of revisions 5 and 6 as the bytes hashed: UTF-8, at most 127 bytes (ISO 32000-2, 7.6.4.3.3).</summary>
    internal static byte[] PasswordBytes(string? password)
    {
        // shortcut: NFKC stands in for the SASLprep profile (RFC 4013), which also maps or forbids a few rare
        // characters; implement SASLprep if a password holding them fails.
        var bytes = Encoding.UTF8.GetBytes((password ?? string.Empty).Normalize(NormalizationForm.FormKC));
        return bytes.Length <= 127 ? bytes : bytes[..127];
    }

    /// <summary>Decrypts /OE or /UE: AES-256 in CBC mode with a zero IV and no padding.</summary>
    private static byte[] Unwrap(byte[] key, byte[] wrapped)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        return aes.DecryptCbc(wrapped[..32], new byte[16], PaddingMode.None);
    }

    /// <summary>
    /// Runs two independent hashes, on two threads for revision 6, whose algorithm 2.B costs about a millisecond each;
    /// one after the other for revision 5. <see cref="Parallel.Invoke(Action[])"/> runs a task inline when no thread is free.
    /// </summary>
    internal static (T First, T Second) Both<T>(Func<T> first, Func<T> second, int revision)
    {
        if (revision != 6)
        {
            return (first(), second());
        }

        T a = default!, b = default!;
        Parallel.Invoke(() => a = first(), () => b = second());
        return (a, b);
    }

    /// <summary>Algorithm 2.B for revision 6; a single SHA-256 for revision 5.</summary>
    internal static byte[] Hash(int revision, ReadOnlySpan<byte> password, ReadOnlySpan<byte> salt, ReadOnlySpan<byte> userData)
    {
        var k = SHA256.HashData([.. password, .. salt, .. userData]);
        if (revision == 5)
        {
            return k;
        }

        using var aes = Aes.Create();
        byte[] e;
        var round = 0;
        do
        {
            var length = password.Length + k.Length + userData.Length;
            var repeated = new byte[64 * length];
            for (var i = 0; i < 64; i++)
            {
                var slot = repeated.AsSpan(i * length);
                password.CopyTo(slot);
                k.CopyTo(slot[password.Length..]);
                userData.CopyTo(slot[(password.Length + k.Length)..]);
            }

            aes.Key = k[..16];
            e = aes.EncryptCbc(repeated, k[16..32], PaddingMode.None);

            // The first 16 bytes of E read as one big-endian number, modulo 3: since 256 = 1 (mod 3), the sum of the bytes.
            var sum = 0;
            foreach (var b in e.AsSpan(0, 16))
            {
                sum += b;
            }

            k = (sum % 3) switch
            {
                0 => SHA256.HashData(e),
                1 => SHA384.HashData(e),
                _ => SHA512.HashData(e),
            };
            round++;
        }
        while (round < 64 || e[^1] > round - 32);

        return k[..32];
    }

    private static byte[] Pad(byte[] password)
    {
        var padded = new byte[32];
        var length = Math.Min(password.Length, 32);
        password.AsSpan(0, length).CopyTo(padded);
        Padding[..(32 - length)].CopyTo(padded.AsSpan(length));
        return padded;
    }

    private static byte[] Xor(byte[] key, int value)
    {
        var result = new byte[key.Length];
        for (var i = 0; i < key.Length; i++)
        {
            result[i] = (byte)(key[i] ^ value);
        }

        return result;
    }

    private static byte[] Bytes(PdfDictionary dictionary, string key, IPdfObjectResolver resolver) =>
        (resolver.Resolve(dictionary.Get(key)) as PdfString)?.Bytes ?? [];

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

    /// <summary>What algorithms 2 to 7 read from the encryption dictionary and the trailer.</summary>
    private readonly record struct Inputs(int Revision, int KeyLength, byte[] Owner, byte[] User, int Permissions, byte[] FirstId, bool EncryptMetadata);
}
