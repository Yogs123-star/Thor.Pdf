// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

namespace Thor.Pdf.Drawing;

/// <summary>
/// CCITT fax decoding (ITU-T T.4 and T.6), as a TIFF holds it: modified Huffman rows (TIFF compression 2), Group 3 one- or
/// two-dimensional (3) and Group 4 (4). Rows come out packed, a set bit for a black pixel, which a TIFF reads as a sample
/// of 1. Uncompressed mode is not read.
/// </summary>
internal static class CcittDecoder
{
    private const int LookupBits = 13;

    // The run-length codes of T.4, tables 2 and 3, in order of run: terminating codes 0 to 63, make-up codes 64 to 1728,
    // then the make-up codes 1792 to 2560 shared by both colours.
    private const string WhiteTerminating =
        "00110101 000111 0111 1000 1011 1100 1110 1111 10011 10100 00111 01000 001000 000011 110100 110101 101010 101011 " +
        "0100111 0001100 0001000 0010111 0000011 0000100 0101000 0101011 0010011 0100100 0011000 00000010 00000011 " +
        "00011010 00011011 00010010 00010011 00010100 00010101 00010110 00010111 00101000 00101001 00101010 00101011 " +
        "00101100 00101101 00000100 00000101 00001010 00001011 01010010 01010011 01010100 01010101 00100100 00100101 " +
        "01011000 01011001 01011010 01011011 01001010 01001011 00110010 00110011 00110100";

    private const string WhiteMakeUp =
        "11011 10010 010111 0110111 00110110 00110111 01100100 01100101 01101000 01100111 011001100 011001101 011010010 " +
        "011010011 011010100 011010101 011010110 011010111 011011000 011011001 011011010 011011011 010011000 010011001 " +
        "010011010 011000 010011011";

    private const string BlackTerminating =
        "0000110111 010 11 10 011 0011 0010 00011 000101 000100 0000100 0000101 0000111 00000100 00000111 000011000 " +
        "0000010111 0000011000 0000001000 00001100111 00001101000 00001101100 00000110111 00000101000 00000010111 " +
        "00000011000 000011001010 000011001011 000011001100 000011001101 000001101000 000001101001 000001101010 " +
        "000001101011 000011010010 000011010011 000011010100 000011010101 000011010110 000011010111 000001101100 " +
        "000001101101 000011011010 000011011011 000001010100 000001010101 000001010110 000001010111 000001100100 " +
        "000001100101 000001010010 000001010011 000000100100 000000110111 000000111000 000000100111 000000101000 " +
        "000001011000 000001011001 000000101011 000000101100 000001011010 000001100110 000001100111";

    private const string BlackMakeUp =
        "0000001111 000011001000 000011001001 000001011011 000000110011 000000110100 000000110101 0000001101100 " +
        "0000001101101 0000001001010 0000001001011 0000001001100 0000001001101 0000001110010 0000001110011 " +
        "0000001110100 0000001110101 0000001110110 0000001110111 0000001010010 0000001010011 0000001010100 " +
        "0000001010101 0000001011010 0000001011011 0000001100100 0000001100101";

    private const string SharedMakeUp =
        "00000001000 00000001100 00000001101 000000010010 000000010011 000000010100 000000010101 000000010110 " +
        "000000010111 000000011100 000000011101 000000011110 000000011111";

    // Each entry: the run in its low 16 bits, the code's length above; 0 where no code starts with those bits.
    private static readonly int[] White = Lookup(WhiteTerminating, WhiteMakeUp);
    private static readonly int[] Black = Lookup(BlackTerminating, BlackMakeUp);

