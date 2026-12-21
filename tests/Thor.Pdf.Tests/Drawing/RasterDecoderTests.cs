// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Thor.Pdf.Document;
using Thor.Pdf.Drawing;
using static Thor.Pdf.Tests.Drawing.RasterFiles;

namespace Thor.Pdf.Tests.Drawing;

/// <summary>The TIFF, BMP and GIF decoders, on files the tests write (<see cref="RasterFiles"/>).</summary>
public sealed class RasterDecoderTests
{
    private const int Short = 3;
    private const int Long = 4;

    private static (int, int, long[]) Tag(int tag, int type, params long[] values) => (tag, type, values);

    /// <summary>The tags of a chunky image in strips of <paramref name="rowsPerStrip"/> rows.</summary>
    private static (int, int, long[])[] Tags(int width, int height, int[] bits, int photometric, int compression, int rowsPerStrip, params (int, int, long[])[] more) =>
    [
        Tag(256, Long, width), Tag(257, Long, height), Tag(258, Short, [.. bits.Select(b => (long)b)]), Tag(259, Short, compression),
        Tag(262, Short, photometric), Tag(277, Short, bits.Length), Tag(278, Long, rowsPerStrip), .. more,
    ];

    /// <summary>Splits rows into strips, each coded by <paramref name="code"/>.</summary>
    private static byte[][] Strips(byte[] data, int stride, int rowsPerStrip, Func<byte[], byte[]> code) =>
        data.Chunk(stride * rowsPerStrip).Select(code).ToArray();

