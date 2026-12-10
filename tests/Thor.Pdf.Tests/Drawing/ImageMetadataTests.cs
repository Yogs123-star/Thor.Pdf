// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.IO.Compression;
using System.Text;
using Thor.Pdf.Document;
using Thor.Pdf.Drawing;
using Thor.Pdf.Model;
using Thor.Pdf.Tests.TestSupport;

namespace Thor.Pdf.Tests.Drawing;

/// <summary>EXIF orientations, ICC profiles and PNG gamma of the images drawn.</summary>
public sealed class ImageMetadataTests
{
    private static string FixturePath(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "Images", name);

    /// <summary>A little-endian TIFF block with one IFD entry: the orientation.</summary>
    private static byte[] Tiff(int orientation, bool bigEndian = false)
    {
        byte[] little = [(byte)'I', (byte)'I', 42, 0, 8, 0, 0, 0, 1, 0, 0x12, 0x01, 3, 0, 1, 0, 0, 0, (byte)orientation, 0, 0, 0, 0, 0, 0, 0];
        byte[] big = [(byte)'M', (byte)'M', 0, 42, 0, 0, 0, 8, 0, 1, 0x01, 0x12, 0, 3, 0, 0, 0, 1, 0, (byte)orientation, 0, 0, 0, 0, 0, 0];
        return bigEndian ? big : little;
    }

    /// <summary>The JPEG fixture with segments put right after its SOI marker.</summary>
    private static byte[] JpegWith(params (byte Marker, byte[] Data)[] segments)
    {
        var original = File.ReadAllBytes(FixturePath("pil-rgb-baseline.jpg"));
        using var file = new MemoryStream();
        file.Write(original.AsSpan(0, 2));
        foreach (var (marker, data) in segments)
        {
            file.Write([0xFF, marker, (byte)((data.Length + 2) >> 8), (byte)(data.Length + 2)]);
            file.Write(data);
        }

        file.Write(original.AsSpan(2));
        return file.ToArray();
    }

    /// <summary>A PNG with chunks put right after its IHDR chunk.</summary>
    private static byte[] PngWith(byte[] png, params (string Type, byte[] Data)[] chunks)
    {
        using var file = new MemoryStream();
        file.Write(png.AsSpan(0, 33)); // Signature and IHDR.
        foreach (var (type, data) in chunks)
        {
            PngWriter.Chunk(file, type, data);
        }

        file.Write(png.AsSpan(33));
        return file.ToArray();
    }

    private static byte[] Iccp(byte[] profile)
    {
        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
        {
            zlib.Write(profile);
        }

        return [.. "sRGB"u8, 0, 0, .. compressed.ToArray()];
    }

    private static (PdfDocument Document, PdfStream Image, string Content) Drawn(PdfImage image, PdfDocument? into = null)
    {
        var document = into ?? PdfDocument.Create();
        document.AddBlankPage(200, 100);
        using (var canvas = document.DrawOnPage(document.Pages.Count - 1))
        {
            canvas.DrawImage(image, 10, 20, 30, 40);
        }

        using var output = new MemoryStream();
        document.Save(output);
        var reread = PdfDocument.Open(output.ToArray());
        var page = (PdfDictionary)reread.GetObject(new PdfReference(reread.PageObjectNumbers()[^1], 0))!;
        var resources = (PdfDictionary)reread.Resolve(page["Resources"])!;
        var image0 = (PdfStream)reread.Resolve(((PdfDictionary)reread.Resolve(resources["XObject"])!).First().Value)!;
        var contents = reread.Resolve(page["Contents"]);
        var items = contents is PdfArray array ? array.ToArray() : [contents!];
        return (reread, image0, string.Concat(items.Select(item => Encoding.ASCII.GetString(((PdfStream)reread.Resolve(item)!).GetData()))));
    }

