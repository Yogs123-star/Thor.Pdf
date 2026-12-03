// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Collections.Concurrent;
using System.Text;

namespace Thor.Pdf.Fonts;

/// <summary>A character code read from a string, with the number of bytes it used.</summary>
internal readonly record struct CharCode(int Value, int Length);

/// <summary>A codespace range: codes of <see cref="Length"/> bytes whose bytes each lie between the bounds.</summary>
internal sealed record CodespaceRange(byte[] Low, byte[] High)
{
    public int Length => Low.Length;

    public bool Matches(ReadOnlySpan<byte> bytes)
    {
        for (var i = 0; i < Low.Length; i++)
        {
            if (bytes[i] < Low[i] || bytes[i] > High[i])
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>A run of codes mapped to Unicode: either from a start value, or one string per code.</summary>
internal sealed record UnicodeRange(int Low, int High, string? Start, string[]? Values);

/// <summary>A run of codes mapped to consecutive CIDs.</summary>
internal readonly record struct CidRange(int Low, int High, int FirstCid);

/// <summary>A CMap (ISO 32000-1, 9.7.5 and 9.10.3): codespaces, code-to-CID and code-to-Unicode mappings.</summary>
internal sealed class CMap
{
    /// <summary>Codes below this, up to the highest code mapped, have a slot in <see cref="_unicodeTable"/>.</summary>
    private const int MaxTableCodes = 0x10000;

    /// <summary>Fills the slot of a code looked up without a mapping, since null marks a code not looked up yet.</summary>
    private static readonly string Unmapped = new('?', 1);

    private readonly ConcurrentDictionary<int, string?> _unicodeCache = new();
    private readonly RangeLookup<UnicodeRange> _unicodeLookup;
    private readonly RangeLookup<CidRange> _cidLookup;
    private readonly CMap? _base;

    /// <summary>The text of each code looked up so far, filled on first use: a glyph costs an array read, not a dictionary lookup.</summary>
    private readonly string?[] _unicodeTable;

    public CMap(
        IReadOnlyList<CodespaceRange> codespaces,
        IReadOnlyDictionary<int, string> unicodeChars,
        IReadOnlyList<UnicodeRange> unicodeRanges,
        IReadOnlyDictionary<int, int> cidChars,
        IReadOnlyList<CidRange> cidRanges,
        bool isVertical,
        string? baseCMapName,
        CMap? baseCMap = null)
    {
        _base = baseCMap;
        Codespaces = codespaces;
        UnicodeChars = unicodeChars;
        UnicodeRanges = unicodeRanges;
        CidChars = cidChars;
        CidRanges = cidRanges;
        IsVertical = isVertical;
        BaseCMapName = baseCMapName;
        _unicodeLookup = new RangeLookup<UnicodeRange>(unicodeRanges.Select(r => (r.Low, r.High, r)));
        _cidLookup = new RangeLookup<CidRange>(cidRanges.Select(r => (r.Low, r.High, r)));
        _unicodeTable = new string?[TableLength(unicodeChars.Keys.Concat(unicodeRanges.Select(r => r.High)))];
    }

    public IReadOnlyList<CodespaceRange> Codespaces { get; }

    public IReadOnlyDictionary<int, string> UnicodeChars { get; }

    public IReadOnlyList<UnicodeRange> UnicodeRanges { get; }

    public IReadOnlyDictionary<int, int> CidChars { get; }

    public IReadOnlyList<CidRange> CidRanges { get; }

    public bool IsVertical { get; }

    /// <summary>The CMap named by <c>usecmap</c>, if any.</summary>
    public string? BaseCMapName { get; }

    public bool HasUnicodeMappings => UnicodeChars.Count > 0 || UnicodeRanges.Count > 0;

    /// <summary>Reads the next code at <paramref name="offset"/> using the codespace ranges.</summary>
    public CharCode ReadCode(ReadOnlySpan<byte> bytes, int offset)
    {
        var remaining = bytes.Length - offset;
        for (var length = 1; length <= 4 && length <= remaining; length++)
        {
            var candidate = bytes.Slice(offset, length);
            foreach (var range in Codespaces)
            {
                if (range.Length == length && range.Matches(candidate))
                {
                    return new CharCode(ToInt(candidate), length);
                }
            }
        }

        // No codespace matches: fall back on the shortest declared code length (ISO 32000-1, 9.7.6.3).
        var fallback = Math.Min(Codespaces.Count == 0 ? 1 : Codespaces.Min(range => range.Length), remaining);
        return new CharCode(ToInt(bytes.Slice(offset, fallback)), fallback);
    }

    /// <summary>
    /// The Unicode text of a code, or null. Codes outside the table go through a dictionary: a static lambda with state,
    /// unlike the method group, allocates no delegate per call.
    /// </summary>
    public string? ToUnicode(int code)
    {
        var table = _unicodeTable;
        if ((uint)code >= (uint)table.Length)
        {
            return _unicodeCache.GetOrAdd(code, static (key, map) => map.LookupUnicode(key), this);
        }

        var text = Volatile.Read(ref table[code]) ?? Remember(table, code);
        return ReferenceEquals(text, Unmapped) ? null : text;
    }

    /// <summary>
    /// The number of slots of a table filled on first use: one per code, or CID, up to the highest one mapped, below
    /// <see cref="MaxTableCodes"/>. Those above the highest mapped have no mapping of their own, and are rare enough to
    /// keep their slower lookup. Negative ones never get a slot.
    /// </summary>
    internal static int TableLength(IEnumerable<int> mappedCodes)
    {
        var highest = mappedCodes.DefaultIfEmpty(-1).Max();
        return highest >= MaxTableCodes ? MaxTableCodes : Math.Max(highest + 1, 0);
    }

    /// <summary>Looks a code up and stores the answer; when threads race, every one returns the answer stored first, as <c>GetOrAdd</c> does.</summary>
    private string Remember(string?[] table, int code) =>
        Interlocked.CompareExchange(ref table[code], LookupUnicode(code) ?? Unmapped, null) ?? table[code]!;

    public int? ToCid(int code)
    {
        if (CidChars.TryGetValue(code, out var cid))
        {
            return cid;
        }

        return _cidLookup.TryFind(code, out var range, out _) ? range.FirstCid + (code - range.Low) : _base?.ToCid(code);
    }

    private string? LookupUnicode(int code)
    {
        if (UnicodeChars.TryGetValue(code, out var value))
        {
            return value;
        }

        if (!_unicodeLookup.TryFind(code, out var range, out _))
        {
            return null;
        }

        var offset = code - range.Low;
        if (range.Values is not null)
        {
            return offset < range.Values.Length ? range.Values[offset] : null;
        }

        return Increment(range.Start!, offset);
    }

    /// <summary>Adds <paramref name="offset"/> to the last code point of <paramref name="start"/>, as bfrange requires.</summary>
    internal static string Increment(string start, int offset)
    {
        if (offset == 0 || start.Length == 0)
        {
            return start;
        }

        // Without surrogates, every character is a code point: only the last changes (OPT-25).
        if (!start.AsSpan().ContainsAnyInRange((char)0xD800, (char)0xDFFF))
        {
            var value = start[^1] + offset;
            if (!Rune.IsValid(value))
            {
                return start;
            }

            var rune = new Rune(value);
            return string.Create(start.Length - 1 + rune.Utf16SequenceLength, (start, rune), static (span, state) =>
            {
                state.start.AsSpan(0, state.start.Length - 1).CopyTo(span);
                state.rune.EncodeToUtf16(span[(state.start.Length - 1)..]);
            });
        }

        var runes = start.EnumerateRunes().Select(rune => rune.Value).ToArray();
        var last = runes[^1] + offset;
        if (last is < 0 or > 0x10FFFF || (last is >= 0xD800 and <= 0xDFFF))
        {
            return start;
        }

        runes[^1] = last;
        var builder = new StringBuilder();
        foreach (var value in runes)
        {
            builder.Append(char.ConvertFromUtf32(value));
        }

        return builder.ToString();
    }

    internal static int ToInt(ReadOnlySpan<byte> bytes)
    {
        var value = 0;
        foreach (var b in bytes)
        {
            value = (value << 8) | b;
        }

        return value;
    }
}
