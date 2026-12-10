// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

namespace Thor.Pdf.Drawing;

/// <summary>
/// Decodes WebP lossless images (RFC 9649): prefix-coded ARGB with LZ77 backward references and a colour cache,
/// meta prefix codes, and the predictor, colour, subtract-green and colour-indexing transforms. Also decodes the alpha
/// of a lossy WebP file (its <c>ALPH</c> chunk), raw or lossless, with its prediction filter.
/// </summary>
internal static class Vp8lDecoder
{
    private const int MaxSize = 1 << 14;

    private static readonly int[] CodeLengthOrder = [17, 18, 0, 1, 2, 3, 4, 5, 16, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15];

    private static readonly sbyte[] DistanceMap =
    [
        0, 1, 1, 0, 1, 1, -1, 1, 0, 2, 2, 0, 1, 2, -1, 2, 2, 1, -2, 1, 2, 2, -2, 2, 0, 3, 3, 0, 1, 3, -1, 3, 3, 1, -3, 1,
        2, 3, -2, 3, 3, 2, -3, 2, 0, 4, 4, 0, 1, 4, -1, 4, 4, 1, -4, 1, 3, 3, -3, 3, 2, 4, -2, 4, 4, 2, -4, 2, 0, 5,
        3, 4, -3, 4, 4, 3, -4, 3, 5, 0, 1, 5, -1, 5, 5, 1, -5, 1, 2, 5, -2, 5, 5, 2, -5, 2, 4, 4, -4, 4, 3, 5, -3, 5,
        5, 3, -5, 3, 0, 6, 6, 0, 1, 6, -1, 6, 6, 1, -6, 1, 2, 6, -2, 6, 6, 2, -6, 2, 4, 5, -4, 5, 5, 4, -5, 4, 3, 6,
        -3, 6, 6, 3, -6, 3, 0, 7, 7, 0, 1, 7, -1, 7, 5, 5, -5, 5, 7, 1, -7, 1, 4, 6, -4, 6, 6, 4, -6, 4, 2, 7, -2, 7,
        7, 2, -7, 2, 3, 7, -3, 7, 7, 3, -7, 3, 5, 6, -5, 6, 6, 5, -6, 5, 8, 0, 4, 7, -4, 7, 7, 4, -7, 4, 8, 1, 8, 2,
        6, 6, -6, 6, 8, 3, 5, 7, -5, 7, 7, 5, -7, 5, 8, 4, 6, 7, -6, 7, 7, 6, -7, 6, 8, 5, 7, 7, -7, 7, 8, 6, 8, 7,
    ];

    /// <summary>The image as RGB and alpha (null when every pixel is opaque); null when the data is broken.</summary>
    public static (int Width, int Height, byte[] Rgb, byte[]? Alpha)? Decode(ReadOnlySpan<byte> data)
    {
        try
        {
            if (data.Length < 5 || data[0] != 0x2F)
            {
                return null;
            }

            var bits = new BitReader(data.ToArray(), 1);
            var width = bits.Read(14) + 1;
            var height = bits.Read(14) + 1;
            bits.Read(1); // Alpha is used: a hint only.
            if (bits.Read(3) != 0)
            {
                return null;
            }

            var argb = ReadImageStream(ref bits, width, height);
            var rgb = new byte[width * height * 3];
            var alpha = new byte[width * height];
            var opaque = true;
            for (var i = 0; i < argb.Length; i++)
            {
                var pixel = argb[i];
                rgb[3 * i] = (byte)(pixel >> 16);
                rgb[(3 * i) + 1] = (byte)(pixel >> 8);
                rgb[(3 * i) + 2] = (byte)pixel;
                alpha[i] = (byte)(pixel >> 24);
                opaque &= alpha[i] == 255;
            }

            return (width, height, rgb, opaque ? null : alpha);
        }
        catch (Exception ex) when (ex is IndexOutOfRangeException or ArgumentOutOfRangeException or InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>The alpha of an <c>ALPH</c> chunk; null when it cannot be read (the image is then drawn opaque).</summary>
    public static byte[]? DecodeAlpha(ReadOnlySpan<byte> chunk, int width, int height)
    {
        try
        {
            if (chunk.Length < 1)
            {
                return null;
            }

            var compression = chunk[0] & 3;
            var filter = (chunk[0] >> 2) & 3;
            byte[] alpha;
            if (compression == 0)
            {
                alpha = chunk.Slice(1, width * height).ToArray();
            }
            else if (compression == 1)
            {
                var bits = new BitReader(chunk[1..].ToArray(), 0);
                var argb = ReadImageStream(ref bits, width, height);
                alpha = [.. argb.Select(pixel => (byte)(pixel >> 8))];
            }
            else
            {
                return null;
            }

            Unfilter(alpha, width, height, filter);
            return alpha;
        }
        catch (Exception ex) when (ex is IndexOutOfRangeException or ArgumentOutOfRangeException or InvalidDataException)
        {
            return null;
        }
    }

    private static void Unfilter(byte[] alpha, int width, int height, int filter)
    {
        if (filter == 0)
        {
            return;
        }

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var i = (y * width) + x;
                int predictor;
                if (x == 0 && y == 0)
                {
                    predictor = 0;
                }
                else if (y == 0)
                {
                    predictor = alpha[i - 1];
                }
                else if (x == 0)
                {
                    predictor = alpha[i - width];
                }
                else
                {
                    int left = alpha[i - 1], top = alpha[i - width], corner = alpha[i - width - 1];
                    predictor = filter switch
                    {
                        1 => left,
                        2 => top,
                        _ => Math.Clamp(left + top - corner, 0, 255),
                    };
                }

                alpha[i] = (byte)(alpha[i] + predictor);
            }
        }
    }

