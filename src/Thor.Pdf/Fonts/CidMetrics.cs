// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Thor.Pdf.Objects;

namespace Thor.Pdf.Fonts;

/// <summary>Per-CID metrics from a <c>/W</c> or <c>/W2</c> array, with a default (ISO 32000-1, 9.7.4.3).</summary>
internal sealed class CidMetrics
{
    private readonly Dictionary<int, double> _single;
    private readonly RangeLookup<double> _ranges;
    private readonly double _default;

    /// <summary>
    /// The value of each CID looked up so far, up to the highest CID declared, filled on first use; NaN marks a CID not
    /// looked up yet, since every value read from the file is finite. Volatile accesses keep each value whole, even
    /// on 32-bit platforms; threads that race store the same value.
    /// </summary>
    private readonly double[] _table;

    private CidMetrics(double defaultValue, Dictionary<int, double> single, RangeLookup<double> ranges, int tableLength)
    {
        _default = defaultValue;
        _single = single;
        _ranges = ranges;
        _table = new double[tableLength];
        Array.Fill(_table, double.NaN);
    }

    public double Get(int cid)
    {
        if ((uint)cid >= (uint)_table.Length)
        {
            return Lookup(cid);
        }

        var value = Volatile.Read(ref _table[cid]);
        if (double.IsNaN(value))
        {
            value = Lookup(cid);
            Volatile.Write(ref _table[cid], value);
        }

        return value;
    }

    /// <summary>True when the array gives <paramref name="cid"/> a value of its own rather than the default.</summary>
    public bool Defines(int cid) => cid >= 0 && (_single.ContainsKey(cid) || _ranges.TryFind(cid, out _, out _));

    private double Lookup(int cid)
    {
        if (cid < 0)
        {
            return _default;
        }

        if (_single.TryGetValue(cid, out var value))
        {
            return value;
        }

        return _ranges.TryFind(cid, out var rangeValue, out _) ? rangeValue : _default;
    }

    public static CidMetrics ReadHorizontal(PdfDictionary? descendant, IPdfObjectResolver resolver)
    {
        var (single, ranges, tableLength) = Read(descendant?.GetArray("W", resolver), resolver, 1);
        return new CidMetrics((descendant?.GetNumber("DW", resolver) ?? 1000) / 1000, single, ranges, tableLength);
    }

    public static CidMetrics ReadVertical(PdfDictionary? descendant, IPdfObjectResolver resolver)
    {
        var defaults = descendant?.GetArray("DW2", resolver).ToNumbers(resolver);
        var (single, ranges, tableLength) = Read(descendant?.GetArray("W2", resolver), resolver, 3);
        return new CidMetrics((defaults is { Length: 2 } ? defaults[1] : -1000) / 1000, single, ranges, tableLength);
    }

    /// <summary>
    /// Reads <c>c [v ...]</c> and <c>c1 c2 v</c> forms; vertical arrays carry three numbers per CID, of which the first
    /// is used. Also gives the length of the table of values: a CID above the highest declared takes the default.
    /// </summary>
    private static (Dictionary<int, double> Single, RangeLookup<double> Ranges, int TableLength) Read(PdfArray? array, IPdfObjectResolver resolver, int valuesPerCid)
    {
        var single = new Dictionary<int, double>();
        var ranges = new List<(int, int, double)>();
        var i = 0;
        while (array is not null && i + 1 < array.Count)
        {
            if (resolver.Resolve(array[i]) is not PdfNumber first)
            {
                i++;
                continue;
            }

            var next = resolver.Resolve(array[i + 1]);
            if (next is PdfArray values)
            {
                for (var j = 0; j + valuesPerCid - 1 < values.Count; j += valuesPerCid)
                {
                    if (resolver.Resolve(values[j]) is PdfNumber value)
                    {
                        single[first.IntValue + (j / valuesPerCid)] = value.Value / 1000;
                    }
                }

                i += 2;
            }
            else if (next is PdfNumber last && i + 2 < array.Count && resolver.Resolve(array[i + 2]) is PdfNumber rangeValue)
            {
                ranges.Add((first.IntValue, last.IntValue, rangeValue.Value / 1000));
                i += 2 + valuesPerCid;
            }
            else
            {
                i++;
            }
        }

        return (single, new RangeLookup<double>(ranges), CMap.TableLength(single.Keys.Concat(ranges.Select(range => range.Item2))));
    }
}
