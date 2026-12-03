// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

namespace Thor.Pdf.Fonts;

/// <summary>
/// Finds which integer range contains a value in O(log n), even when a hostile file declares many ranges.
/// When ranges overlap, the one that starts last wins.
/// </summary>
internal sealed class RangeLookup<T>
{
    private readonly int[] _lows;
    private readonly int[] _highs;
    private readonly int[] _highestSoFar;
    private readonly T[] _values;

    public RangeLookup(IEnumerable<(int Low, int High, T Value)> ranges)
    {
        var sorted = ranges.Where(r => r.High >= r.Low).OrderBy(r => r.Low).ToArray();
        _lows = sorted.Select(r => r.Low).ToArray();
        _highs = sorted.Select(r => r.High).ToArray();
        _values = sorted.Select(r => r.Value).ToArray();
        _highestSoFar = new int[sorted.Length];
        for (var i = 0; i < sorted.Length; i++)
        {
            _highestSoFar[i] = i == 0 ? _highs[0] : Math.Max(_highestSoFar[i - 1], _highs[i]);
        }
    }

    public int Count => _lows.Length;

    public bool TryFind(int value, out T found, out int low)
    {
        var index = Array.BinarySearch(_lows, value);
        if (index < 0)
        {
            index = ~index - 1;
        }
        else
        {
            while (index + 1 < _lows.Length && _lows[index + 1] == value)
            {
                index++;
            }
        }

        for (var i = index; i >= 0 && _highestSoFar[i] >= value; i--)
        {
            if (_highs[i] >= value)
            {
                found = _values[i];
                low = _lows[i];
                return true;
            }
        }

        found = default!;
        low = 0;
        return false;
    }
}
