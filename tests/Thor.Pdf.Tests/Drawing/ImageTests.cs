// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Text;
using Thor.Pdf.Document;
using Thor.Pdf.Drawing;
using Thor.Pdf.Model;
using Thor.Pdf.Tests.TestSupport;

namespace Thor.Pdf.Tests.Drawing;

/// <summary>JPEG and PNG images are read, added once per document as image XObjects, and drawn on pages.</summary>
public sealed class ImageTests
{
    private const int W = 13, H = 7; // Odd sizes, so that every Adam7 pass has ragged edges.

    private static string FixturePath(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "Images", name);

    /// <summary>The sample formulas of Fixtures/src/images.py, for any depth.</summary>
    private static int Sample(int depth, int x, int y, int c) => depth switch
    {
        8 => ((x * 37) + (y * 11) + (c * 71)) % 256,
        16 => ((x * 4099) + (y * 257) + (c * 13001)) % 65536,
        _ => (x + (2 * y) + c) % (1 << depth),
    };

    private static PdfDocument SaveAndOpen(PdfDocument document, PdfSaveOptions? options = null)
    {
        using var output = new MemoryStream();
        document.Save(output, options);
        return PdfDocument.Open(output.ToArray());
    }

    private static PdfDictionary PageObject(PdfDocument document, int index)
    {
        var tree = (PdfDictionary)document.Resolve(document.Catalog["Pages"]);
        return (PdfDictionary)document.Resolve(((PdfArray)document.Resolve(tree["Kids"]))[index]);
    }

    private static PdfDictionary XObjects(PdfDocument document, int page) =>
        (PdfDictionary)document.Resolve(((PdfDictionary)document.Resolve(PageObject(document, page)["Resources"]))["XObject"]);

    private static string Content(PdfDocument document, int page)
    {
        var contents = document.Resolve(PageObject(document, page)["Contents"]);
        var items = contents is PdfArray array ? array.ToArray() : [contents];
        return string.Concat(items.Select(item => Encoding.ASCII.GetString(((PdfStream)document.Resolve(item)).GetData())));
    }

    /// <summary>Draws the image on a blank page, saves, opens again and returns the image object read back.</summary>
    private static (PdfDocument Document, PdfStream Image) DrawnAndReread(PdfImage image, PdfSaveOptions? options = null)
    {
        using var document = PdfDocument.Create();
        document.AddBlankPage(200, 100);
        using (var canvas = document.DrawOnPage(0))
        {
            canvas.DrawImage(image, 10, 20, 100, 50);
        }

        var reread = SaveAndOpen(document, options);
        return (reread, (PdfStream)reread.Resolve(XObjects(reread, 0)["Im1"]));
    }

    private static object? Value(PdfDocument document, PdfStream stream, string key) => document.Resolve(stream.Dictionary[key]) switch
    {
        PdfName name => name.Value,
        PdfNumber number => (int)number.Value,
        PdfArray array => string.Join(' ', array.Select(item => item is PdfName n ? n.Value : item is PdfNumber v ? ((int)v.Value).ToString(System.Globalization.CultureInfo.InvariantCulture) : "?")),
        null or PdfNull => null,
        var other => other.ToString(),
    };

    public static TheoryData<int, int, bool> PngKinds()
    {
        var kinds = new TheoryData<int, int, bool>();
        foreach (var interlaced in new[] { false, true })
        {
            foreach (var (type, depths) in new[] { (0, new[] { 1, 2, 4, 8, 16 }), (2, [8, 16]), (3, [1, 2, 4, 8]), (4, [8, 16]), (6, [8, 16]) })
            {
                foreach (var depth in depths)
                {
                    kinds.Add(type, depth, interlaced);
                }
            }
        }

        return kinds;
    }