    /// <summary>Decodes rows of pixels; rows the data does not reach stay white.</summary>
    /// <param name="data">The coded strip or tile.</param>
    /// <param name="width">The pixels in a row.</param>
    /// <param name="rows">The rows.</param>
    /// <param name="compression">The TIFF compression: 2, 3 or 4.</param>
    /// <param name="twoDimensional">For Group 3, whether rows may be coded against the one above (T4Options bit 0).</param>
    internal static byte[] Decode(byte[] data, int width, int rows, int compression, bool twoDimensional)
    {
        var stride = (width + 7) / 8;
        var output = DecodedImage.Allocate((long)stride * rows, "TIFF image");
        var reader = new BitReader(data);
        var reference = new int[(2 * width) + 8];
        var current = new int[(2 * width) + 8];
        var referenceCount = 0;
        reference[0] = reference[1] = reference[2] = width; // An imaginary white row above the first.
        for (var row = 0; row < rows && !reader.AtEnd; row++)
        {
            var oneDimensional = compression == 2 || (compression == 3 && !twoDimensional);
            if (compression == 3)
            {
                reader.SkipEndOfLine();
                if (reader.AtEnd)
                {
                    break;
                }

                oneDimensional = !twoDimensional || reader.Read(1) == 1;
            }

            var count = oneDimensional ? OneDimensionalRow(reader, width, current) : TwoDimensionalRow(reader, width, reference, current);
            Fill(output.AsSpan(row * stride, stride), current, count, width);
            (reference, current) = (current, reference);
            referenceCount = count;
            reference[referenceCount] = reference[referenceCount + 1] = reference[referenceCount + 2] = width;
            if (compression == 2)
            {
                reader.AlignToByte();
            }
        }

        return output;
    }

    /// <summary>Reads a row of alternating white and black runs into its changing elements; returns their count.</summary>
    private static int OneDimensionalRow(BitReader reader, int width, int[] changes)
    {
        var count = 0;
        var position = 0;
        var white = true;
        while (position < width)
        {
            position = Math.Min(width, position + Run(reader, white));
            changes[count++] = position;
            white = !white;
            Guard(count, changes);
        }

        return count;
    }

    /// <summary>Reads a row coded against <paramref name="reference"/> (T.4, 4.2); returns the count of its changing elements.</summary>
    private static int TwoDimensionalRow(BitReader reader, int width, int[] reference, int[] changes)
    {
        var count = 0;
        var a0 = -1;
        var color = 0; // 0 white, 1 black: the colour of the run starting at a0.
        var i = 0;
        while (a0 < width)
        {
            // b1: the first changing element of the reference row right of a0 that turns to the other colour; b2 the next.
            while (i > 0 && reference[i - 1] > a0)
            {
                i--;
            }

            while (reference[i] <= a0)
            {
                i++;
            }

            if ((i & 1) != color)
            {
                i++;
            }

            var (b1, b2) = (reference[i], reference[i + 1]);
            var mode = Mode(reader);
            if (mode == Pass)
            {
                a0 = b2;
            }
            else if (mode == Horizontal)
            {
                var start = Math.Max(a0, 0);
                var a1 = Math.Min(width, start + Run(reader, color == 0));
                var a2 = Math.Min(width, a1 + Run(reader, color != 0));
                changes[count++] = a1;
                changes[count++] = a2;
                a0 = a2;
            }
            else
            {
                var a1 = b1 + mode;
                if (a1 < Math.Max(a0, 0) || a1 > width)
                {
                    throw new InvalidDataException("The CCITT data of the TIFF image is damaged.");
                }

                changes[count++] = a1;
                a0 = a1;
                color ^= 1;
            }

            Guard(count, changes);
        }

        return count;
    }

    /// <summary>Stops a row of empty runs, which would never reach its end, before it overruns its buffer.</summary>
    private static void Guard(int count, int[] changes)
    {
        if (count >= changes.Length - 4)
        {
            throw new InvalidDataException("The CCITT data of the TIFF image is damaged.");
        }
    }

    private const int Pass = 100;
    private const int Horizontal = 101;

