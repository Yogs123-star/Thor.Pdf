// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Buffers;
using System.Security.Cryptography;
using System.Text;

namespace Thor.Pdf.Writing;

/// <summary>Buffered bytes going to a stream, with the count written so far for the cross-reference offsets.</summary>
internal sealed class PdfOutput : IDisposable
{
    private readonly Stream _stream;
    // Rented: an output is made per object stream too, and 64 KB each was a tenth of what an HTML conversion allocated.
    private byte[] _buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
    private int _used;

    /// <summary>The hash of the bytes written so far, when asked for.</summary>
    private readonly IncrementalHash? _hash;

    public PdfOutput(Stream stream, bool hashed = false)
    {
        _stream = stream;
        _hash = hashed ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256) : null;
    }

    /// <summary>The number of bytes written so far, buffered ones included.</summary>
    public long Position { get; private set; }

    public void Write(byte value)
    {
        if (_used == _buffer.Length)
        {
            Flush();
        }

        _buffer[_used++] = value;
        Position++;
    }

    public void Write(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length > _buffer.Length - _used)
        {
            Flush();
            if (bytes.Length > _buffer.Length)
            {
                _stream.Write(bytes);
                _hash?.AppendData(bytes);
                Position += bytes.Length;
                return;
            }
        }

        bytes.CopyTo(_buffer.AsSpan(_used));
        _used += bytes.Length;
        Position += bytes.Length;
    }

    /// <summary>Writes text made of characters up to U+00FF, one byte each.</summary>
    public void Write(string text)
    {
        if (text.Length <= 256)
        {
            Span<byte> bytes = stackalloc byte[text.Length];
            Encoding.Latin1.GetBytes(text, bytes);
            Write(bytes);
        }
        else
        {
            Write(Encoding.Latin1.GetBytes(text));
        }
    }

    /// <summary>Writes ASCII characters, one byte each.</summary>
    public void WriteAscii(ReadOnlySpan<char> text)
    {
        if (text.Length > _buffer.Length - _used)
        {
            Flush();
        }

        // Text this long only comes from callers formatting a few numbers.
        var written = Encoding.Latin1.GetBytes(text, _buffer.AsSpan(_used));
        _used += written;
        Position += written;
    }

    public void Flush()
    {
        _stream.Write(_buffer, 0, _used);
        _hash?.AppendData(_buffer, 0, _used);
        _used = 0;
    }

    public void Dispose()
    {
        _hash?.Dispose();
        if (_buffer.Length > 0)
        {
            ArrayPool<byte>.Shared.Return(_buffer);
            _buffer = []; // a write after Dispose fails instead of touching an array the pool gave to someone else
        }
    }

    /// <summary>The SHA-256 hash of every byte written so far; the output must have been created hashed.</summary>
    public byte[] Hash()
    {
        Flush();
        return _hash!.GetCurrentHash();
    }
}