    [Theory]
    [MemberData(nameof(PngKinds))]
    public void APng_OfEveryColourTypeAndDepth_IsWrittenWithItsSamples(int colorType, int depth, bool interlaced)
    {
        var colours = Math.Min(1 << depth, 256);
        var palette = colorType == 3 ? Enumerable.Range(0, colours).SelectMany(i => new[] { (byte)(i * 3), (byte)(i * 5), (byte)(i * 7) }).ToArray() : null;
        var png = PngWriter.Write(W, H, colorType, depth, (x, y, c) => Sample(depth, x, y, c), interlaced, palette);
        var image = PdfImage.FromBytes(png);
        Assert.Equal((W, H), (image.Width, image.Height));

        var (document, stream) = DrawnAndReread(image);
        using (document)
        {
            var channels = PngWriter.Channels(colorType);
            var hasAlpha = colorType is 4 or 6;
            var colourChannels = Enumerable.Range(0, hasAlpha ? channels - 1 : channels).ToArray();
            Assert.Equal(PngWriter.Pack(W, H, depth, colourChannels, (x, y, c) => Sample(depth, x, y, c)), stream.GetData());
            Assert.Equal(depth, Value(document, stream, "BitsPerComponent"));
            Assert.Equal((W, H), (Value(document, stream, "Width"), Value(document, stream, "Height")));
            Assert.Equal("Image", Value(document, stream, "Subtype"));
            Assert.Equal(
                colorType switch { 0 or 4 => "DeviceGray", 2 or 6 => "DeviceRGB", _ => $"Indexed DeviceRGB {colours - 1} ?" },
                Value(document, stream, "ColorSpace"));
            if (colorType == 3)
            {
                var space = (PdfArray)document.Resolve(stream.Dictionary["ColorSpace"]);
                Assert.Equal(palette, ((PdfString)document.Resolve(space[3])).Bytes.ToArray());
            }

            if (hasAlpha)
            {
                var mask = (PdfStream)document.Resolve(stream.Dictionary["SMask"]);
                Assert.Equal(PngWriter.Pack(W, H, depth, [channels - 1], (x, y, c) => Sample(depth, x, y, c)), mask.GetData());
                Assert.Equal(depth, Value(document, mask, "BitsPerComponent"));
                Assert.Equal("DeviceGray", Value(document, mask, "ColorSpace"));
                Assert.Equal((W, H), (Value(document, mask, "Width"), Value(document, mask, "Height")));
            }
            else
            {
                Assert.Null(stream.Dictionary["SMask"]);
            }
        }
    }

    [Fact]
    public void APngWithAnOpaqueAlphaChannel_HasNoSoftMask()
    {
        var png = PngWriter.Write(W, H, 6, 8, (x, y, c) => c == 3 ? 255 : Sample(8, x, y, c));
        var (document, stream) = DrawnAndReread(PdfImage.FromBytes(png));
        using (document)
        {
            Assert.Null(stream.Dictionary["SMask"]);
            Assert.Equal(PngWriter.Pack(W, H, 8, [0, 1, 2], (x, y, c) => Sample(8, x, y, c)), stream.GetData());
        }
    }

    [Fact]
    public void APaletteWithTransparency_GetsASoftMaskOfEachPixelsAlpha()
    {
        var palette = Enumerable.Range(0, 16).SelectMany(i => new[] { (byte)i, (byte)i, (byte)i }).ToArray();
        byte[] levels = [0, 128, 255, 7]; // Indexes past the tRNS entries are opaque.
        var png = PngWriter.Write(W, H, 3, 4, (x, y, c) => Sample(4, x, y, c), interlaced: true, palette, levels);
        var (document, stream) = DrawnAndReread(PdfImage.FromBytes(png));
        using (document)
        {
            var mask = (PdfStream)document.Resolve(stream.Dictionary["SMask"]);
            Assert.Equal(8, Value(document, mask, "BitsPerComponent"));
            var expected = Enumerable.Range(0, W * H).Select(i => Sample(4, i % W, i / W, 0)).Select(index => index < 4 ? levels[index] : (byte)255);
            Assert.Equal(expected, mask.GetData());
        }
    }

    [Theory]
    [InlineData(0, 8, new byte[] { 0, 37 }, "37 37")]
    [InlineData(0, 2, new byte[] { 0xFF, 0x03 }, "3 3")] // Bits past the depth are dropped.
    [InlineData(2, 16, new byte[] { 1, 2, 3, 4, 5, 6 }, "258 258 772 772 1286 1286")]
    public void OneTransparentColour_IsAColourKeyMask(int colorType, int depth, byte[] transparency, string mask)
    {
        var png = PngWriter.Write(W, H, colorType, depth, (x, y, c) => Sample(depth, x, y, c), transparency: transparency);
        var (document, stream) = DrawnAndReread(PdfImage.FromBytes(png));
        using (document)
        {
            Assert.Equal(mask, Value(document, stream, "Mask"));
            Assert.Null(stream.Dictionary["SMask"]);
        }
    }