    [Theory]
    [InlineData(1, 1, true)]
    [InlineData(1, 1, false)]
    [InlineData(5, 1, true)]
    [InlineData(5, 2, false)]
    [InlineData(8, 1, false)]
    [InlineData(8, 2, true)]
    [InlineData(32773, 1, true)]
    public void RgbTiff_IsDecoded(int compression, int predictor, bool little)
    {
        var (width, height) = (13, 7);
        var expected = Samples(width, height, 3);
        var stored = (byte[])expected.Clone();
        if (predictor == 2)
        {
            for (var i = stored.Length - 1; i >= 0; i--)
            {
                if (i % (width * 3) >= 3)
                {
                    stored[i] -= stored[i - 3];
                }
            }
        }

        Func<byte[], byte[]> code = compression switch { 5 => data => Lzw(data, gif: false), 8 => Deflate, 32773 => PackBits, _ => data => data };
        var file = Tiff(little, Tags(width, height, [8, 8, 8], 2, compression, 3, Tag(317, Short, predictor)), Strips(stored, width * 3, 3, code));
        var image = TiffDecoder.Decode(file);
        Assert.Equal(("DeviceRGB", 8, width, height), (image.ColorSpace, image.BitsPerComponent, image.Width, image.Height));
        Assert.Equal(expected, image.Samples);
        Assert.Null(image.Alpha);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SixteenBitGreyTiff_KeepsTheHighByte(bool little)
    {
        var (width, height) = (9, 4);
        var stored = new byte[width * height * 2];
        for (var i = 0; i < width * height; i++)
        {
            var value = (ushort)(i * 1999);
            (stored[(2 * i) + (little ? 1 : 0)], stored[(2 * i) + (little ? 0 : 1)]) = ((byte)(value >> 8), (byte)value);
        }

        var image = TiffDecoder.Decode(Tiff(little, Tags(width, height, [16], 1, 1, height), stored));
        Assert.Equal("DeviceGray", image.ColorSpace);
        Assert.Equal(Enumerable.Range(0, width * height).Select(i => (byte)((ushort)(i * 1999) >> 8)), image.Samples);
    }

    [Fact]
    public void WhiteIsZeroGreyTiff_IsInverted()
    {
        var stored = Samples(6, 5, 1);
        var image = TiffDecoder.Decode(Tiff(true, Tags(6, 5, [8], 0, 1, 5), stored));
        Assert.Equal(stored.Select(value => (byte)(255 - value)), image.Samples);
    }

    [Fact]
    public void FourBitPaletteTiff_IsTurnedIntoRgb()
    {
        var (width, height) = (5, 3);
        var indices = Enumerable.Range(0, width * height).Select(i => (byte)(i % 16)).ToArray();
        var stored = new byte[3 * height]; // Rows of five 4-bit indices: three bytes each.
        for (var i = 0; i < indices.Length; i++)
        {
            stored[(i / width * 3) + (i % width / 2)] |= (byte)(indices[i] << (i % width % 2 == 0 ? 4 : 0));
        }

        var map = Enumerable.Range(0, 48).Select(i => (long)(i * 1300)).ToArray(); // Reds, then greens, then blues.
        var image = TiffDecoder.Decode(Tiff(false, Tags(width, height, [4], 3, 1, height, Tag(320, Short, map)), stored));
        Assert.Equal("DeviceRGB", image.ColorSpace);
        Assert.Equal(indices.SelectMany(index => new[] { (byte)(map[index] >> 8), (byte)(map[16 + index] >> 8), (byte)(map[32 + index] >> 8) }), image.Samples);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(1)]
    public void RgbaTiff_SplitsItsAlpha(int kind)
    {
        var (width, height) = (7, 3);
        var stored = Samples(width, height, 4);
        var image = TiffDecoder.Decode(Tiff(true, Tags(width, height, [8, 8, 8, 8], 2, 1, height, Tag(338, Short, kind)), stored));
        Assert.Equal(stored.Where((_, i) => i % 4 == 3), image.Alpha!);
        for (var i = 0; i < width * height * 3; i++)
        {
            var (value, alpha) = (stored[(i / 3 * 4) + (i % 3)], stored[(i / 3 * 4) + 3]);
            var straight = kind == 1 && alpha is > 0 and < 255 ? Math.Min(255, value * 255 / alpha) : value;
            Assert.Equal(straight, image.Samples[i]);
        }
    }

    [Fact]
    public void TiledTiff_IsCutToItsSize()
    {
        var (width, height, tile) = (20, 18, 16);
        var expected = Samples(width, height, 3);
        var tiles = new List<byte[]>();
        for (var ty = 0; ty < height; ty += tile)
        {
            for (var tx = 0; tx < width; tx += tile)
            {
                var data = new byte[tile * tile * 3];
                for (var y = 0; y < tile && ty + y < height; y++)
                {
                    for (var x = 0; x < tile && tx + x < width; x++)
                    {
                        expected.AsSpan((((ty + y) * width) + tx + x) * 3, 3).CopyTo(data.AsSpan(((y * tile) + x) * 3));
                    }
                }

                tiles.Add(Deflate(data));
            }
        }

        var tags = Tags(width, height, [8, 8, 8], 2, 8, height, Tag(322, Short, tile), Tag(323, Short, tile)).Where(tag => tag.Item1 != 278).ToArray();
        Assert.Equal(expected, TiffDecoder.Decode(Tiff(true, tags, [.. tiles])).Samples);
    }

    [Fact]
    public void CmykTiff_KeepsItsInks()
    {
        var stored = Samples(5, 4, 4);
        var image = TiffDecoder.Decode(Tiff(true, Tags(5, 4, [8, 8, 8, 8], 5, 5, 2), Strips(stored, 20, 2, data => Lzw(data, gif: false))));
        Assert.Equal("DeviceCMYK", image.ColorSpace);
        Assert.Equal(stored, image.Samples);
    }

    /// <summary>The page the CCITT strips below code, 100 by 6: true for a black pixel.</summary>
    private static bool Black(int x, int y) => (x * x + (y * 7)) % 61 < 9 || ((x / 30) + y) % 4 == 0 || x == y * 5;

    // Strips libtiff (through Pillow) wrote for that page, black is zero (photometric interpretation 1).
    [Theory]
    [InlineData(4, 0, "2066470608e670c8e0c11c5052f11cc8e323e47612458e71c1021684e3918e71d91d03084a1d238e22cbe8442084c3c444448f97388e50e50e4c76222781c8e88e88e647314a2222247148f91c423c470a478108882058e4d43411e2e1562223b23b80080080")]
    [InlineData(3, 0, "0010331c181cf0c706071478005e1cc718f8ec721d8f8e31c4810718f8ec7470013518f8f8e0efb838e6398d6e60026a083a1d0e6398d038e874398e7663800818a3e3883c3851e1c41f1c1c7001350d03ce147870d71e1d9c")]
    [InlineData(3, 1, "0018198e0c0e786383038a3c0022f11cc8e323e47612458e71c1021684e3918e71d91d030019a8c7c7c7077dc1c731cc6b73001447287287263b1113c0e4744744732398a5001818a3e3883c3851e1c41f1c1c70011350d0478b8558888ec8ee")]
    [InlineData(2, 0, "0331c181cf0c706071478078731c63e3b1c8763e38c712041c63e3b1d1c03518f8f8e0efb838e6398d6e6035041d0e8731cc681c743a1cc73b31c003147c7107870a3c3883e3838e350d03ce147870d71e1d9c")]
    public void CcittTiff_IsDecoded_OneBitAPixel(int compression, int options, string strip)
    {
        var (width, height) = (100, 6);
        var image = TiffDecoder.Decode(Tiff(true, Tags(width, height, [1], 1, compression, height, Tag(292, Long, options)), Convert.FromHexString(strip)));
        Assert.Equal(("DeviceGray", 1), (image.ColorSpace, image.BitsPerComponent));
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var white = ((image.Samples[(y * 13) + (x / 8)] >> (7 - (x % 8))) & 1) == 1;
                Assert.True(white != Black(x, y), $"pixel ({x}, {y})");
            }
        }
    }

    [Fact]
    public void BilevelTiff_WithItsBitsReversed_IsRead()
    {
        byte[] rows = [0b1100_0001, 0b1010_0000, 0b0000_1111, 0b0001_0000]; // Two rows of ten pixels, white is zero.
        var reversed = rows.Select(b => (byte)((b * 0x0202020202UL & 0x010884422010UL) % 1023)).ToArray();
        var image = TiffDecoder.Decode(Tiff(true, Tags(10, 2, [1], 0, 1, 2, Tag(266, Short, 2)), reversed));
        Assert.Equal(rows.Select(b => (byte)~b), image.Samples);
    }

    [Fact]
    public void TiffOrientation_TurnsTheImage()
    {
        var file = Tiff(true, Tags(6, 3, [8], 1, 1, 3, Tag(274, Short, 6)), Samples(6, 3, 1));
        var image = PdfImage.FromBytes(file);
        Assert.Equal((3, 6), (image.Width, image.Height));
    }

    [Theory]
    [InlineData(6)] // JPEG
    [InlineData(34712)] // JPEG 2000
    public void TiffOfAnotherCompression_IsRefused(int compression) =>
        Assert.Throws<PdfUnsupportedFeatureException>(() => PdfImage.FromBytes(Tiff(true, Tags(2, 2, [8], 1, compression, 2), [1, 2, 3, 4])));

    [Fact]
    public void Bmp24_BottomUp_WithPaddedRows_IsDecoded()
    {
        var (width, height) = (5, 3);
        var expected = Samples(width, height, 3);
        var stride = 16; // Five pixels of three bytes, padded to four.
        var pixels = new byte[stride * height];
        for (var i = 0; i < width * height; i++)
        {
            var at = ((height - 1 - (i / width)) * stride) + (i % width * 3);
            (pixels[at], pixels[at + 1], pixels[at + 2]) = (expected[(3 * i) + 2], expected[(3 * i) + 1], expected[3 * i]);
        }

        var image = BmpDecoder.Decode(Bmp(width, height, 24, 0, [], pixels));
        Assert.Equal(expected, image.Samples);
        Assert.Null(image.Alpha);
    }

    [Fact]
    public void Bmp32_WithAnAlphaMask_IsDecoded_TopDown()
    {
        var (width, height) = (4, 2);
        var stored = Samples(width, height, 4);
        var image = BmpDecoder.Decode(Bmp(width, -height, 32, 3, [], stored, header: 124, masks: [0xFF, 0xFF00, 0xFF0000, 0xFF000000]));
        Assert.Equal(stored.Where((_, i) => i % 4 != 3), image.Samples);
        Assert.Equal(stored.Where((_, i) => i % 4 == 3), image.Alpha!);
    }

    [Fact]
    public void Bmp32_WhoseAlphaIsAllZero_IsOpaque()
    {
        var stored = Samples(4, 2, 4).Select((value, i) => i % 4 == 3 ? (byte)0 : value).ToArray();
        Assert.Null(BmpDecoder.Decode(Bmp(4, 2, 32, 3, [], stored, header: 124, masks: [0xFF0000, 0xFF00, 0xFF, 0xFF000000])).Alpha);
    }

    [Fact]
    public void Bmp16_565_IsScaledToEightBits()
    {
        ushort[] values = [0xFFFF, 0xF800, 0x07E0, 0x001F];
        var pixels = values.SelectMany(BitConverter.GetBytes).ToArray();
        var image = BmpDecoder.Decode(Bmp(4, 1, 16, 3, [], pixels, masks: [0xF800, 0x07E0, 0x001F]));
        Assert.Equal<byte>([255, 255, 255, 255, 0, 0, 0, 255, 0, 0, 0, 255], image.Samples);
    }

    [Fact]
    public void Bmp1And8_ReadTheirPalette()
    {
        byte[] palette = [10, 20, 30, 0, 200, 150, 100, 0]; // Blue, green, red, unused.
        var oneBit = BmpDecoder.Decode(Bmp(3, 1, 1, 0, palette, [0b0100_0000, 0, 0, 0]));
        Assert.Equal<byte>([30, 20, 10, 100, 150, 200, 30, 20, 10], oneBit.Samples);
        var eightBit = BmpDecoder.Decode(Bmp(2, 1, 8, 0, palette, [1, 0, 0, 0]));
        Assert.Equal<byte>([100, 150, 200, 30, 20, 10], eightBit.Samples);
    }

    [Fact]
    public void BmpRle8_IsDecoded()
    {
        // A 4 by 2 bitmap, bottom-up: the bottom row a run of three of colour 1 then one of colour 0, the top row absolute 1, 0, 1, 1.
        byte[] pixels = [3, 1, 1, 0, 0, 0, 0, 4, 1, 0, 1, 1, 0, 1];
        var image = BmpDecoder.Decode(Bmp(4, 2, 8, 1, [0, 0, 0, 0, 255, 128, 0, 0], pixels));
        byte[] blue = [0, 128, 255], black = [0, 0, 0];
        Assert.Equal<byte[]>([.. blue, .. black, .. blue, .. blue, .. blue, .. blue, .. blue, .. black], image.Samples);
    }

    private static readonly byte[] GifPalette = [.. Enumerable.Range(0, 768).Select(i => (byte)(i * 7))];

    private static IEnumerable<byte> Colours(IEnumerable<byte> indices) => indices.SelectMany(index => GifPalette.AsSpan(index * 3, 3).ToArray());

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Gif_FirstFrame_IsDecoded(bool interlaced)
    {
        var (width, height) = (300, 11); // Wider than 255 pixels, and more than one sub-block of data.
        var indices = Samples(width, height, 1);
        var stored = indices;
        if (interlaced)
        {
            int[] rows = [.. new[] { (0, 8), (4, 8), (2, 4), (1, 2) }.SelectMany(pass => Enumerable.Range(0, height).Where(y => y >= pass.Item1 && (y - pass.Item1) % pass.Item2 == 0))];
            stored = [.. rows.SelectMany(y => indices.AsSpan(y * width, width).ToArray())];
        }

        var other = new byte[width * height];
        var file = Gif(width, height, GifPalette, (0, 0, width, height, stored, interlaced, -1), (0, 0, width, height, other, false, -1));
        var image = GifDecoder.Decode(file);
        Assert.Equal(Colours(indices), image.Samples);
        Assert.Null(image.Alpha);
    }

    [Fact]
    public void GifTransparency_AndTheScreenAroundTheFrame_BecomeAlpha()
    {
        byte[] indices = [1, 5, 2, 5];
        var image = GifDecoder.Decode(Gif(3, 3, GifPalette, (1, 1, 2, 2, indices, false, 5)));
        Assert.Equal<byte>([0, 0, 0, 0, 255, 0, 0, 255, 0], image.Alpha!);
        Assert.Equal(Colours([1]), image.Samples.AsSpan(4 * 3, 3).ToArray());
        Assert.Equal(Colours([2]), image.Samples.AsSpan(7 * 3, 3).ToArray());
    }

    [Fact]
    public void TiffBmpAndGif_AreDrawn()
    {
        var bilevel = Tiff(true, Tags(100, 6, [1], 1, 4, 6), Convert.FromHexString("2066470608e670c8e0c11c5052f11cc8e323e47612458e71c1021684e3918e71d91d03084a1d238e22cbe8442084c3c444448f97388e50e50e4c76222781c8e88e88e647314a2222247148f91c423c470a478108882058e4d43411e2e1562223b23b80080080"));
        var bmp = Bmp(5, 3, 24, 0, [], new byte[48]);
        var gif = Gif(3, 3, GifPalette, (0, 0, 3, 3, [1, 5, 2, 5, 1, 1, 1, 1, 1], false, 5));
        using var document = PdfDocument.Create();
        document.AddBlankPage(300, 200);
        using (var canvas = document.DrawOnPage(0))
        {
            foreach (var data in new[] { bilevel, bmp, gif })
            {
                var image = PdfImage.FromBytes(data);
                canvas.DrawImage(image, 10, 10, image.Width, image.Height);
            }
        }

        using var output = new MemoryStream();
        document.Save(output);
        using var reread = PdfDocument.Open(output.ToArray());
        var drawn = reread.Pages[0].GetImages();
        Assert.Equal(
            [(100, 1, "DeviceGray"), (5, 8, "DeviceRGB"), (3, 8, "DeviceRGB")],
            drawn.Select(image => (image.Width, image.BitsPerComponent, image.ColorSpace)).OrderByDescending(image => image.Width));
        Assert.Contains("/SMask", System.Text.Encoding.Latin1.GetString(output.ToArray())); // The GIF's transparent colour.
    }

    [Fact]
    public void TruncatedFiles_AreRefusedOrDecodedInPart()
    {
        byte[][] files =
        [
            Tiff(true, Tags(100, 6, [1], 1, 4, 6), Convert.FromHexString("2066470608e670c8e0c11c5052f11cc8e323e47612458e71c1021684e3918e71d91d03")),
            Tiff(false, Tags(13, 7, [8, 8, 8], 2, 5, 3), Strips(Samples(13, 7, 3), 39, 3, data => Lzw(data, gif: false))),
            Bmp(5, 3, 24, 0, [], new byte[48]),
            Gif(3, 3, GifPalette, (0, 0, 3, 3, [1, 5, 2, 5, 1, 1, 1, 1, 1], true, 5)),
        ];
        foreach (var data in files)
        {
            for (var length = 0; length < data.Length; length++)
            {
                try
                {
                    PdfImage.FromBytes(data.AsSpan(0, length));
                }
                catch (Exception error) when (error is InvalidDataException or PdfUnsupportedFeatureException or PdfLimitExceededException)
                {
                }
            }
        }
    }

    [Fact]
    public void TheSize_IsReadWithoutDecoding()
    {
        Assert.Equal((100L, 6L), TiffDecoder.Size(Tiff(false, Tags(100, 6, [1], 1, 4, 6), [0])));
        Assert.Equal((5L, 3L), BmpDecoder.Size(Bmp(5, -3, 24, 0, [], new byte[48])));
        Assert.Equal((3L, 3L), GifDecoder.Size(Gif(3, 3, GifPalette)));
        Assert.Null(GifDecoder.Size(Bmp(5, 3, 24, 0, [], new byte[48])));
    }

    [Fact]
    public void AnotherFormat_IsRefused() =>
        Assert.Throws<PdfUnsupportedFeatureException>(() => PdfImage.FromBytes("not an image"u8));
}
