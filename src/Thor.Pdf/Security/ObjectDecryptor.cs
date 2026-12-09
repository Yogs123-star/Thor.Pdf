// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using Thor.Pdf.Objects;

namespace Thor.Pdf.Security;

/// <summary>How a crypt filter encrypts data (ISO 32000-1, 7.6.5, table 25, /CFM).</summary>
internal enum CryptMethod
{
    None,
    Rc4,
    Aes128,
    Aes256,
}

/// <summary>
/// Decrypts the strings and stream data of the objects of an encrypted file: ISO 32000-1, 7.6.2, algorithm 1, with a
/// key per object for RC4 and AES-128; ISO 32000-2, algorithm 1.A, with the file key itself for AES-256. Immutable.
/// </summary>
[SuppressMessage("Security", "CA5351:Do Not Use Broken Cryptographic Algorithms", Justification = "ISO 32000-1 prescribes MD5 for these files, which are read and saved again with their own encryption.")]
internal sealed class ObjectDecryptor
{
    private readonly byte[] _fileKey;
    private readonly CryptMethod _strings;
    private readonly CryptMethod _streams;
    private readonly Dictionary<string, CryptMethod> _filters;
    private readonly bool _encryptMetadata;

    /// <summary>Creates a decryptor; <paramref name="filters"/> are the crypt filters a stream may name in its own /Crypt filter.</summary>
    public ObjectDecryptor(byte[] fileKey, CryptMethod strings, CryptMethod streams, Dictionary<string, CryptMethod> filters, bool encryptMetadata)
    {
        _fileKey = fileKey;
        _strings = strings;
        _streams = streams;
        _filters = filters;
        _encryptMetadata = encryptMetadata;
    }

    /// <summary>
    /// True when an object stream protects its members as well as encrypting them one by one would: false when strings
    /// are encrypted but streams are not (/StmF /Identity), since members of an object stream are not encrypted on
    /// their own (7.6.2).
    /// </summary>
    public bool ProtectsObjectStreams => _streams != CryptMethod.None || _strings == CryptMethod.None;

    /// <summary>
    /// Returns <paramref name="value"/>, read as the indirect object <paramref name="id"/>, with its strings and stream
    /// data decrypted, or itself when nothing changes.
    /// </summary>
    /// <remarks>
    /// shortcut: the /Contents of signature dictionaries, which writers leave in clear, is decrypted too; Thor.Pdf reads
    /// no signatures, so skip /Type /Sig dictionaries once it does.
    /// </remarks>
    public PdfObject Decrypt(PdfObject value, ObjectId id) => Apply(value, id, decrypt: true);

    /// <summary>
    /// Returns <paramref name="value"/>, to be written as the indirect object <paramref name="id"/>, with its strings and
    /// stream data encrypted with the same file key and methods: the reverse of <see cref="Decrypt"/>.
    /// </summary>
    public PdfObject Encrypt(PdfObject value, ObjectId id) => Apply(value, id, decrypt: false);

    private PdfObject Apply(PdfObject value, ObjectId id, bool decrypt) => value switch
    {
        PdfString text when _strings != CryptMethod.None => new PdfString(Crypt(text.Bytes, _strings, id, decrypt), text.IsHex),
        PdfArray array => DecryptArray(array, id, decrypt),
        PdfDictionary dictionary => DecryptDictionary(dictionary, id, decrypt),
        PdfStream stream => DecryptStream(stream, id, decrypt),
        _ => value,
    };

    private PdfArray DecryptArray(PdfArray array, ObjectId id, bool decrypt)
    {
        PdfObject[]? items = null;
        for (var i = 0; i < array.Count; i++)
        {
            var item = Apply(array[i], id, decrypt);
            if (!ReferenceEquals(item, array[i]))
            {
                items ??= [.. array];
                items[i] = item;
            }
        }

        return items is null ? array : new PdfArray(items);
    }

    private PdfDictionary DecryptDictionary(PdfDictionary dictionary, ObjectId id, bool decrypt)
    {
        Dictionary<string, PdfObject>? entries = null;
        // The /Contents of a signature dictionary is never encrypted (ISO 32000-1, 7.6.1): its bytes are the CMS as signed.
        var signature = dictionary.ContainsKey("ByteRange") && dictionary.ContainsKey("Contents");
        foreach (var (key, value) in dictionary.Entries)
        {
            if (signature && key == "Contents")
            {
                continue;
            }

            var decrypted = Apply(value, id, decrypt);
            if (!ReferenceEquals(decrypted, value))
            {
                entries ??= new Dictionary<string, PdfObject>(dictionary.Entries, StringComparer.Ordinal);
                entries[key] = decrypted;
            }
        }

        return entries is null ? dictionary : new PdfDictionary(entries);
    }

    private PdfStream DecryptStream(PdfStream stream, ObjectId id, bool decrypt)
    {
        // Cross-reference streams, their dictionary included, are never encrypted (ISO 32000-1, 7.5.8).
        if (stream.Dictionary.Get("Type") is PdfName { Value: "XRef" })
        {
            return stream;
        }

        var dictionary = DecryptDictionary(stream.Dictionary, id, decrypt);
        var method = StreamMethod(stream.Dictionary);
        if (method == CryptMethod.None)
        {
            return ReferenceEquals(dictionary, stream.Dictionary) ? stream : new PdfStream(dictionary, stream.RawData);
        }

        return new PdfStream(dictionary, Crypt(stream.RawData.Span, method, id, decrypt));
    }