    [Theory]
    [InlineData("pil-rgba8.png", 6)]
    [InlineData("pil-rgb8.png", 2)]
    [InlineData("pil-gray16.png", 0)]
    public void APngFromAnotherEncoder_IsDecodedToItsSamples(string name, int colorType)
    {
        var depth = colorType == 0 ? 16 : 8;
        var (document, stream) = DrawnAndReread(PdfImage.FromFile(FixturePath(name)));
        using (document)
        {
            var colour = colorType == 0 ? new[] { 0 } : [0, 1, 2];
            Assert.Equal(PngWriter.Pack(W, H, depth, colour, (x, y, c) => Sample(depth, x, y, c)), stream.GetData());
            if (colorType == 6)
            {
                var mask = (PdfStream)document.Resolve(stream.Dictionary["SMask"]);
                Assert.Equal(PngWriter.Pack(W, H, 8, [3], (x, y, c) => Sample(8, x, y, c)), mask.GetData());
            }
        }
    }

    [Fact]
    public void APalettePngFromAnotherEncoder_KeepsItsPaletteAndTransparency()
    {
        var (document, stream) = DrawnAndReread(PdfImage.FromFile(FixturePath("pil-p8-trns.png")));
        using (document)
        {
            var indexes = Enumerable.Range(0, W * H).Select(i => (byte)((i % W) + (2 * (i / W)))).ToArray();
            Assert.Equal(indexes, stream.GetData());
            var space = (PdfArray)document.Resolve(stream.Dictionary["ColorSpace"]);
            var palette = ((PdfString)document.Resolve(space[3])).Bytes.ToArray();
            Assert.Equal(new byte[] { 30, 50, 70 }, palette[30..33]);
            var mask = (PdfStream)document.Resolve(stream.Dictionary["SMask"]);
            Assert.Equal(indexes.Select(i => i < 20 ? (byte)(i * 40) : (byte)255), mask.GetData());
        }
    }

    [Theory]
    [InlineData("pil-gray.jpg", "DeviceGray", null)]
    [InlineData("pil-rgb-progressive.jpg", "DeviceRGB", null)]
    [InlineData("pil-cmyk.jpg", "DeviceCMYK", "1 0 1 0 1 0 1 0")]
    public void AJpeg_IsCopiedAsItIsUnderDctDecode(string name, string colorSpace, string? decode)
    {
        var bytes = File.ReadAllBytes(FixturePath(name));
        var image = PdfImage.FromBytes(bytes);
        Assert.Equal((64, 48), (image.Width, image.Height));
        var (document, stream) = DrawnAndReread(image);
        using (document)
        {
            Assert.Equal("DCTDecode", Value(document, stream, "Filter"));
            Assert.Equal(colorSpace, Value(document, stream, "ColorSpace"));
            Assert.Equal(8, Value(document, stream, "BitsPerComponent"));
            Assert.Equal(decode, (string?)Value(document, stream, "Decode"));
            Assert.Equal(bytes, stream.RawData.ToArray());
        }
    }

    /// <summary>A JPEG made of the given marker segments, after SOI; the scan data is a placeholder.</summary>
    private static byte[] Jpeg(params (byte Marker, byte[] Data)[] segments)
    {
        using var file = new MemoryStream();
        file.Write([0xFF, 0xD8]);
        foreach (var (marker, data) in segments)
        {
            file.Write([0xFF, 0xFF, marker, (byte)((data.Length + 2) >> 8), (byte)(data.Length + 2)]); // With one fill byte.
            file.Write(data);
        }

        file.Write([0xFF, 0xDA, 0, 2, 0x12, 0x34, 0xFF, 0xD9]);
        return file.ToArray();
    }

    private static byte[] Frame(int precision, int height, int width, int components) =>
        [(byte)precision, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, (byte)components, .. new byte[3 * components]];

    [Fact]
    public void AJpegFrameHeader_GivesTheSizeAfterOtherSegments()
    {
        var image = PdfImage.FromBytes(Jpeg((0xE0, "JFIF\0"u8.ToArray()), (0xDB, new byte[65]), (0xC1, Frame(8, 300, 1000, 3))));
        Assert.Equal((1000, 300), (image.Width, image.Height));
    }

    [Fact]
    public void ACmykJpegWithoutAnAdobeMarker_HasNoDecodeArray()
    {
        var (document, stream) = DrawnAndReread(PdfImage.FromBytes(Jpeg((0xC0, Frame(8, 2, 2, 4)))));
        using (document)
        {
            Assert.Null(stream.Dictionary["Decode"]);
        }
    }

