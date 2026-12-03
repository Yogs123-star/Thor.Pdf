// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

namespace Thor.Pdf.Parsing;

/// <summary>
/// Where the objects of some bytes start, to find the objects that hold a keyword. An object can only be of the type a
/// name gives if its bytes hold that name, so recovery parses these objects only, instead of every object of the file.
/// A name written with <c>#</c> escapes is missed.
/// </summary>
internal sealed class ObjectStarts
{
    private readonly long[] _starts;
    private readonly int[] _numbers;

    /// <summary>Takes both arrays, and sorts them together by start.</summary>
    /// <param name="starts">Where each object starts.</param>
    /// <param name="numbers">The number of each object, in the order of <paramref name="starts"/>.</param>
    public ObjectStarts(long[] starts, int[] numbers)
    {
        Array.Sort(starts, numbers);
        _starts = starts;
        _numbers = numbers;
    }

    /// <summary>Returns, for each occurrence of a keyword in <paramref name="data"/>, the objects that start last at or before it.</summary>
    /// <param name="data">The bytes the objects are written in.</param>
    /// <param name="keywords">The bytes to look for, such as type names.</param>
    /// <returns>The numbers of the objects holding a keyword.</returns>
    public HashSet<int> Holding(ReadOnlySpan<byte> data, params ReadOnlySpan<byte[]> keywords)
    {
        var owners = new HashSet<int>();
        var added = -1;
        foreach (var keyword in keywords)
        {
            for (var at = PdfObjectParser.IndexOf(data, keyword, 0); at >= 0; at = PdfObjectParser.IndexOf(data, keyword, at + keyword.Length))
            {
                // A hostile index can start thousands of objects at one place: add each such run once, not once per occurrence.
                var after = CountAtOrBefore(at);
                if (after == added)
                {
                    continue;
                }

                added = after;
                for (var i = after - 1; i >= 0 && _starts[i] == _starts[after - 1]; i--)
                {
                    owners.Add(_numbers[i]);
                }
            }
        }

        return owners;
    }

    private int CountAtOrBefore(long position)
    {
        var low = 0;
        var high = _starts.Length;
        while (low < high)
        {
            var middle = (low + high) >>> 1;
            if (_starts[middle] <= position)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }
}
