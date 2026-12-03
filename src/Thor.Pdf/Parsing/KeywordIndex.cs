// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

namespace Thor.Pdf.Parsing;

/// <summary>Finds where a stream ends when its /Length is wrong, without rescanning the file for each stream.</summary>
internal interface IStreamEndLocator
{
    /// <summary>Returns the offset of the first <c>endstream</c> at or after <paramref name="position"/>, or -1.</summary>
    int FindEndStream(int position);

    /// <summary>Returns the offset of the first <c>endobj</c> at or after <paramref name="position"/>, or -1.</summary>
    int FindEndObj(int position);
}

/// <summary>The sorted offsets of every occurrence of a keyword in a file, built in one pass.</summary>
internal sealed class KeywordIndex
{
    private readonly int[] _positions;

    public KeywordIndex(ReadOnlySpan<byte> data, ReadOnlySpan<byte> keyword)
    {
        var positions = new List<int>();
        var start = 0;
        while (start < data.Length)
        {
            var found = data[start..].IndexOf(keyword);
            if (found < 0)
            {
                break;
            }

            positions.Add(start + found);
            start += found + keyword.Length;
        }

        _positions = [.. positions];
    }

    public int NextAtOrAfter(int position)
    {
        var index = Array.BinarySearch(_positions, position);
        if (index < 0)
        {
            index = ~index;
        }

        return index < _positions.Length ? _positions[index] : -1;
    }
}
