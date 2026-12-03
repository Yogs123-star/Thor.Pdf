// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Buffers.Binary;
using System.Text;

namespace Thor.Pdf.Document;

/// <summary>
/// An sRGB display profile (IEC 61966-2-1) in ICC version 2 form, built from the standard's numbers rather than copied:
/// D50 colorants (Bradford adapted, as ICC.1 asks), the sRGB tone curve sampled 1024 times, shared by the three channels.
/// The description is the colour space's usual name, which PDF/A tools and other profiles use too; no bytes are copied.
/// </summary>
internal static class SrgbProfile
{
    private const int CurvePoints = 1024;

    /// <summary>The profile's bytes, built once.</summary>
    public static byte[] Bytes { get; } = Build();

    private static byte[] Build()
    {
        var tags = new List<(string Signature, byte[] Data)>
        {
            ("desc", Description("sRGB IEC61966-2.1")),
            ("cprt", Text("No copyright, use freely")),
            ("wtpt", Xyz(0.9642, 1.0, 0.8249)),
            ("rXYZ", Xyz(0.4360747, 0.2225045, 0.0139322)),
            ("gXYZ", Xyz(0.3850649, 0.7168786, 0.0971045)),
            ("bXYZ", Xyz(0.1430804, 0.0606169, 0.7141733)),
            ("rTRC", Curve()),
        };

        const int header = 128;
        var tableSize = 4 + (12 * (tags.Count + 2)); // gTRC and bTRC point at the rTRC data.
        var offsets = new List<int>();
        var position = header + tableSize;
        foreach (var (_, data) in tags)
        {
            offsets.Add(position);
            position += Align(data.Length);
        }

        var profile = new byte[position];
        var span = profile.AsSpan();
        BinaryPrimitives.WriteUInt32BigEndian(span, (uint)profile.Length);
        BinaryPrimitives.WriteUInt32BigEndian(span[8..], 0x02100000); // Version 2.1.
        Ascii(span[12..], "mntr");
        Ascii(span[16..], "RGB ");
        Ascii(span[20..], "XYZ ");
        ReadOnlySpan<ushort> date = [2026, 11, 28, 0, 0, 0]; // Fixed, so that the same profile is written every time.
        for (var i = 0; i < date.Length; i++)
        {
            BinaryPrimitives.WriteUInt16BigEndian(span[(24 + (2 * i))..], date[i]);
        }

        Ascii(span[36..], "acsp");
        Fixed(span[68..], 0.9642); // The PCS illuminant, D50.
        Fixed(span[72..], 1.0);
        Fixed(span[76..], 0.8249);

        var entry = span[header..];
        BinaryPrimitives.WriteUInt32BigEndian(entry, (uint)(tags.Count + 2));
        entry = entry[4..];
        for (var i = 0; i < tags.Count; i++)
        {
            Entry(ref entry, tags[i].Signature, offsets[i], tags[i].Data.Length);
            tags[i].Data.CopyTo(span[offsets[i]..]);
        }

        Entry(ref entry, "gTRC", offsets[^1], tags[^1].Data.Length);
        Entry(ref entry, "bTRC", offsets[^1], tags[^1].Data.Length);
        return profile;
    }

    private static void Entry(ref Span<byte> entry, string signature, int offset, int size)
    {
        Ascii(entry, signature);
        BinaryPrimitives.WriteUInt32BigEndian(entry[4..], (uint)offset);
        BinaryPrimitives.WriteUInt32BigEndian(entry[8..], (uint)size);
        entry = entry[12..];
    }

    private static int Align(int length) => (length + 3) & ~3;

    /// <summary>A <c>textDescriptionType</c> (ICC.1:2001-04, 6.5.17): ASCII, then empty Unicode and ScriptCode parts.</summary>
    private static byte[] Description(string text)
    {
        var data = new byte[12 + text.Length + 1 + 8 + 3 + 67];
        Ascii(data, "desc");
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(8), (uint)(text.Length + 1));
        Ascii(data.AsSpan(12), text);
        return data;
    }

    /// <summary>A <c>textType</c>: ASCII ending with a zero byte.</summary>
    private static byte[] Text(string text)
    {
        var data = new byte[8 + text.Length + 1];
        Ascii(data, "text");
        Ascii(data.AsSpan(8), text);
        return data;
    }

    private static byte[] Xyz(double x, double y, double z)
    {
        var data = new byte[20];
        Ascii(data, "XYZ ");
        Fixed(data.AsSpan(8), x);
        Fixed(data.AsSpan(12), y);
        Fixed(data.AsSpan(16), z);
        return data;
    }

    /// <summary>The sRGB tone curve: linear near black, else a 2.4 power with offset (IEC 61966-2-1, 5.2).</summary>
    private static byte[] Curve()
    {
        var data = new byte[12 + (2 * CurvePoints)];
        Ascii(data, "curv");
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(8), CurvePoints);
        for (var i = 0; i < CurvePoints; i++)
        {
            var v = i / (double)(CurvePoints - 1);
            var linear = v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
            BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(12 + (2 * i)), (ushort)Math.Round(linear * 65535));
        }

        return data;
    }

    private static void Fixed(Span<byte> destination, double value) =>
        BinaryPrimitives.WriteInt32BigEndian(destination, (int)Math.Round(value * 65536));

    private static void Ascii(Span<byte> destination, string text) => Encoding.ASCII.GetBytes(text, destination);
}