    [Theory]
    [InlineData(0xC3, 8, 3, 1)] // Lossless.
    [InlineData(0xC9, 8, 3, 1)] // Arithmetic coding.
    [InlineData(0xC0, 12, 3, 1)]
    [InlineData(0xC0, 8, 2, 1)]
    [InlineData(0xC0, 8, 3, 0)] // Height given by a DNL marker.
    public void AJpegThatPdfCannotTake_IsRefused(int marker, int precision, int components, int height) =>
        Assert.Throws<PdfUnsupportedFeatureException>(() => PdfImage.FromBytes(Jpeg(((byte)marker, Frame(precision, height, 5, components)))));

    [Fact]
    public void ADamagedJpeg_IsRefused()
    {
        Assert.Throws<InvalidDataException>(() => PdfImage.FromBytes(Jpeg((0xE0, new byte[4]))));
        Assert.Throws<InvalidDataException>(() => PdfImage.FromBytes(Jpeg((0xC0, Frame(8, 2, 0, 3)))));
        Assert.Throws<InvalidDataException>(() => PdfImage.FromBytes([0xFF, 0xD8, 0xFF, 0xC0, 0x00, 0x40, 8]));
        Assert.Throws<InvalidDataException>(() => PdfImage.FromBytes([0xFF, 0xD8, 0x00]));
    }

