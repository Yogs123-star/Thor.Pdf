// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Buffers;
using System.IO.Compression;
using System.Runtime.InteropServices;

namespace Thor.Pdf.Filters;

/// <summary>zlib/deflate decoding (ISO 32000-1, 7.4.4), tolerant of damaged headers and truncated data.</summary>
internal static class FlateDecoder
{
    private const int ReadSize = 81920;

    /// <summary>Inflates <paramref name="data"/>, stopping once <paramref name="prefixLength"/> bytes are out.</summary>
    /// <remarks>Read in place: a font program of 30 KB, of which 2 KB are inflated, is no longer copied first (OPT-25).</remarks>
    public static byte[] Decode(ReadOnlyMemory<byte> data, long maxDecodedBytes, long prefixLength = long.MaxValue)
    {
        var input = MemoryMarshal.TryGetArray(data, out var segment) ? segment : new ArraySegment<byte>(data.ToArray());
        var output = new MemoryStream();
        if (TryInflate(new ZLibStream(new MemoryStream(input.Array!, input.Offset, input.Count, writable: false), CompressionMode.Decompress), output, maxDecodedBytes, prefixLength))
        {
            return output.ToArray();
        }

        // Some writers omit or damage the 2-byte zlib header: retry as raw deflate.
        if (output.Length == 0 && input.Count > 2)
        {
            var raw = new MemoryStream();
            TryInflate(new DeflateStream(new MemoryStream(input.Array!, input.Offset + 2, input.Count - 2, writable: false), CompressionMode.Decompress), raw, maxDecodedBytes, prefixLength);
            return raw.ToArray();
        }

        return output.ToArray();
    }

    private static bool TryInflate(Stream decompressor, MemoryStream output, long maxDecodedBytes, long prefixLength)
    {
        using (decompressor)
        {
            // Rented, not allocated per stream (OPT-17). Reads keep their size: on corrupt data, the bytes of the
            // failing read are dropped, so what survives depends on where reads stop. Only a prefix shortens the last.
            var buffer = ArrayPool<byte>.Shared.Rent(ReadSize);
            try
            {
                int read;
                while (output.Length < prefixLength
                    && (read = decompressor.Read(buffer, 0, (int)Math.Min(ReadSize, prefixLength - output.Length))) > 0)
                {
                    StreamDecoder.EnsureWithinLimit(output.Length + read, maxDecodedBytes);
                    output.Write(buffer, 0, read);
                }

                return true;
            }
            catch (InvalidDataException)
            {
                // Corrupt or truncated data: keep what was decoded before the damage.
                return false;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }
    }
}