    [Theory]
    [InlineData(1, "30 0 0 40 10 20 cm")]
    [InlineData(2, "-30 0 0 40 40 20 cm")]
    [InlineData(3, "-30 0 0 -40 40 60 cm")]
    [InlineData(4, "30 0 0 -40 10 60 cm")]
    [InlineData(5, "0 -40 -30 0 40 60 cm")]
    [InlineData(6, "0 -40 30 0 10 60 cm")]
    [InlineData(7, "0 40 30 0 10 20 cm")]
    [InlineData(8, "0 40 -30 0 40 20 cm")]
    public void AJpegsExifOrientation_IsAppliedWhenDrawn(int orientation, string placement)
    {
        var plain = PdfImage.FromFile(FixturePath("pil-rgb-baseline.jpg"));
        var image = PdfImage.FromBytes(JpegWith((0xE1, [.. "Exif\0\0"u8, .. Tiff(orientation, bigEndian: orientation % 2 == 0)])));

        Assert.Equal(orientation >= 5 ? (plain.Height, plain.Width) : (plain.Width, plain.Height), (image.Width, image.Height));
        var (document, stream, content) = Drawn(image);
        using (document)
        {
            Assert.Contains(placement, content, StringComparison.Ordinal);
            Assert.Equal(plain.Width, ((PdfNumber)stream.Dictionary["Width"]!).Value); // Stored as it is.
        }
    }

    [Fact]
    public void AJpegsIccProfile_InChunks_IsEmbeddedAsItsColourSpace()
    {
        var profile = SrgbProfileBytes();
        var half = profile.Length / 2;
        var image = PdfImage.FromBytes(JpegWith(
            (0xE2, [.. "ICC_PROFILE\0"u8, 2, 2, .. profile[half..]]),
            (0xE2, [.. "ICC_PROFILE\0"u8, 1, 2, .. profile[..half]])));

        var (document, stream, _) = Drawn(image);
        using (document)
        {
            var space = Assert.IsType<PdfArray>(stream.Dictionary["ColorSpace"]);
            Assert.Equal("ICCBased", Assert.IsType<PdfName>(space[0]).Value);
            var icc = Assert.IsType<PdfStream>(document.Resolve(space[1]));
            Assert.Equal(3, ((PdfNumber)icc.Dictionary["N"]!).Value);
            Assert.Equal("DeviceRGB", Assert.IsType<PdfName>(icc.Dictionary["Alternate"]).Value);
            Assert.Equal(profile, icc.GetData());
        }
    }

    [Fact]
    public void AProfileOfAnotherColourKind_OrIncomplete_IsLeftOut()
    {
        var profile = SrgbProfileBytes();
        var gray = File.ReadAllBytes(FixturePath("pil-gray.jpg"));
        byte[] Inserted(byte[] segment) => [.. gray[..2], 0xFF, 0xE2, (byte)((segment.Length + 2) >> 8), (byte)(segment.Length + 2), .. segment, .. gray[2..]];
        var rgbProfile = PdfImage.FromBytes(Inserted([.. "ICC_PROFILE\0"u8, 1, 1, .. profile]));
        var incomplete = PdfImage.FromBytes(JpegWith((0xE2, [.. "ICC_PROFILE\0"u8, 1, 2, .. profile[..200]])));

        foreach (var (image, space) in new[] { (rgbProfile, "DeviceGray"), (incomplete, "DeviceRGB") })
        {
            var (document, stream, _) = Drawn(image);
            using (document)
            {
                Assert.Equal(space, Assert.IsType<PdfName>(stream.Dictionary["ColorSpace"]).Value);
            }
        }
    }

