// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Thor.Pdf.Parsing;

namespace Thor.Pdf.Filters;

/// <summary>ASCIIHexDecode (ISO 32000-1, 7.4.2).</summary>
internal static class AsciiHexDecoder
{
    public static byte[] Decode(byte[] data)
    {
        var output = new List<byte>(data.Length / 2);
        var high = -1;
        foreach (var b in data)
        {
            if (b == (byte)'>')
            {
                break;
            }

            var value = PdfLexer.HexValue(b);
            if (value < 0)
            {
                continue;
            }

            if (high < 0)
            {
                high = value;
            }
            else
            {
                output.Add((byte)((high << 4) | value));
                high = -1;
            }
        }

        if (high >= 0)
        {
            output.Add((byte)(high << 4));
        }

        return [.. output];
    }
}

/// <summary>ASCII85Decode (ISO 32000-1, 7.4.3).</summary>
internal static class Ascii85Decoder
{
    public static byte[] Decode(byte[] data)
    {
        var output = new List<byte>(data.Length);
        var group = new int[5];
        var count = 0;
        var start = data.Length >= 2 && data[0] == (byte)'<' && data[1] == (byte)'~' ? 2 : 0;
        for (var i = start; i < data.Length; i++)
        {
            var b = data[i];
            if (b == (byte)'~')
            {
                break;
            }

            if (PdfLexer.IsWhitespace(b))
            {
                continue;
            }

            if (b == (byte)'z' && count == 0)
            {
                output.AddRange([0, 0, 0, 0]);
                continue;
            }

            if (b is < (byte)'!' or > (byte)'u')
            {
                continue;
            }

            group[count++] = b - '!';
            if (count == 5)
            {
                Emit(group, 4, output);
                count = 0;
            }
        }

        if (count > 1)
        {
            for (var i = count; i < 5; i++)
            {
                group[i] = 84;
            }

            Emit(group, count - 1, output);
        }

        return [.. output];
    }

    private static void Emit(int[] group, int byteCount, List<byte> output)
    {
        long value = 0;
        foreach (var digit in group)
        {
            value = (value * 85) + digit;
        }

        for (var i = 0; i < byteCount; i++)
        {
            output.Add((byte)((value >> (24 - (8 * i))) & 0xFF));
        }
    }
}

/// <summary>RunLengthDecode (ISO 32000-1, 7.4.5).</summary>
internal static class RunLengthDecoder
{
    public static byte[] Decode(byte[] data, long maxDecodedBytes)
    {
        var output = new List<byte>(data.Length * 2);
        var i = 0;
        while (i < data.Length)
        {
            var length = data[i++];
            if (length == 128)
            {
                break;
            }

            if (length < 128)
            {
                var count = Math.Min(length + 1, data.Length - i);
                for (var j = 0; j < count; j++)
                {
                    output.Add(data[i + j]);
                }

                i += count;
            }
            else if (i < data.Length)
            {
                var repeated = data[i++];
                for (var j = 0; j < 257 - length; j++)
                {
                    output.Add(repeated);
                }
            }

            StreamDecoder.EnsureWithinLimit(output.Count, maxDecodedBytes);
        }

        return [.. output];
    }
}

/// <summary>LZWDecode (ISO 32000-1, 7.4.4.2): variable code length from 9 to 12 bits.</summary>
internal static class LzwDecoder
{
    private const int ClearTable = 256;
    private const int EndOfData = 257;

    public static byte[] Decode(byte[] data, bool earlyChange, long maxDecodedBytes)
    {
        var table = NewTable();
        var output = new List<byte>(data.Length * 3);
        var codeLength = 9;
        var bitBuffer = 0L;
        var bitCount = 0;
        byte[]? previous = null;
        var early = earlyChange ? 1 : 0;
        foreach (var b in data)
        {
            bitBuffer = (bitBuffer << 8) | b;
            bitCount += 8;
            while (bitCount >= codeLength)
            {
                var code = (int)((bitBuffer >> (bitCount - codeLength)) & ((1 << codeLength) - 1));
                bitCount -= codeLength;
                bitBuffer &= (1L << bitCount) - 1;
                if (code == ClearTable)
                {
                    table = NewTable();
                    codeLength = 9;
                    previous = null;
                    continue;
                }

                if (code == EndOfData)
                {
                    return [.. output];
                }

                byte[] entry;
                if (code < table.Count)
                {
                    entry = table[code];
                    if (previous is not null)
                    {
                        table.Add([.. previous, entry[0]]);
                    }
                }
                else if (previous is not null)
                {
                    entry = [.. previous, previous[0]];
                    table.Add(entry);
                }
                else
                {
                    return [.. output];
                }

                output.AddRange(entry);
                StreamDecoder.EnsureWithinLimit(output.Count, maxDecodedBytes);
                previous = entry;
                if (table.Count + early >= (1 << codeLength) && codeLength < 12)
                {
                    codeLength++;
                }
            }
        }

        return [.. output];
    }

    private static List<byte[]> NewTable()
    {
        var table = new List<byte[]>(4096);
        for (var i = 0; i < 256; i++)
        {
            table.Add([(byte)i]);
        }

        table.Add([]);
        table.Add([]);
        return table;
    }
}