    private static byte[] PngWith(Action<MemoryStream> chunks)
    {
        using var file = new MemoryStream();
        file.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]);
        chunks(file);
        return file.ToArray();
    }

    [Fact]
    public void ADamagedPng_IsRefused()
    {
        var good = PngWriter.Write(W, H, 2, 8, (x, y, c) => Sample(8, x, y, c));
        Assert.Throws<InvalidDataException>(() => PdfImage.FromBytes(good.AsSpan(0, good.Length - 20))); // Cut in the image data.
        var header = good.AsSpan(16, 13).ToArray();
        Assert.Throws<InvalidDataException>(() => PdfImage.FromBytes(PngWith(f => PngWriter.Chunk(f, "IEND", []))));
        Assert.Throws<InvalidDataException>(() => PdfImage.FromBytes(PngWith(f =>
        {
            PngWriter.Chunk(f, "IHDR", header);
            PngWriter.Chunk(f, "IDAT", [0x78, 0x9C, 0x03, 0x00]); // Empty deflate stream: too short.
            PngWriter.Chunk(f, "IEND", []);
        })));
        var badDepth = header.ToArray();
        badDepth[8] = 4; // RGB in 4 bits does not exist.
        Assert.Throws<InvalidDataException>(() => PdfImage.FromBytes(PngWith(f => PngWriter.Chunk(f, "IHDR", badDepth))));
        Assert.Throws<PdfUnsupportedFeatureException>(() => PdfImage.FromBytes(PngWith(f =>
        {
            PngWriter.Chunk(f, "IHDR", header);
            PngWriter.Chunk(f, "ABCD", []);
        })));
    }

    [Fact]
    public void APngCutInsideAChunkHeader_IsRefusedAsDamaged()
    {
        for (var length = 0; length <= 5; length++)
        {
            var size = length;
            Assert.Throws<InvalidDataException>(() => PdfImage.FromBytes(PngWith(f => f.Write([0, 0, 0, (byte)size, (byte)'I', (byte)'H', (byte)'D', (byte)'R']))));
        }
    }

    [Fact]
    public void AnInterlacedPngNearlyTwoBillionPixelsWide_IsRefusedWithoutOverflow()
    {
        var header = new byte[] { 0x7F, 0xFF, 0xFF, 0xFF, 0, 0, 0, 1, 1, 0, 0, 0, 1 };
        Assert.Throws<InvalidDataException>(() => PdfImage.FromBytes(PngWith(f =>
        {
            PngWriter.Chunk(f, "IHDR", header);
            PngWriter.Chunk(f, "IDAT", [0x78, 0x9C, 0x03, 0x00]);
            PngWriter.Chunk(f, "IEND", []);
        })));
    }

    [Fact]
    public void APngRowWithAnUnknownFilter_IsRefused()
    {
        var raw = new byte[1 + 3];
        raw[0] = 5;
        using var compressed = new MemoryStream();
        using (var zlib = new System.IO.Compression.ZLibStream(compressed, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true))
        {
            zlib.Write(raw);
        }

        var header = new byte[] { 0, 0, 0, 1, 0, 0, 0, 1, 8, 2, 0, 0, 0 };
        Assert.Throws<InvalidDataException>(() => PdfImage.FromBytes(PngWith(f =>
        {
            PngWriter.Chunk(f, "IHDR", header);
            PngWriter.Chunk(f, "IDAT", compressed.ToArray());
            PngWriter.Chunk(f, "IEND", []);
        })));
    }

    [Fact]
    public void AnImageTooLargeForOneArray_IsRefusedBeforeDecoding()
    {
        var header = new byte[] { 0x7F, 0xFF, 0xFF, 0xFF, 0x7F, 0xFF, 0xFF, 0xFF, 16, 6, 0, 0, 0 };
        Assert.Throws<PdfLimitExceededException>(() => PdfImage.FromBytes(PngWith(f =>
        {
            PngWriter.Chunk(f, "IHDR", header);
            PngWriter.Chunk(f, "IDAT", [0x78, 0x9C, 0x03, 0x00]);
            PngWriter.Chunk(f, "IEND", []);
        })));
    }

    [Fact]
    public void OtherBytes_AreNotAnImage() =>
        Assert.Throws<PdfUnsupportedFeatureException>(() => PdfImage.FromBytes("GIF89a"u8));

    [Fact]
    public void DrawImage_PlacesTheImageInItsRectangle()
    {
        var (document, _) = DrawnAndReread(PdfImage.FromFile(FixturePath("pil-gray.jpg")));
        using (document)
        {
            Assert.Equal("q\nq\n100 0 0 50 10 20 cm\n/Im1 Do\nQ\nQ\n", Content(document, 0));
        }
    }

    [Fact]
    public void AnImageDrawnOftenOnSeveralPages_IsAddedOnce()
    {
        var image = PdfImage.FromFile(FixturePath("pil-rgba8.png"));
        using var document = PdfDocument.Create();
        document.AddBlankPage(200, 100);
        document.AddBlankPage(200, 100);
        using (var canvas = document.DrawOnPage(0))
        {
            canvas.DrawImage(image, 0, 0, 10, 10).DrawImage(image, 50, 0, -10, 10);
        }

        using (var canvas = document.DrawOnPage(0))
        {
            canvas.DrawImage(image, 0, 50, 10, 10);
        }

        using (var canvas = document.DrawOnPage(1))
        {
            canvas.DrawImage(image, 0, 0, 10, 10);
        }

        using var reread = SaveAndOpen(document);
        var first = XObjects(reread, 0);
        Assert.Equal(["Im1"], first.Keys);
        Assert.Equal(first["Im1"], XObjects(reread, 1)["Im1"]);
        Assert.Equal(3, Content(reread, 0).Split("/Im1 Do").Length - 1);
        var images = Enumerable.Range(1, 10).Select(n => reread.GetObject(new PdfReference(n, 0))).OfType<PdfStream>()
            .Count(stream => stream.Dictionary["Subtype"] is PdfName { Value: "Image" });
        Assert.Equal(2, images); // The image and its soft mask.
    }

    [Fact]
    public void AnImageDrawnInTwoDocuments_IsAddedToEach()
    {
        var image = PdfImage.FromFile(FixturePath("pil-gray.jpg"));
        using var one = PdfDocument.Create();
        using var two = PdfDocument.Create();
        foreach (var document in new[] { one, two })
        {
            document.AddBlankPage(100, 100);
            using var canvas = document.DrawOnPage(0);
            canvas.DrawImage(image, 0, 0, 100, 100);
        }

        using var first = SaveAndOpen(one);
        using var second = SaveAndOpen(two);
        Assert.Equal(
            ((PdfStream)first.Resolve(XObjects(first, 0)["Im1"])).RawData.ToArray(),
            ((PdfStream)second.Resolve(XObjects(second, 0)["Im1"])).RawData.ToArray());
    }

    [Fact]
    public void AnImageName_IsOneThePageDoesNotUse_InResourcesLeftUnchangedForOtherPages()
    {
        var builder = new TestPdfBuilder();
        var form = builder.AddStream("");
        var content = builder.AddStream("0 0 1 1 re f");
        var resources = builder.Add($"<< /XObject << /Im1 {form} 0 R >> >>");
        var pages = builder.Reserve();
        var first = builder.Add($"<< /Type /Page /Parent {pages} 0 R /MediaBox [0 0 100 100] /Resources {resources} 0 R /Contents {content} 0 R >>");
        var second = builder.Add($"<< /Type /Page /Parent {pages} 0 R /MediaBox [0 0 100 100] /Resources {resources} 0 R /Contents {content} 0 R >>");
        builder.Set(pages, $"<< /Type /Pages /Kids [{first} 0 R {second} 0 R] /Count 2 >>");
        var catalog = builder.Add($"<< /Type /Catalog /Pages {pages} 0 R >>");
        using var document = PdfDocument.Open(builder.Build(catalog));
        using (var canvas = document.DrawOnPage(0))
        {
            canvas.DrawImage(PdfImage.FromFile(FixturePath("pil-gray.jpg")), 0, 0, 1, 1);
        }

        using var reread = SaveAndOpen(document);
        Assert.EndsWith("/Im2 Do\nQ\nQ\n", Content(reread, 0), StringComparison.Ordinal);
        Assert.Equal(["Im1", "Im2"], XObjects(reread, 0).Keys);
        Assert.Equal(["Im1"], XObjects(reread, 1).Keys);
    }

    [Fact]
    public void AnImageOnAPageInheritingItsResources_KeepsTheInheritedOnes()
    {
        var builder = new TestPdfBuilder();
        var content = builder.AddStream("BT /F1 12 Tf 10 10 Td (Hello) Tj ET");
        var pages = builder.Reserve();
        var page = builder.Add($"<< /Type /Page /Parent {pages} 0 R /MediaBox [0 0 100 100] /Contents {content} 0 R >>");
        builder.Set(pages, $"<< /Type /Pages /Kids [{page} 0 R] /Count 1 /Resources << /Font << /F1 << /Type /Font /Subtype /Type1 /BaseFont /Helvetica >> >> >> >>");
        var catalog = builder.Add($"<< /Type /Catalog /Pages {pages} 0 R >>");
        using var document = PdfDocument.Open(builder.Build(catalog));
        using (var canvas = document.DrawOnPage(0))
        {
            canvas.DrawImage(PdfImage.FromFile(FixturePath("pil-gray.jpg")), 0, 0, 1, 1);
        }

        using var reread = SaveAndOpen(document);
        Assert.Equal(["Im1"], XObjects(reread, 0).Keys);
        Assert.Contains("Hello", reread.Pages[0].ExtractText(), StringComparison.Ordinal);
    }

    [Fact]
    public void DrawImage_IsRefusedInAPathOrWithWrongValues()
    {
        var image = PdfImage.FromFile(FixturePath("pil-gray.jpg"));
        using var document = PdfDocument.Create();
        document.AddBlankPage(100, 100);
        using var canvas = document.DrawOnPage(0);
        Assert.Throws<ArgumentNullException>(() => canvas.DrawImage(null!, 0, 0, 1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => canvas.DrawImage(image, double.NaN, 0, 1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => canvas.DrawImage(image, 0, 0, double.PositiveInfinity, 1));
        canvas.MoveTo(0, 0);
        Assert.Throws<InvalidOperationException>(() => canvas.DrawImage(image, 0, 0, 1, 1));
        canvas.Dispose();
        Assert.Throws<ObjectDisposedException>(() => canvas.DrawImage(image, 0, 0, 1, 1));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnImageOnAnEncryptedFile_IsSavedEncryptedAndReadBack(bool incremental)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Encrypted", "aes-256-r6.pdf");
        using var document = PdfDocument.Open(path, new PdfOpenOptions { Password = "owner" });
        var png = PdfImage.FromFile(FixturePath("pil-rgba8.png"));
        var jpeg = File.ReadAllBytes(FixturePath("pil-gray.jpg"));
        using (var canvas = document.DrawOnPage(0))
        {
            canvas.DrawImage(png, 0, 0, 13, 7).DrawImage(PdfImage.FromBytes(jpeg), 20, 0, 64, 48);
        }

        using var output = new MemoryStream();
        document.Save(output, new PdfSaveOptions { Incremental = incremental });
        Assert.Equal(-1, output.ToArray().AsSpan().IndexOf(jpeg.AsSpan(0, 64)));
        using var reread = PdfDocument.Open(output.ToArray(), new PdfOpenOptions { Password = "owner" });
        var images = XObjects(reread, 0);
        var drawn = (PdfStream)reread.Resolve(images["Im1"]);
        Assert.Equal(PngWriter.Pack(W, H, 8, [0, 1, 2], (x, y, c) => Sample(8, x, y, c)), drawn.GetData());
        Assert.Equal(jpeg, ((PdfStream)reread.Resolve(images["Im2"])).RawData.ToArray()); // Decrypted, still DCT-encoded.
    }
}