    [Fact]
    public void APngsIccpAndExif_GiveItsColourSpaceAndOrientation()
    {
        var profile = SrgbProfileBytes();
        var png = PngWith(PngWriter.Write(5, 3, 2, 8, (x, y, c) => (x * 40) + c), ("iCCP", Iccp(profile)), ("eXIf", Tiff(6)));
        var image = PdfImage.FromBytes(png);

        Assert.Equal((3, 5), (image.Width, image.Height));
        var (document, stream, content) = Drawn(image);
        using (document)
        {
            var space = Assert.IsType<PdfArray>(stream.Dictionary["ColorSpace"]);
            Assert.Equal(profile, Assert.IsType<PdfStream>(document.Resolve(space[1])).GetData());
            Assert.Contains("0 -40 30 0 10 60 cm", content, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void AnIndexedPngsProfile_IsTheBaseOfItsPalette()
    {
        var png = File.ReadAllBytes(FixturePath("pil-p8-trns.png"));
        var image = PdfImage.FromBytes(PngWith(png, ("iCCP", Iccp(SrgbProfileBytes()))));

        var (document, stream, _) = Drawn(image);
        using (document)
        {
            var space = Assert.IsType<PdfArray>(stream.Dictionary["ColorSpace"]);
            Assert.Equal("Indexed", Assert.IsType<PdfName>(space[0]).Value);
            Assert.Equal("ICCBased", Assert.IsType<PdfName>(Assert.IsType<PdfArray>(space[1])[0]).Value);
        }
    }

    [Fact]
    public void APngsGamma_IsAppliedToItsColours_UnlessItHasAProfileOrSrgb()
    {
        int Sample(int x, int y, int c) => c == 3 ? 200 : (x * 50) + (y * 10) + c;
        var plain = PngWriter.Write(5, 3, 6, 8, Sample);
        byte[] linear = [0, 1, 0x86, 0xA0]; // gAMA 100000: linear samples, brightened for a display gamma of 2.2.
        byte[] standard = [0, 0, 0xB1, 0x8F]; // gAMA 45455: already for 2.2.

        var raw = PngDecoder.Decode(plain).Samples.ToArray();
        var corrected = PngDecoder.Decode(PngWith(plain, ("gAMA", linear))).Samples.ToArray();
        var withSrgb = PngDecoder.Decode(PngWith(plain, ("gAMA", linear), ("sRGB", [0]))).Samples.ToArray();
        var unchanged = PngDecoder.Decode(PngWith(plain, ("gAMA", standard))).Samples.ToArray();

        Assert.Equal(raw, withSrgb);
        Assert.Equal(raw, unchanged);
        Assert.Equal(raw.Length, corrected.Length);
        Assert.Equal(Math.Round(Math.Pow(50 / 255.0, 1 / 2.2) * 255), corrected[3]); // Pixel (1, 0), red.
        Assert.All(raw.Zip(corrected), pair => Assert.True(pair.Second >= pair.First));
        Assert.Equal(PngDecoder.Decode(plain).Alpha, PngDecoder.Decode(PngWith(plain, ("gAMA", linear))).Alpha); // Alpha untouched.
    }

    [Fact]
    public void APdfADocument_TakesAnImageUnderItsOwnProfile_WhateverItsIntent()
    {
        using var document = PdfDocument.Create(PdfConformance.PdfA2b, SrgbProfileBytes() is var p ? FakeCmykProfile(p) : [], "FOGRA39");
        document.AddBlankPage(200, 100);
        using var canvas = document.DrawOnPage(0);
        Assert.Throws<ArgumentException>(() => canvas.DrawImage(PdfImage.FromFile(FixturePath("pil-rgb-baseline.jpg")), 0, 0, 10, 10));
        canvas.DrawImage(PdfImage.FromBytes(JpegWith((0xE2, [.. "ICC_PROFILE\0"u8, 1, 1, .. SrgbProfileBytes()]))), 0, 0, 10, 10);
    }

    private static byte[] SrgbProfileBytes() => SrgbProfile.Bytes.ToArray();

    private static byte[] FakeCmykProfile(byte[] rgb)
    {
        var profile = (byte[])rgb.Clone();
        "CMYK"u8.CopyTo(profile.AsSpan(16));
        return profile;
    }
}