    private CryptMethod StreamMethod(PdfDictionary dictionary)
    {
        // A stream whose first filter is /Crypt names its own crypt filter, /Identity by default (7.4.10).
        if (FirstFilter(dictionary) == "Crypt")
        {
            return _filters.GetValueOrDefault(CryptFilterName(dictionary) ?? "Identity", CryptMethod.None);
        }

        // shortcut: every stream typed /Metadata is taken as the catalog's one that /EncryptMetadata false leaves in clear,
        // so a page or XObject metadata stream of such a file reads as ciphertext; decide by the catalog's /Metadata
        // reference when such a file turns up.
        return !_encryptMetadata && dictionary.Get("Type") is PdfName { Value: "Metadata" } ? CryptMethod.None : _streams;
    }

    private static string? FirstFilter(PdfDictionary dictionary) => dictionary.Get("Filter") switch
    {
        PdfName name => name.Value,
        PdfArray { Count: > 0 } names => (names[0] as PdfName)?.Value,
        _ => null,
    };

    private static string? CryptFilterName(PdfDictionary dictionary)
    {
        var parameters = dictionary.Get("DecodeParms") switch
        {
            PdfDictionary single => single,
            PdfArray { Count: > 0 } array => array[0] as PdfDictionary,
            _ => null,
        };
        return (parameters?.Get("Name") as PdfName)?.Value;
    }

    private byte[] Crypt(ReadOnlySpan<byte> data, CryptMethod method, ObjectId id, bool decrypt) => method switch
    {
        CryptMethod.Rc4 => Rc4.Apply(ObjectKey(id, aes: false), data),
        CryptMethod.Aes128 => decrypt ? DecryptAes(ObjectKey(id, aes: true), data) : EncryptAes(ObjectKey(id, aes: true), data),
        CryptMethod.Aes256 => decrypt ? DecryptAes(_fileKey, data) : EncryptAes(_fileKey, data),
        _ => data.ToArray(),
    };

    /// <summary>Algorithm 1, steps b and c: the file key, the object number and generation, and "sAlT" for AES, hashed.</summary>
    private byte[] ObjectKey(ObjectId id, bool aes)
    {
        var n = _fileKey.Length;
        Span<byte> input = stackalloc byte[n + 9];
        _fileKey.CopyTo(input);
        input[n] = (byte)id.Number;
        input[n + 1] = (byte)(id.Number >> 8);
        input[n + 2] = (byte)(id.Number >> 16);
        input[n + 3] = (byte)id.Generation;
        input[n + 4] = (byte)(id.Generation >> 8);
        "sAlT"u8.CopyTo(input[(n + 5)..]);
        var hash = MD5.HashData(input[..(aes ? n + 9 : n + 5)]);

        // Step c keeps n + 5 bytes, at most 16. AES-128 comes with version 4 or 5, where n is 16 or 32: all 16 bytes.
        return aes ? hash : hash[..Math.Min(n + 5, 16)];
    }

    /// <summary>AES in CBC mode with PKCS #7 padding, after a random IV of 16 bytes (7.6.2, step d).</summary>
    private static byte[] EncryptAes(byte[] key, ReadOnlySpan<byte> data)
    {
        var aes = AesFor(key);
        var output = new byte[16 + aes.GetCiphertextLengthCbc(data.Length, PaddingMode.PKCS7)];
        var iv = output.AsSpan(0, 16);
        RandomNumberGenerator.Fill(iv);
        aes.EncryptCbc(data, iv, output.AsSpan(16), PaddingMode.PKCS7);
        return output;
    }

    /// <summary>
    /// AES in CBC mode, the IV in the first 16 bytes (7.6.2, step d). A partial last block is dropped and a broken
    /// padding is kept rather than refused, so that a damaged string or stream does not stop the whole object.
    /// </summary>
    private static byte[] DecryptAes(byte[] key, ReadOnlySpan<byte> data)
    {
        if (data.Length < 32)
        {
            return [];
        }

        var cipher = data.Slice(16, (data.Length - 16) & ~15);
        var buffer = ArrayPool<byte>.Shared.Rent(cipher.Length);
        try
        {
            var plain = buffer.AsSpan(0, AesFor(key).DecryptCbc(cipher, data[..16], buffer, PaddingMode.None));
            var pad = plain[^1];
            return (pad is >= 1 and <= 16 && plain[^pad..].IndexOfAnyExcept(pad) < 0 ? plain[..^pad] : plain).ToArray();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }

    /// <summary>
    /// This thread's <see cref="Aes"/>, keyed with <paramref name="key"/>: <c>Aes.Create</c> per string cost more than
    /// the decryption itself. The key is set again only when the array changes, which for AES-256 is never.
    /// </summary>
    /// <remarks>shortcut: one instance per thread, never disposed; it holds one native key handle per thread that ever decrypts.</remarks>
    private static Aes AesFor(byte[] key)
    {
        var aes = t_aes ??= Aes.Create();
        if (!ReferenceEquals(t_aesKey, key))
        {
            aes.Key = key;
            t_aesKey = key;
        }

        return aes;
    }

    [ThreadStatic]
    private static Aes? t_aes;

    [ThreadStatic]
    private static byte[]? t_aesKey;
}
