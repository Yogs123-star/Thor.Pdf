// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using BenchmarkDotNet.Attributes;
using Thor.Pdf.Objects;
using Thor.Pdf.Security;

namespace Thor.Pdf.Benchmarks;

/// <summary>
/// Decrypts and encrypts 2,000 short strings, one per object, as opening or saving an encrypted file with many text
/// strings does: per-object keys for AES-128, the file key itself for AES-256.
/// </summary>
[MemoryDiagnoser]
public class CryptoBenchmarks
{
    private const int Count = 2000;

    private ObjectDecryptor _decryptor = null!;
    private PdfString[] _plain = null!;
    private PdfObject[] _encrypted = null!;

    [Params(32, 16)]
    public int KeyLength { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        var method = KeyLength == 32 ? CryptMethod.Aes256 : CryptMethod.Aes128;
        var key = Enumerable.Range(1, KeyLength).Select(i => (byte)i).ToArray();
        _decryptor = new ObjectDecryptor(key, method, method, [], encryptMetadata: true);
        _plain = [.. Enumerable.Range(0, Count).Select(i => new PdfString(System.Text.Encoding.Latin1.GetBytes($"Field value number {i}"), isHex: false))];
        _encrypted = [.. _plain.Select((text, i) => _decryptor.Encrypt(text, new ObjectId(i + 1, 0)))];
    }

    [Benchmark]
    public int Decrypt()
    {
        var total = 0;
        for (var i = 0; i < Count; i++)
        {
            total += ((PdfString)_decryptor.Decrypt(_encrypted[i], new ObjectId(i + 1, 0))).Bytes.Length;
        }

        return total;
    }

    [Benchmark]
    public int Encrypt()
    {
        var total = 0;
        for (var i = 0; i < Count; i++)
        {
            total += ((PdfString)_decryptor.Encrypt(_plain[i], new ObjectId(i + 1, 0))).Bytes.Length;
        }

        return total;
    }
}
