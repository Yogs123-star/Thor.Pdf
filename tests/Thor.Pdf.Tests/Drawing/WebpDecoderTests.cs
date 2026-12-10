// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Thor.Pdf.Document;
using Thor.Pdf.Drawing;

namespace Thor.Pdf.Tests.Drawing;

/// <summary>The WebP decoders, checked against Pillow's (libwebp's) decoding of the same files.</summary>
public sealed class WebpDecoderTests
{
    private static byte[] Fixture(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Images", name));

    [Theory]
    [InlineData("pil-lossless.webp", 0, 0)]
    [InlineData("pil-lossless-alpha.webp", 0, 0)]
    [InlineData("pil-lossless-palette.webp", 0, 0)]
    [InlineData("pil-lossy.webp", 1.0, 4)] // libwebp's own YUV to RGB rounds differently: close, not equal.
    [InlineData("pil-lossy-alpha.webp", 1.0, 4)]
    public void WebP_DecodesAsLibwebpDoes(string name, double meanTolerance, int worstTolerance)
    {
        var decoded = WebpDecoder.Decode(Fixture(name));
        Assert.NotNull(decoded);
        var (rgb, alpha, width, height) = (decoded.Value.Rgb, decoded.Value.Alpha, decoded.Value.Width, decoded.Value.Height);
        var expected = Fixture(name + ".decoded");
        Assert.Equal(expected.Length, width * height * 4);
        long total = 0;
        var worst = 0;
        for (var i = 0; i < width * height; i++)
        {
            for (var c = 0; c < 3; c++)
            {
                var difference = Math.Abs(rgb[(3 * i) + c] - expected[(4 * i) + c]);
                total += difference;
                worst = Math.Max(worst, difference);
            }

            // Alpha is lossless in both kinds of file.
            Assert.Equal(expected[(4 * i) + 3], alpha is null ? (byte)255 : alpha[i]);
        }

        var mean = (double)total / (width * height * 3);
        Assert.True(mean <= meanTolerance, $"mean difference {mean:F2}");
        Assert.True(worst <= worstTolerance, $"largest difference {worst}");
    }

    [Fact]
    public void AWebPImage_IsDrawn_WithItsAlphaAsASoftMask()
    {
        var image = PdfImage.FromBytes(Fixture("pil-lossy-alpha.webp"));
        Assert.Equal((64, 48), (image.Width, image.Height));
        using var document = PdfDocument.Create();
        document.AddBlankPage(200, 200);
        using (var canvas = document.DrawOnPage(0))
        {
            canvas.DrawImage(image, 10, 10, 64, 48);
        }

        using var output = new MemoryStream();
        document.Save(output);
        using var reread = PdfDocument.Open(output.ToArray());
        var drawn = Assert.Single(reread.Pages[0].GetImages());
        Assert.Equal("png", drawn.FileExtension);
    }

    [Fact]
    public void BrokenWebP_IsRefused()
    {
        var data = Fixture("pil-lossy.webp");
        Assert.Null(WebpDecoder.Decode(data.AsSpan(0, 40)));
        Assert.Throws<InvalidDataException>(() => PdfImage.FromBytes(data.AsSpan(0, 40)));
    }

    [Theory]
    [InlineData("pil-lossy.webp")]
    [InlineData("pil-lossy-alpha.webp")]
    [InlineData("pil-lossless.webp")]
    public void TheSize_IsReadWithoutDecoding(string name) =>
        Assert.Equal((64L, 48L), WebpDecoder.Size(Fixture(name)));

    [Fact]
    public void HtmlImages_InWebP_AreDrawn()
    {
        var html = $"<p>Avant</p><img src='data:image/webp;base64,{Convert.ToBase64String(Fixture("pil-lossy.webp"))}' width=64 height=48><p>Après</p>";
        using var document = Thor.Pdf.Html.HtmlConverter.Convert(html);
        using var output = new MemoryStream();
        document.Save(output);
        using var reread = PdfDocument.Open(output.ToArray());
        Assert.Single(reread.Pages[0].GetImages());
    }
}