    private enum Transform
    {
        Predictor,
        Color,
        SubtractGreen,
        ColorIndexing,
    }

    private sealed record TransformData(Transform Kind, int Bits, int Width, uint[] Data);

    /// <summary>Transforms, then the spatially coded image; the ARGB pixels with the transforms undone.</summary>
    private static uint[] ReadImageStream(ref BitReader bits, int width, int height)
    {
        if ((long)width * height > (long)MaxSize * MaxSize)
        {
            throw new InvalidDataException();
        }

        var transforms = new List<TransformData>();
        var codedWidth = width;
        var seen = 0;
        while (bits.Read(1) == 1)
        {
            var kind = (Transform)bits.Read(2);
            if ((seen & (1 << (int)kind)) != 0)
            {
                throw new InvalidDataException(); // Each transform at most once.
            }

            seen |= 1 << (int)kind;
            switch (kind)
            {
                case Transform.Predictor or Transform.Color:
                    var sizeBits = bits.Read(3) + 2;
                    var blocksWide = DivRoundUp(codedWidth, 1 << sizeBits);
                    var data = ReadEntropyCodedImage(ref bits, blocksWide, DivRoundUp(height, 1 << sizeBits));
                    transforms.Add(new TransformData(kind, sizeBits, blocksWide, data));
                    break;
                case Transform.SubtractGreen:
                    transforms.Add(new TransformData(kind, 0, 0, []));
                    break;
                default:
                    var size = bits.Read(8) + 1;
                    var table = ReadEntropyCodedImage(ref bits, size, 1);
                    for (var i = 1; i < size; i++)
                    {
                        table[i] = AddPixels(table[i], table[i - 1]);
                    }

                    var widthBits = size <= 2 ? 3 : size <= 4 ? 2 : size <= 16 ? 1 : 0;
                    transforms.Add(new TransformData(kind, widthBits, codedWidth, table));
                    codedWidth = DivRoundUp(codedWidth, 1 << widthBits);
                    break;
            }
        }

        var pixels = ReadSpatiallyCodedImage(ref bits, codedWidth, height);
        for (var t = transforms.Count - 1; t >= 0; t--)
        {
            pixels = Inverse(transforms[t], pixels, transforms[t].Kind == Transform.ColorIndexing ? transforms[t].Width : WidthBefore(transforms, t, width), height);
        }

        return pixels;
    }

    /// <summary>The image width the transform at <paramref name="index"/> works at: the width left by the colour indexing transforms read before it.</summary>
    private static int WidthBefore(List<TransformData> transforms, int index, int width)
    {
        var current = width;
        for (var i = 0; i < index; i++)
        {
            if (transforms[i].Kind == Transform.ColorIndexing)
            {
                current = DivRoundUp(current, 1 << transforms[i].Bits);
            }
        }

        return current;
    }

    private static int DivRoundUp(int a, int b) => (a + b - 1) / b;

    private static uint AddPixels(uint a, uint b) =>
        (((a & 0xFF00FF00u) + (b & 0xFF00FF00u)) & 0xFF00FF00u) | (((a & 0x00FF00FFu) + (b & 0x00FF00FFu)) & 0x00FF00FFu);