    /// <summary>The next two-dimensional mode: <see cref="Pass"/>, <see cref="Horizontal"/>, or the offset of a vertical mode.</summary>
    private static int Mode(BitReader reader)
    {
        var bits = reader.Peek(7);
        (int Length, int Mode) code = bits switch
        {
            >= 0b1000000 => (1, 0),
            >= 0b0110000 => (3, 1),
            >= 0b0100000 => (3, -1),
            >= 0b0010000 => (3, Horizontal),
            >= 0b0001000 => (4, Pass),
            >= 0b0000110 => (6, 2),
            >= 0b0000100 => (6, -2),
            0b0000011 => (7, 3),
            0b0000010 => (7, -3),
            _ => throw new PdfUnsupportedFeatureException("The CCITT data of the TIFF image uses a mode not read here, or is damaged."),
        };
        reader.Skip(code.Length);
        return code.Mode;
    }

    /// <summary>A run of one colour: make-up codes, then the terminating code under 64.</summary>
    private static int Run(BitReader reader, bool white)
    {
        var table = white ? White : Black;
        var total = 0;
        while (true)
        {
            var entry = table[reader.Peek(LookupBits)];
            if (entry == 0)
            {
                throw new InvalidDataException("The CCITT data of the TIFF image is damaged.");
            }

            reader.Skip(entry >> 16);
            var run = entry & 0xFFFF;
            total += run;
            if (run < 64)
            {
                return total;
            }
        }
    }

    /// <summary>Sets the black pixels of a row: from each odd changing element to the next.</summary>
    private static void Fill(Span<byte> row, int[] changes, int count, int width)
    {
        for (var k = 0; k < count; k += 2)
        {
            var end = k + 1 < count ? changes[k + 1] : width;
            for (var x = changes[k]; x < end; x++)
            {
                row[x >> 3] |= (byte)(0x80 >> (x & 7));
            }
        }
    }

    private static int[] Lookup(string terminating, string makeUp)
    {
        var table = new int[1 << LookupBits];
        Add(table, terminating, 0);
        Add(table, makeUp, 64);
        Add(table, SharedMakeUp, 1792);
        return table;
    }

    private static void Add(int[] table, string codes, int firstRun)
    {
        var run = firstRun;
        foreach (var code in codes.Split(' '))
        {
            var value = Convert.ToInt32(code, 2) << (LookupBits - code.Length);
            for (var suffix = 0; suffix < 1 << (LookupBits - code.Length); suffix++)
            {
                // Two codes on the same bits would mean a mistyped table: the codes are prefix-free.
                table[value | suffix] = table[value | suffix] == 0 ? run | (code.Length << 16) : throw new InvalidOperationException($"CCITT code {code} overlaps another.");
            }

            run += firstRun == 0 ? 1 : 64;
        }
    }

    /// <summary>Reads bits, most significant first; past the end it reads zeros.</summary>
    private sealed class BitReader(byte[] data)
    {
        private long _position;

        internal bool AtEnd => _position >= (long)data.Length * 8;

        internal int Peek(int count)
        {
            var value = 0;
            for (var k = 0; k < count; k++)
            {
                var bit = _position + k;
                var index = bit >> 3;
                value = (value << 1) | (index < data.Length ? (data[index] >> (7 - (int)(bit & 7))) & 1 : 0);
            }

            return value;
        }

        internal int Read(int count)
        {
            var value = Peek(count);
            _position += count;
            return value;
        }

        internal void Skip(int count) => _position += count;

        internal void AlignToByte() => _position = (_position + 7) & ~7L;

        /// <summary>Skips an end-of-line code (eleven zeros or more, the fill, then a one) if one comes next.</summary>
        internal void SkipEndOfLine()
        {
            var zeros = 0;
            while (!AtEnd && Peek(1) == 0)
            {
                _position++;
                zeros++;
            }

            if (AtEnd)
            {
                return; // Fill to the end of the data.
            }

            if (zeros >= 11)
            {
                _position++;
            }
            else
            {
                _position -= zeros;
            }
        }
    }
}
