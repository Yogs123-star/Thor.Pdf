// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Thor.Pdf.Filters;

namespace Thor.Pdf.Tests.Filters;

/// <summary>The baseline JPEG decoder used by redaction, checked against Pillow's decoding of the same files.</summary>
public sealed class JpegDecoderTests
{
    private static byte[] Fixture(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Images", name));

    [Theory]
    [InlineData("pil-gray.jpg", 1, false)]
    [InlineData("pil-rgb-baseline.jpg", 3, false)]
    [InlineData("pil-cmyk.jpg", 4, true)] // Adobe CMYK JPEG stores inverted values, which Pillow turns back.
    public void BaselineJpeg_DecodesAsPillowDoes(string name, int components, bool inverted)
    {
        var decoded = JpegDecoder.Decode(Fixture(name), null, 1 << 24);
        Assert.NotNull(decoded);
        var (samples, width, height, count) = decoded.Value;
        Assert.Equal((64, 48, components), (width, height, count));
        var expected = Fixture(name.Replace(".jpg", ".decoded", StringComparison.Ordinal));
        Assert.Equal(expected.Length, samples.Length);
        long total = 0;
        var worst = 0;
        for (var i = 0; i < samples.Length; i++)
        {
            var difference = Math.Abs((inverted ? 255 - samples[i] : samples[i]) - expected[i]);
            total += difference;
            worst = Math.Max(worst, difference);
        }

        // Pillow upsamples chroma smoothly where this decoder repeats it: close on average, a little off at colour edges.
        Assert.True((double)total / samples.Length < 2.5, $"mean difference {(double)total / samples.Length:F2}");
        Assert.True(worst < (components == 3 ? 64 : 8), $"largest difference {worst}");
    }

    [Fact]
    public void ProgressiveJpeg_AndBrokenData_AreNotDecoded()
    {
        Assert.Null(JpegDecoder.Decode(Fixture("pil-rgb-progressive.jpg"), null, 1 << 24));
        Assert.Null(JpegDecoder.Decode("not a JPEG"u8, null, 1 << 24));
        var cut = Fixture("pil-gray.jpg")[..300];
        _ = JpegDecoder.Decode(cut, null, 1 << 24); // Gives up or decodes what it can; never throws.
    }
}