    private static uint[] Inverse(TransformData transform, uint[] pixels, int width, int height)
    {
        switch (transform.Kind)
        {
            case Transform.SubtractGreen:
                for (var i = 0; i < pixels.Length; i++)
                {
                    var green = (pixels[i] >> 8) & 0xFF;
                    pixels[i] = (pixels[i] & 0xFF00FF00u) | ((((pixels[i] >> 16) + green) & 0xFF) << 16) | ((pixels[i] + green) & 0xFF);
                }

                return pixels;
            case Transform.Color:
                for (var y = 0; y < height; y++)
                {
                    for (var x = 0; x < width; x++)
                    {
                        var element = transform.Data[((y >> transform.Bits) * transform.Width) + (x >> transform.Bits)];
                        sbyte greenToRed = (sbyte)element, greenToBlue = (sbyte)(element >> 8), redToBlue = (sbyte)(element >> 16);
                        var i = (y * width) + x;
                        var pixel = pixels[i];
                        var green = (sbyte)(pixel >> 8);
                        var red = (int)((pixel >> 16) & 0xFF);
                        var blue = (int)(pixel & 0xFF);
                        red = (red + ((greenToRed * green) >> 5)) & 0xFF;
                        blue = (blue + ((greenToBlue * green) >> 5)) & 0xFF;
                        blue = (blue + ((redToBlue * (sbyte)red) >> 5)) & 0xFF;
                        pixels[i] = (pixel & 0xFF00FF00u) | ((uint)red << 16) | (uint)blue;
                    }
                }

                return pixels;
            case Transform.Predictor:
                InversePredictor(transform, pixels, width, height);
                return pixels;
            default:
                return InverseColorIndexing(transform, pixels, width, height);
        }
    }

