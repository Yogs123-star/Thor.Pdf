// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Text;
using Thor.Pdf.Filters;
using Thor.Pdf.Objects;
using Thor.Pdf.Parsing;
using Thor.Pdf.Tests.TestSupport;

namespace Thor.Pdf.Tests.Filters;

public sealed class FilterTests
{
    private const long Limit = 1 << 20;

    private static PdfStream Stream(string dictionary, byte[] data) =>
        new(Assert.IsType<PdfDictionary>(new PdfObjectParser(new PdfLexer(Encoding.Latin1.GetBytes(dictionary))).ReadObject()), data);

    [Fact]
    public void Flate_RoundTrips()
    {
        var data = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("BT /F1 12 Tf (Hello) Tj ET ", 50)));
        var decoded = StreamDecoder.Decode(Stream("<< /Filter /FlateDecode >>", TestPdfBuilder.Deflate(data)), DirectObjectResolver.Instance, Limit);
        Assert.Equal(data, decoded);
    }

    [Fact]
    public void Flate_KeepsDataDecodedBeforeCorruption()
    {
        var data = Encoding.ASCII.GetBytes(new string('x', 5000));
        var compressed = TestPdfBuilder.Deflate(data);
        var truncated = compressed[..^4];
        var decoded = FlateDecoder.Decode(truncated, Limit);
        Assert.True(decoded.Length > 0);
        Assert.All(decoded, b => Assert.Equal((byte)'x', b));
    }

    [Fact]
    public void Flate_EnforcesTheDecodedSizeLimit()
    {
        var bomb = TestPdfBuilder.Deflate(new byte[200_000]);
        Assert.Throws<PdfLimitExceededException>(() => FlateDecoder.Decode(bomb, 100_000));
    }

    [Fact]
    public void Flate_AppliesPngPredictor()
    {
        byte[] encoded = [2, 1, 2, 3, 2, 1, 1, 1];
        var decoded = StreamDecoder.Decode(
            Stream("<< /Filter /FlateDecode /DecodeParms << /Predictor 12 /Columns 3 >> >>", TestPdfBuilder.Deflate(encoded)),
            DirectObjectResolver.Instance,
            Limit);
        Assert.Equal(new byte[] { 1, 2, 3, 2, 3, 4 }, decoded);
    }

    [Theory]
    [InlineData(1, new byte[] { 1, 1, 1 }, new byte[] { 1, 2, 3 })]
    [InlineData(3, new byte[] { 4, 4, 4 }, new byte[] { 4, 6, 7 })]
    [InlineData(4, new byte[] { 4, 4, 4 }, new byte[] { 4, 8, 12 })]
    public void PngPredictor_DecodesSubAverageAndPaeth(byte filter, byte[] row, byte[] expected)
    {
        var parameters = Assert.IsType<PdfDictionary>(new PdfObjectParser(new PdfLexer("<< /Predictor 15 /Columns 3 >>"u8.ToArray())).ReadObject());
        var decoded = PredictorDecoder.Apply([filter, .. row], parameters, DirectObjectResolver.Instance);
        Assert.Equal(expected, decoded);
    }

    [Fact]
    public void TiffPredictor_AddsLeftNeighbour()
    {
        var parameters = Assert.IsType<PdfDictionary>(new PdfObjectParser(new PdfLexer("<< /Predictor 2 /Columns 3 >>"u8.ToArray())).ReadObject());
        Assert.Equal(new byte[] { 5, 6, 8 }, PredictorDecoder.Apply([5, 1, 2], parameters, DirectObjectResolver.Instance));
    }

    [Fact]
    public void Lzw_DecodesTheExampleOfTheSpecification()
    {
        // ISO 32000-1, 7.4.4.2: "-----A---B" encodes to 80 0B 60 50 22 0C 0C 85 01.
        byte[] encoded = [0x80, 0x0B, 0x60, 0x50, 0x22, 0x0C, 0x0C, 0x85, 0x01];
        Assert.Equal("-----A---B", Encoding.ASCII.GetString(LzwDecoder.Decode(encoded, true, Limit)));
    }

    [Fact]
    public void AsciiHex_DecodesAndStopsAtEndMarker()
    {
        Assert.Equal("Hi!", Encoding.ASCII.GetString(AsciiHexDecoder.Decode("48 69 2>ignored"u8.ToArray())[..2]) + "!");
        Assert.Equal(new byte[] { 0x48, 0x69, 0x20 }, AsciiHexDecoder.Decode("486 92>"u8.ToArray()));
    }

    [Fact]
    public void Ascii85_DecodesGroupsZerosAndPartialGroup()
    {
        Assert.Equal("Man ", Encoding.ASCII.GetString(Ascii85Decoder.Decode("9jqo^~>"u8.ToArray())));
        Assert.Equal(new byte[] { 0, 0, 0, 0 }, Ascii85Decoder.Decode("z~>"u8.ToArray()));
        Assert.Equal("Ma", Encoding.ASCII.GetString(Ascii85Decoder.Decode("<~9jn~>"u8.ToArray())));
    }

    [Fact]
    public void RunLength_DecodesLiteralAndRepeatedRuns()
    {
        byte[] encoded = [2, (byte)'a', (byte)'b', (byte)'c', 254, (byte)'z', 128, (byte)'q'];
        Assert.Equal("abczzz", Encoding.ASCII.GetString(RunLengthDecoder.Decode(encoded, Limit)));
    }

    [Fact]
    public void Decode_AppliesFilterChainsInOrder()
    {
        var hex = Encoding.ASCII.GetBytes(Convert.ToHexString(TestPdfBuilder.Deflate("chained"u8.ToArray())) + ">");
        var decoded = StreamDecoder.Decode(Stream("<< /Filter [/AHx /Fl] >>", hex), DirectObjectResolver.Instance, Limit);
        Assert.Equal("chained", Encoding.ASCII.GetString(decoded));
    }

    /// <summary>Only a last Flate filter without parameters stops at the prefix; the others decode in full (OPT-19).</summary>
    [Fact]
    public void Decode_WithAPrefix_StopsOnlyTheLastPlainFlateFilter()
    {
        var text = "chained"u8.ToArray();
        var hex = Encoding.ASCII.GetBytes(Convert.ToHexString(TestPdfBuilder.Deflate(text)) + ">");
        Assert.Equal("cha", Encoding.ASCII.GetString(StreamDecoder.Decode(Stream("<< /Filter [/AHx /Fl] >>", hex), DirectObjectResolver.Instance, Limit, 3)));
        Assert.Equal("chained", Encoding.ASCII.GetString(StreamDecoder.Decode(Stream("<< /Filter [/Fl /AHx] >>", TestPdfBuilder.Deflate(Encoding.ASCII.GetBytes(Convert.ToHexString(text) + ">"))), DirectObjectResolver.Instance, Limit, 3)));

        byte[] encoded = [2, 1, 2, 3, 2, 1, 1, 1];
        var predicted = Stream("<< /Filter /FlateDecode /DecodeParms << /Predictor 12 /Columns 3 >> >>", TestPdfBuilder.Deflate(encoded));
        Assert.Equal(new byte[] { 1, 2, 3, 2, 3, 4 }, StreamDecoder.Decode(predicted, DirectObjectResolver.Instance, Limit, 3));
    }

    [Fact]
    public void Decode_LeavesImageDataEncodedAndRejectsUnknownFilters()
    {
        byte[] jpeg = [0xFF, 0xD8, 0xFF];
        Assert.Equal(jpeg, StreamDecoder.Decode(Stream("<< /Filter /DCTDecode >>", jpeg), DirectObjectResolver.Instance, Limit));
        Assert.Throws<PdfUnsupportedFeatureException>(() => StreamDecoder.Decode(Stream("<< /Filter /MadeUpDecode >>", jpeg), DirectObjectResolver.Instance, Limit));
    }
}
