// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Text;

namespace Thor.Pdf.Fonts;

/// <summary>
/// Searches sorted ASCII names stored back to back in raw data (see Thor.Pdf.Generators), without allocating.
/// Names are compared in ordinal order, the order the generator sorted them in.
/// </summary>
internal static class CompiledNameTable
{
    /// <summary>Returns the index of <paramref name="name"/> among all the names, or -1.</summary>
    public static int IndexOf(ReadOnlySpan<byte> names, ReadOnlySpan<ushort> offsets, ReadOnlySpan<char> name)
    {
        var low = 0;
        var high = offsets.Length - 2;
        while (low <= high)
        {
            var middle = (low + high) >>> 1;
            var order = Compare(names[offsets[middle]..offsets[middle + 1]], name);
            if (order == 0)
            {
                return middle;
            }

            (low, high) = order < 0 ? (middle + 1, high) : (low, middle - 1);
        }

        return -1;
    }

    /// <summary>
    /// Searches entries sorted by name, where entry i refers to name number <c>ids[i]</c>.
    /// Returns the index of the entry in <paramref name="ids"/>, or -1.
    /// </summary>
    public static int IndexOf(ReadOnlySpan<byte> names, ReadOnlySpan<ushort> offsets, ReadOnlySpan<ushort> ids, ReadOnlySpan<char> name)
    {
        var low = 0;
        var high = ids.Length - 1;
        while (low <= high)
        {
            var middle = (low + high) >>> 1;
            var id = ids[middle];
            var order = Compare(names[offsets[id]..offsets[id + 1]], name);
            if (order == 0)
            {
                return middle;
            }

            (low, high) = order < 0 ? (middle + 1, high) : (low, middle - 1);
        }

        return -1;
    }

    public static string GetName(ReadOnlySpan<byte> names, ReadOnlySpan<ushort> offsets, int index) =>
        Encoding.ASCII.GetString(names[offsets[index]..offsets[index + 1]]);

    private static int Compare(ReadOnlySpan<byte> ascii, ReadOnlySpan<char> name)
    {
        var length = Math.Min(ascii.Length, name.Length);
        for (var i = 0; i < length; i++)
        {
            var difference = ascii[i] - name[i];
            if (difference != 0)
            {
                return difference;
            }
        }

        return ascii.Length - name.Length;
    }
}
