// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Buffers.Binary;

namespace Thor.Pdf.Drawing;

/// <summary>
/// What an image file says about how to show its pixels: the EXIF orientation (TIFF tag 274) and the ICC profile of its
/// colours, read from JPEG, PNG and WebP files.
/// </summary>
internal static class ImageMetadata
{
    /// <summary>The largest ICC profile taken: larger ones are left out, the image drawn in device colours.</summary>
    internal const int MaxProfileSize = 4 << 20;

    /// <summary>The orientation in a TIFF structure (an EXIF block without its <c>Exif\0\0</c> prefix), 1 to 8; 1 when absent or unreadable.</summary>
    internal static int Orientation(ReadOnlySpan<byte> tiff)
    {
        if (tiff.StartsWith("Exif\0\0"u8))
        {
            tiff = tiff[6..];
        }

        if (tiff.Length < 8 || !(tiff.StartsWith("II"u8) || tiff.StartsWith("MM"u8)))
        {
            return 1;
        }

        var little = tiff[0] == (byte)'I';
        var directory = little ? BinaryPrimitives.ReadUInt32LittleEndian(tiff[4..]) : BinaryPrimitives.ReadUInt32BigEndian(tiff[4..]);
        if (directory > tiff.Length - 2)
        {
            return 1;
        }

        var count = U16(tiff, (int)directory, little);
        for (var i = 0; i < count; i++)
        {
            var entry = (int)directory + 2 + (12 * i);
            if (entry + 12 > tiff.Length)
            {
                return 1;
            }

            if (U16(tiff, entry, little) == 0x0112 && U16(tiff, entry + 2, little) == 3) // Orientation, a SHORT whose value sits in the entry.
            {
                var value = U16(tiff, entry + 8, little);
                return value is >= 1 and <= 8 ? value : 1;
            }
        }

        return 1;
    }

    private static ushort U16(ReadOnlySpan<byte> data, int at, bool little) =>
        little ? BinaryPrimitives.ReadUInt16LittleEndian(data[at..]) : BinaryPrimitives.ReadUInt16BigEndian(data[at..]);

    /// <summary>
    /// Whether <paramref name="profile"/> is an ICC profile (version 2 to 4) of a device with
    /// <paramref name="components"/> components: gray, RGB or CMYK.
    /// </summary>
    internal static bool IsProfileFor(ReadOnlySpan<byte> profile, int components) =>
        profile.Length >= 128 && profile.Length <= MaxProfileSize && profile[36..40].SequenceEqual("acsp"u8)
        && profile[8] is >= 2 and <= 4
        && BinaryPrimitives.ReadUInt32BigEndian(profile) <= profile.Length
        && (components switch { 1 => "GRAY"u8, 3 => "RGB "u8, 4 => "CMYK"u8, _ => default }).SequenceEqual(profile[16..20]);

    /// <summary>
    /// Joins the <c>ICC_PROFILE</c> APP2 chunks of a JPEG, each with its sequence number and the count, into the profile;
    /// null when there are none, or they are not a whole set.
    /// </summary>
    internal static byte[]? JoinJpegProfile(List<(int Number, int Count, byte[] Data)> chunks)
    {
        if (chunks.Count == 0 || chunks.Any(chunk => chunk.Count != chunks.Count) || chunks.Select(chunk => chunk.Number).Distinct().Count() != chunks.Count
            || chunks.Any(chunk => chunk.Number < 1 || chunk.Number > chunks.Count) || chunks.Sum(chunk => (long)chunk.Data.Length) > MaxProfileSize)
        {
            return null;
        }

        return [.. chunks.OrderBy(chunk => chunk.Number).SelectMany(chunk => chunk.Data)];
    }

    /// <summary>The <c>ICCP</c> and <c>EXIF</c> chunks of a WebP file (RIFF), when it has them.</summary>
    internal static (byte[]? Profile, int Orientation) FromWebp(ReadOnlySpan<byte> file)
    {
        byte[]? profile = null;
        var orientation = 1;
        var position = 12;
        while (position + 8 <= file.Length)
        {
            var type = file.Slice(position, 4);
            var size = BinaryPrimitives.ReadUInt32LittleEndian(file[(position + 4)..]);
            if (size > (uint)(file.Length - position - 8))
            {
                break;
            }

            var data = file.Slice(position + 8, (int)size);
            if (type.SequenceEqual("ICCP"u8) && size <= MaxProfileSize)
            {
                profile = data.ToArray();
            }
            else if (type.SequenceEqual("EXIF"u8))
            {
                orientation = Orientation(data);
            }

            position += 8 + (int)size + (int)(size & 1);
        }

        return (profile, orientation);
    }

    /// <summary>
    /// The matrix (a b c d e f) that takes the unit square of the stored image to the unit square shown upright, for an
    /// EXIF orientation: mirrors and quarter turns.
    /// </summary>
    internal static (double A, double B, double C, double D, double E, double F) Upright(int orientation) => orientation switch
    {
        2 => (-1, 0, 0, 1, 1, 0),
        3 => (-1, 0, 0, -1, 1, 1),
        4 => (1, 0, 0, -1, 0, 1),
        5 => (0, -1, -1, 0, 1, 1),
        6 => (0, -1, 1, 0, 0, 1),
        7 => (0, 1, 1, 0, 0, 0),
        8 => (0, 1, -1, 0, 1, 0),
        _ => (1, 0, 0, 1, 0, 0),
    };
}
