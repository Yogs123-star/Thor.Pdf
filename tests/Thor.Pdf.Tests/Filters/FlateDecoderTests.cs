// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using System.IO.Compression;
using System.Text;
using Thor.Pdf.Document;
using Thor.Pdf.Filters;
using Thor.Pdf.Tests.TestSupport;

namespace Thor.Pdf.Tests.Filters;

/// <summary>
/// Locks the output of <see cref="FlateDecoder"/> before its buffers change (OPT-17): streams longer than one read,
/// truncated or corrupted anywhere, the raw deflate fallback, and the decoded size limit. Damaged streams are compared
/// with <see cref="ReferenceDecode"/>, the decoder as it was written first: what survives the damage depends on where
/// each read of the decompressor stops, so it must not change either.
/// </summary>
public sealed class FlateDecoderTests
{
    private const long NoLimit = long.MaxValue;
    private const int ReferenceReadSize = 81920;

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(81919)]
    [InlineData(81920)]
    [InlineData(81921)]
    [InlineData(163840)]
    [InlineData(300_000)]
    public void Decode_RoundTripsStreamsShorterAndLongerThanOneRead(int length)
    {
        var data = Text(length, seed: length);
        Assert.Equal(data, FlateDecoder.Decode(TestPdfBuilder.Deflate(data), NoLimit));
    }

    [Fact]
    public void Decode_TruncatedAnywhere_KeepsWhatTheReferenceKeeps()
    {
        var compressed = TestPdfBuilder.Deflate(Text(250_000, seed: 7));
        foreach (var cut in CutPoints(compressed.Length))
        {
            var truncated = compressed[..cut];
            AssertSameAsReference(truncated, NoLimit, $"cut at {cut} of {compressed.Length}");
        }
    }

    [Fact]
    public void Decode_CorruptedAnywhere_KeepsWhatTheReferenceKeeps()
    {
        var compressed = TestPdfBuilder.Deflate(Text(250_000, seed: 11));
        foreach (var position in CutPoints(compressed.Length).Where(p => p < compressed.Length))
        {
            var corrupted = (byte[])compressed.Clone();
            corrupted[position] ^= 0x5A;
            AssertSameAsReference(corrupted, NoLimit, $"byte {position} of {compressed.Length} flipped");
        }
    }

    /// <summary>A prefix stops inflating once that many bytes are out, and never exceeds the data (OPT-19).</summary>
    [Theory]
    [InlineData(1704, 21033)]
    [InlineData(81921, 100_000)]
    [InlineData(5000, 3000)]
    public void Decode_WithAPrefix_ReturnsOnlyThatPrefix(int prefix, int length)
    {
        var data = Text(length, seed: prefix);
        var damaged = TestPdfBuilder.Deflate(data);
        damaged[0] = 0;
        damaged[1] = 0;
        Assert.Equal(data[..Math.Min(prefix, length)], FlateDecoder.Decode(TestPdfBuilder.Deflate(data), NoLimit, prefix));
        Assert.Equal(data[..Math.Min(prefix, length)], FlateDecoder.Decode(damaged, NoLimit, prefix));
    }

    /// <summary>Data read in place inside a larger array (OPT-25) decodes only its own bytes, with or without its zlib header.</summary>
    [Theory]
    [InlineData(false, long.MaxValue)]
    [InlineData(true, long.MaxValue)]
    [InlineData(false, 1704)]
    [InlineData(true, 1704)]
    public void Decode_InsideALargerArray_ReadsOnlyItsSlice(bool damagedHeader, long prefix)
    {
        var data = Text(21033, seed: 9);
        var compressed = TestPdfBuilder.Deflate(data);
        if (damagedHeader)
        {
            compressed[0] = 0;
            compressed[1] = 0;
        }

        byte[] file = [.. TestPdfBuilder.Deflate(Text(500, seed: 1)), .. compressed, .. TestPdfBuilder.Deflate(Text(500, seed: 2))];
        var slice = new ReadOnlyMemory<byte>(file, file.Length - compressed.Length - TestPdfBuilder.Deflate(Text(500, seed: 2)).Length, compressed.Length);
        Assert.Equal(data[..(int)Math.Min(prefix, data.Length)], FlateDecoder.Decode(slice, NoLimit, prefix));
    }

    [Fact]
    public void Decode_WithAPrefix_IgnoresTheLimitBeyondIt()
    {
        var compressed = TestPdfBuilder.Deflate(Text(200_000, seed: 5));
        Assert.Equal(2000, FlateDecoder.Decode(compressed, 100_000, 2000).Length);
    }

    [Fact]
    public void Decode_DamagedZlibHeader_FallsBackToRawDeflate()
    {
        var data = Text(100_000, seed: 3);
        var damaged = TestPdfBuilder.Deflate(data);
        damaged[0] = 0;
        damaged[1] = 0;
        Assert.Equal(data, FlateDecoder.Decode(damaged, NoLimit));
        AssertSameAsReference(damaged, NoLimit, "damaged header");
    }

    [Fact]
    public void Decode_GarbageAndTinyInputs_GiveWhatTheReferenceGives()
    {
        byte[][] inputs = [[], [0x78], [0x78, 0x9C], [0x78, 0x9C, 0xFF], [0x01, 0x02, 0x03, 0x04, 0x05], Encoding.ASCII.GetBytes("not compressed at all")];
        foreach (var input in inputs)
        {
            AssertSameAsReference(input, NoLimit, Convert.ToHexString(input));
        }
    }

    [Theory]
    [InlineData(100_000, 100_000, false)]
    [InlineData(100_000, 99_999, true)]
    [InlineData(1_000_000, 300_000, true)]
    [InlineData(1_000_000, 1_000_000, false)]
    public void Decode_EnforcesTheDecodedSizeLimit(int length, long limit, bool throws)
    {
        var compressed = TestPdfBuilder.Deflate(new byte[length]);
        if (throws)
        {
            Assert.Throws<PdfLimitExceededException>(() => FlateDecoder.Decode(compressed, limit));
            Assert.Throws<PdfLimitExceededException>(() => ReferenceDecode(compressed, limit));
        }
        else
        {
            Assert.Equal(length, FlateDecoder.Decode(compressed, limit).Length);
        }
    }

    [Fact]
    public void Decode_EnforcesTheLimitOnTheRawDeflateFallbackToo()
    {
        var bomb = TestPdfBuilder.Deflate(new byte[2_000_000]);
        bomb[0] = 0;
        bomb[1] = 0;
        Assert.Throws<PdfLimitExceededException>(() => FlateDecoder.Decode(bomb, 500_000));
    }

    [Fact]
    public void Document_RejectsAPageWhoseContentDecodesBeyondTheLimit()
    {
        var bomb = TestDocuments.TextAt(72, 700, "bomb") + new string(' ', 400_000);
        var bytes = TestDocuments.Create([bomb], compress: true);
        using var limited = PdfDocument.Open(bytes, new PdfOpenOptions { MaxDecodedStreamBytes = 200_000 });
        Assert.Throws<PdfLimitExceededException>(() => limited.Pages[0].GetText());
        using var open = PdfDocument.Open(bytes);
        Assert.Equal("bomb", open.Pages[0].ExtractText());
    }

    /// <summary>
    /// Decoding a small stream allocates no 80 KiB read buffer: that buffer, allocated for every stream, was 84 % of
    /// the bytes of the small pages benchmark (OPT-17). What remains is the growing output and the decompressor:
    /// 88,368 bytes before, 6,424 after.
    /// </summary>
    [OptimizedBuildFact]
    public void Decode_AllocatesNoReadBufferPerStream()
    {
        var compressed = TestPdfBuilder.Deflate(Text(3000, seed: 5));
        FlateDecoder.Decode(compressed, NoLimit);

        var before = GC.GetAllocatedBytesForCurrentThread();
        FlateDecoder.Decode(compressed, NoLimit);
        var bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(bytes < 8_192,string.Create(CultureInfo.InvariantCulture, $"{bytes} bytes allocated to decode 3000 bytes."));
    }

    private static void AssertSameAsReference(byte[] input, long limit, string label)
    {
        var expected = Capture(() => ReferenceDecode(input, limit));
        var actual = Capture(() => FlateDecoder.Decode(input, limit));
        Assert.True(expected.Error == actual.Error, $"{label}: {actual.Error ?? "no error"} instead of {expected.Error ?? "no error"}.");
        Assert.True(expected.Output.AsSpan().SequenceEqual(actual.Output), $"{label}: {actual.Output.Length} bytes instead of {expected.Output.Length}.");
    }

    private static (byte[] Output, string? Error) Capture(Func<byte[]> decode)
    {
        try
        {
            return (decode(), null);
        }
        catch (Exception ex) when (ex is IOException or PdfException)
        {
            return ([], ex.GetType().Name);
        }
    }

    /// <summary>Cut points spread over the data, plus the first and last few bytes.</summary>
    private static IEnumerable<int> CutPoints(int length) =>
        Enumerable.Range(0, 8)
            .Concat(Enumerable.Range(1, 60).Select(i => (int)((long)length * i / 61)))
            .Concat(Enumerable.Range(length - 8, 9))
            .Where(p => p >= 0 && p <= length)
            .Distinct();

    /// <summary>Words drawn at random from a small vocabulary: compressible, but not one long run.</summary>
    private static byte[] Text(int length, int seed)
    {
        string[] words = ["BT", "/F1", "12", "Tf", "(Lorem", "ipsum)", "Tj", "ET", "0.5", "-250", "TJ", "q", "Q", "cm", "\n"];
        var random = new Random(seed);
        var text = new StringBuilder(length + 16);
        while (text.Length < length)
        {
            text.Append(words[random.Next(words.Length)]).Append(' ');
        }

        return Encoding.ASCII.GetBytes(text.ToString(0, length));
    }

    /// <summary>The decoder as first written: a fresh 80 KiB buffer per read loop, copied into a growing stream.</summary>
    private static byte[] ReferenceDecode(byte[] data, long maxDecodedBytes)
    {
        var output = new MemoryStream();
        if (ReferenceInflate(new ZLibStream(new MemoryStream(data), CompressionMode.Decompress), output, maxDecodedBytes))
        {
            return output.ToArray();
        }

        if (output.Length == 0 && data.Length > 2)
        {
            var raw = new MemoryStream();
            ReferenceInflate(new DeflateStream(new MemoryStream(data, 2, data.Length - 2), CompressionMode.Decompress), raw, maxDecodedBytes);
            return raw.ToArray();
        }

        return output.ToArray();
    }

    private static bool ReferenceInflate(Stream decompressor, MemoryStream output, long maxDecodedBytes)
    {
        using (decompressor)
        {
            var buffer = new byte[ReferenceReadSize];
            try
            {
                int read;
                while ((read = decompressor.Read(buffer, 0, buffer.Length)) > 0)
                {
                    StreamDecoder.EnsureWithinLimit(output.Length + read, maxDecodedBytes);
                    output.Write(buffer, 0, read);
                }

                return true;
            }
            catch (InvalidDataException)
            {
                return false;
            }
        }
    }
}
