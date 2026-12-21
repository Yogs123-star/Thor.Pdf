// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

namespace Thor.Pdf.Drawing;

/// <summary>
/// The samples of a decoded TIFF, BMP or GIF image, top row first, in <see cref="ColorSpace"/> (DeviceGray, DeviceRGB or
/// DeviceCMYK) at <see cref="BitsPerComponent"/> (8, or 1 for a bilevel grey image, rows padded to a byte), and an 8-bit
/// alpha a pixel when the image has one.
/// </summary>
internal sealed record DecodedImage(int Width, int Height, string ColorSpace, int BitsPerComponent, byte[] Samples, byte[]? Alpha = null, byte[]? Profile = null, int Orientation = 1)
{
    /// <summary>The colour components of <see cref="ColorSpace"/>.</summary>
    internal int Components => ColorSpace switch { "DeviceGray" => 1, "DeviceCMYK" => 4, _ => 3 };

    /// <summary>A buffer of <paramref name="count"/> bytes, or the limit exception when .NET cannot hold it in one array.</summary>
    internal static byte[] Allocate(long count, string what) =>
        count <= Array.MaxLength ? new byte[count] : throw new PdfLimitExceededException($"The decoded {what} would not fit in one array.");
}