    private static void InversePredictor(TransformData transform, uint[] pixels, int width, int height)
    {
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var i = (y * width) + x;
                uint predicted;
                if (y == 0)
                {
                    predicted = x == 0 ? 0xFF000000u : pixels[i - 1];
                }
                else if (x == 0)
                {
                    predicted = pixels[i - width];
                }
                else
                {
                    var mode = (transform.Data[((y >> transform.Bits) * transform.Width) + (x >> transform.Bits)] >> 8) & 0xF;
                    var left = pixels[i - 1];
                    var top = pixels[i - width];
                    var topLeft = pixels[i - width - 1];
                    var topRight = pixels[i - width + 1]; // Past the row above: the first pixel of this row, as the format says.
                    predicted = mode switch
                    {
                        0 => 0xFF000000u,
                        1 => left,
                        2 => top,
                        3 => topRight,
                        4 => topLeft,
                        5 => Average(Average(left, topRight), top),
                        6 => Average(left, topLeft),
                        7 => Average(left, top),
                        8 => Average(topLeft, top),
                        9 => Average(top, topRight),
                        10 => Average(Average(left, topLeft), Average(top, topRight)),
                        11 => Select(left, top, topLeft),
                        12 => ClampAddSubtractFull(left, top, topLeft),
                        13 => ClampAddSubtractHalf(Average(left, top), topLeft),
                        _ => 0xFF000000u,
                    };
                }

                pixels[i] = AddPixels(pixels[i], predicted);
            }
        }
    }

    private static uint Channel(uint pixel, int shift) => (pixel >> shift) & 0xFF;

    private static uint Average(uint a, uint b) => (((a ^ b) & 0xFEFEFEFEu) >> 1) + (a & b);

    private static uint Select(uint left, uint top, uint topLeft)
    {
        var pLeft = 0;
        var pTop = 0;
        for (var shift = 0; shift < 32; shift += 8)
        {
            var estimate = (int)Channel(left, shift) + (int)Channel(top, shift) - (int)Channel(topLeft, shift);
            pLeft += Math.Abs(estimate - (int)Channel(left, shift));
            pTop += Math.Abs(estimate - (int)Channel(top, shift));
        }

        return pLeft < pTop ? left : top;
    }

    private static uint ClampAddSubtractFull(uint a, uint b, uint c)
    {
        uint result = 0;
        for (var shift = 0; shift < 32; shift += 8)
        {
            result |= (uint)Math.Clamp((int)Channel(a, shift) + (int)Channel(b, shift) - (int)Channel(c, shift), 0, 255) << shift;
        }

        return result;
    }

    private static uint ClampAddSubtractHalf(uint a, uint b)
    {
        uint result = 0;
        for (var shift = 0; shift < 32; shift += 8)
        {
            var x = (int)Channel(a, shift);
            result |= (uint)Math.Clamp(x + ((x - (int)Channel(b, shift)) / 2), 0, 255) << shift;
        }

        return result;
    }

    private static uint[] InverseColorIndexing(TransformData transform, uint[] pixels, int width, int height)
    {
        var bitsPerPixel = 8 >> transform.Bits;
        var codedWidth = DivRoundUp(width, 1 << transform.Bits);
        var output = new uint[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var packed = (pixels[(y * codedWidth) + (x >> transform.Bits)] >> 8) & 0xFF;
                var index = transform.Bits == 0 ? packed : (packed >> ((x & ((1 << transform.Bits) - 1)) * bitsPerPixel)) & ((1u << bitsPerPixel) - 1);
                output[(y * width) + x] = index < transform.Data.Length ? transform.Data[index] : 0;
            }
        }

        return output;
    }

    /// <summary>A sub-image (transform data, entropy image, colour table): a colour cache and one prefix code group.</summary>
    private static uint[] ReadEntropyCodedImage(ref BitReader bits, int width, int height) => ReadPixels(ref bits, width, height, isMain: false);

    private static uint[] ReadSpatiallyCodedImage(ref BitReader bits, int width, int height) => ReadPixels(ref bits, width, height, isMain: true);

    private static uint[] ReadPixels(ref BitReader bits, int width, int height, bool isMain)
    {
        var cacheBits = 0;
        if (bits.Read(1) == 1)
        {
            cacheBits = bits.Read(4);
            if (cacheBits is < 1 or > 11)
            {
                throw new InvalidDataException();
            }
        }

        var cacheSize = cacheBits > 0 ? 1 << cacheBits : 0;
        uint[]? meta = null;
        var metaBits = 0;
        var metaWidth = 0;
        var groups = 1;
        if (isMain && bits.Read(1) == 1)
        {
            metaBits = bits.Read(3) + 2;
            metaWidth = DivRoundUp(width, 1 << metaBits);
            meta = ReadEntropyCodedImage(ref bits, metaWidth, DivRoundUp(height, 1 << metaBits));
            for (var i = 0; i < meta.Length; i++)
            {
                meta[i] = (meta[i] >> 8) & 0xFFFF;
                groups = Math.Max(groups, (int)meta[i] + 1);
            }
        }

        var codes = new Huffman[groups][];
        for (var g = 0; g < groups; g++)
        {
            codes[g] =
            [
                ReadCode(ref bits, 256 + 24 + cacheSize), ReadCode(ref bits, 256), ReadCode(ref bits, 256), ReadCode(ref bits, 256), ReadCode(ref bits, 40),
            ];
        }

        var cache = cacheSize > 0 ? new uint[cacheSize] : null;
        var pixels = new uint[width * height];
        var position = 0;
        var cached = 0; // Pixels before this one are in the cache.
        void Cache(int upTo)
        {
            for (; cached < upTo; cached++)
            {
                cache![(int)((0x1E35A7BDu * pixels[cached]) >> (32 - cacheBits))] = pixels[cached];
            }
        }

        while (position < pixels.Length)
        {
            var (x, y) = (position % width, position / width);
            var group = codes[meta is null ? 0 : (int)meta[((y >> metaBits) * metaWidth) + (x >> metaBits)]];
            var symbol = group[0].Read(ref bits);
            if (symbol < 256)
            {
                var red = group[1].Read(ref bits);
                var blue = group[2].Read(ref bits);
                var alpha = group[3].Read(ref bits);
                pixels[position++] = ((uint)alpha << 24) | ((uint)red << 16) | ((uint)symbol << 8) | (uint)blue;
            }
            else if (symbol < 256 + 24)
            {
                var length = PrefixValue(ref bits, symbol - 256);
                var distanceCode = PrefixValue(ref bits, group[4].Read(ref bits));
                int distance;
                if (distanceCode > 120)
                {
                    distance = distanceCode - 120;
                }
                else
                {
                    var (dx, dy) = (DistanceMap[2 * (distanceCode - 1)], DistanceMap[(2 * (distanceCode - 1)) + 1]);
                    distance = Math.Max(1, dx + (dy * width));
                }

                if (distance > position || length > pixels.Length - position)
                {
                    throw new InvalidDataException();
                }

                for (var i = 0; i < length; i++, position++)
                {
                    pixels[position] = pixels[position - distance];
                }
            }
            else
            {
                if (cache is null)
                {
                    throw new InvalidDataException();
                }

                Cache(position);
                pixels[position++] = cache[symbol - 280];
            }

            if (cache is not null)
            {
                Cache(position);
            }
        }

        return pixels;
    }

    private static int PrefixValue(ref BitReader bits, int prefix)
    {
        if (prefix < 4)
        {
            return prefix + 1;
        }

        var extraBits = (prefix - 2) >> 1;
        var offset = (2 + (prefix & 1)) << extraBits;
        return offset + bits.Read(extraBits) + 1;
    }

    private static Huffman ReadCode(ref BitReader bits, int alphabet)
    {
        var lengths = new int[alphabet];
        if (bits.Read(1) == 1)
        {
            var count = bits.Read(1) + 1;
            var first = bits.Read(bits.Read(1) == 1 ? 8 : 1);
            lengths[first] = 1;
            if (count == 2)
            {
                lengths[bits.Read(8)] = 1;
            }

            return new Huffman(lengths);
        }

        var codeLengthLengths = new int[19];
        var number = 4 + bits.Read(4);
        for (var i = 0; i < number; i++)
        {
            codeLengthLengths[CodeLengthOrder[i]] = bits.Read(3);
        }

        var codeLengthCode = new Huffman(codeLengthLengths);
        var maxSymbol = alphabet;
        if (bits.Read(1) == 1)
        {
            var lengthBits = 2 + (2 * bits.Read(3));
            maxSymbol = 2 + bits.Read(lengthBits);
            if (maxSymbol > alphabet)
            {
                throw new InvalidDataException();
            }
        }

        var previous = 8;
        var symbol = 0;
        while (symbol < alphabet)
        {
            if (maxSymbol-- == 0)
            {
                break;
            }

            var code = codeLengthCode.Read(ref bits);
            if (code < 16)
            {
                lengths[symbol++] = code;
                if (code != 0)
                {
                    previous = code;
                }

                continue;
            }

            var (repeat, value) = code switch
            {
                16 => (3 + bits.Read(2), previous),
                17 => (3 + bits.Read(3), 0),
                _ => (11 + bits.Read(7), 0),
            };
            if (symbol + repeat > alphabet)
            {
                throw new InvalidDataException();
            }

            for (var i = 0; i < repeat; i++)
            {
                lengths[symbol++] = value;
            }
        }

        return new Huffman(lengths);
    }

    /// <summary>A canonical prefix code; a code of one symbol is read in no bits.</summary>
    private sealed class Huffman
    {
        private readonly int[] _counts = new int[16];
        private readonly int[] _symbols;
        private readonly int _single = -1;

        public Huffman(int[] lengths)
        {
            var used = 0;
            for (var s = 0; s < lengths.Length; s++)
            {
                if (lengths[s] > 0)
                {
                    _counts[lengths[s]]++;
                    used++;
                }
            }

            _symbols = new int[used];
            if (used == 1)
            {
                _single = Array.FindIndex(lengths, length => length > 0);
            }

            var offsets = new int[16];
            for (var length = 1; length < 16; length++)
            {
                offsets[length] = offsets[length - 1] + _counts[length - 1];
            }

            for (var s = 0; s < lengths.Length; s++)
            {
                if (lengths[s] > 0)
                {
                    _symbols[offsets[lengths[s]]++] = s;
                }
            }

            if (used == 0)
            {
                _single = 0; // An empty code: symbol 0, in no bits.
            }
        }

        public int Read(ref BitReader bits)
        {
            if (_single >= 0)
            {
                return _single;
            }

            int code = 0, first = 0, index = 0;
            for (var length = 1; length < 16; length++)
            {
                code |= bits.Read(1);
                var count = _counts[length];
                if (code - first < count)
                {
                    return _symbols[index + (code - first)];
                }

                index += count;
                first = (first + count) << 1;
                code <<= 1;
            }

            throw new InvalidDataException();
        }
    }

    /// <summary>Reads bits least significant first.</summary>
    private struct BitReader(byte[] data, int start)
    {
        private readonly byte[] _data = data;
        private long _bit = (long)start * 8;

        public int Read(int count)
        {
            var value = 0;
            for (var i = 0; i < count; i++, _bit++)
            {
                var index = _bit >> 3;
                if (index >= _data.Length)
                {
                    throw new InvalidDataException();
                }

                value |= ((_data[index] >> (int)(_bit & 7)) & 1) << i;
            }

            return value;
        }
    }
}
