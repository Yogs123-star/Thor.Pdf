// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

namespace Thor.Pdf.Drawing;

/// <summary>
/// Decodes a VP8 key frame (RFC 6386), the image of a lossy WebP file, to RGB: boolean entropy decoding, intra
/// prediction (16×16, 4×4 and chroma modes), dequantization, inverse WHT and DCT, the loop filter (normal and simple),
/// then YCbCr to RGB with chroma upsampled bilinearly, as libwebp does by default.
/// </summary>
internal static class Vp8Decoder
{
    private const int DcPred = 0, VPred = 1, HPred = 2, TmPred = 3, BPred = 4;
    private const int BDc = 0, BTm = 1, BVe = 2, BHe = 3, BLd = 4, BRd = 5, BVr = 6, BVl = 7, BHd = 8, BHu = 9;

    private static readonly int[] ZigZag = [0, 1, 4, 8, 5, 2, 3, 6, 9, 12, 13, 10, 7, 11, 14, 15];
    private static readonly int[] Bands = [0, 1, 2, 3, 6, 4, 5, 6, 6, 6, 6, 6, 6, 6, 6, 7, 0];
    private static readonly sbyte[] SubblockModeTree = [-BDc, 2, -BTm, 4, -BVe, 6, 8, 12, -BHe, 10, -BRd, -BVr, -BLd, 14, -BVl, 16, -BHd, -BHu];
    private static readonly byte[][] Categories =
    [
        [159], [165, 145], [173, 148, 140], [176, 155, 140, 135], [180, 157, 141, 134, 130],
        [254, 254, 243, 230, 196, 177, 153, 140, 133, 130, 129],
    ];

    private static readonly int[] CategoryBase = [5, 7, 11, 19, 35, 67];

    /// <summary>The image as RGB rows; null when the data is not a VP8 key frame or is broken.</summary>
    public static (int Width, int Height, byte[] Rgb)? Decode(ReadOnlySpan<byte> data)
    {
        try
        {
            return DecodeCore(data.ToArray());
        }
        catch (Exception ex) when (ex is IndexOutOfRangeException or ArgumentOutOfRangeException or InvalidDataException)
        {
            return null;
        }
    }

    private sealed class Segment
    {
        public int Quantizer;
        public int Y1Dc, Y1Ac, Y2Dc, Y2Ac, UvDc, UvAc;
    }

    private sealed class Header
    {
        public bool Segmentation, UpdateMap, AbsoluteDeltas;
        public readonly int[] SegmentQuantizer = new int[4];
        public readonly int[] SegmentFilter = new int[4];
        public readonly byte[] SegmentProbabilities = [255, 255, 255];
        public bool SimpleFilter;
        public int FilterLevel, Sharpness;
        public bool FilterDeltas;
        public readonly int[] RefDeltas = new int[4];
        public readonly int[] ModeDeltas = new int[4];
        public int Partitions;
        public bool SkipEnabled;
        public int SkipProbability;
        public readonly byte[] Coefficients = (byte[])WebpTables.DefaultCoefficientProbabilities.Clone();
        public readonly Segment[] Segments = [new(), new(), new(), new()];
    }

    private static (int, int, byte[])? DecodeCore(byte[] data)
    {
        if (data.Length < 10 || (data[0] & 1) != 0 || data[3] != 0x9D || data[4] != 0x01 || data[5] != 0x2A)
        {
            return null; // Not a key frame.
        }

        var firstSize = (data[0] | (data[1] << 8) | (data[2] << 16)) >> 5;
        var width = (data[6] | (data[7] << 8)) & 0x3FFF;
        var height = (data[8] | (data[9] << 8)) & 0x3FFF;
        if (width == 0 || height == 0 || 10 + firstSize > data.Length || (long)width * height > 1L << 28)
        {
            return null;
        }

        var bits = new BoolDecoder(data, 10, firstSize);
        var header = ReadHeader(ref bits, data, 10 + firstSize, out var partitions);
        var mbWidth = (width + 15) / 16;
        var mbHeight = (height + 15) / 16;
        var stride = mbWidth * 16;
        var uvStride = mbWidth * 8;
        var y = new byte[stride * mbHeight * 16];
        var u = new byte[uvStride * mbHeight * 8];
        var v = new byte[uvStride * mbHeight * 8];

        var topModes = new int[mbWidth * 4];   // Sub-block modes of the row above, for the context of each column.
        var topNonZero = new int[mbWidth * 9]; // Per macroblock: 4 Y, 2 U, 2 V, 1 Y2.
        var filterInfo = new (int Level, bool Inner, bool BPred)[mbWidth * mbHeight];
        var coefficients = new short[25 * 16];
        for (var mbY = 0; mbY < mbHeight; mbY++)
        {
            var leftModes = new int[4];
            var leftNonZero = new int[9];
            ref var tokens = ref partitions[mbY % partitions.Length];
            for (var mbX = 0; mbX < mbWidth; mbX++)
            {
                var segment = header.UpdateMap
                    ? (bits.Bool(header.SegmentProbabilities[0]) ? 2 + (bits.Bool(header.SegmentProbabilities[2]) ? 1 : 0) : (bits.Bool(header.SegmentProbabilities[1]) ? 1 : 0))
                    : 0;
                var skip = header.SkipEnabled && bits.Bool(header.SkipProbability);
                var yMode = !bits.Bool(145) ? BPred : !bits.Bool(156) ? (bits.Bool(163) ? VPred : DcPred) : (bits.Bool(128) ? TmPred : HPred);
                var subModes = new int[16];
                if (yMode == BPred)
                {
                    for (var i = 0; i < 16; i++)
                    {
                        var above = i < 4 ? topModes[(mbX * 4) + i] : subModes[i - 4];
                        var left = (i & 3) == 0 ? leftModes[i >> 2] : subModes[i - 1];
                        var probabilities = WebpTables.KeyFrameSubblockModeProbabilities.AsSpan(((above * 10) + left) * 9, 9);
                        var node = 0;
                        do
                        {
                            node = SubblockModeTree[node + (bits.Bool(probabilities[node >> 1]) ? 1 : 0)];
                        }
                        while (node > 0);
                        subModes[i] = -node;
                    }
                }
                else
                {
                    Array.Fill(subModes, yMode switch { VPred => BVe, HPred => BHe, TmPred => BTm, _ => BDc });
                }

                var uvMode = !bits.Bool(142) ? DcPred : !bits.Bool(114) ? VPred : (bits.Bool(183) ? TmPred : HPred);
                if (Environment.GetEnvironmentVariable("VP8DBG") is not null) Console.Error.WriteLine($"mb {mbX},{mbY} y={yMode} uv={uvMode} skip={skip} seg={segment} sub={string.Join(",", subModes)}");
                for (var i = 0; i < 4; i++)
                {
                    topModes[(mbX * 4) + i] = subModes[12 + i];
                    leftModes[i] = subModes[(i * 4) + 3];
                }

                // Residuals.
                Array.Clear(coefficients);
                var quant = header.Segments[segment];
                var nonZero = false;
                var top = topNonZero.AsSpan(mbX * 9, 9);
                if (!skip)
                {
                    nonZero = ReadResiduals(ref tokens, header, quant, yMode != BPred, coefficients, top, leftNonZero);
                }
                else
                {
                    top[..8].Clear();
                    leftNonZero.AsSpan(0, 8).Clear();
                    if (yMode != BPred)
                    {
                        top[8] = leftNonZero[8] = 0;
                    }
                }

                if (Environment.GetEnvironmentVariable("VP8DBG") is not null) { for (var bb = 0; bb < 24; bb++) Console.Error.WriteLine($"  blk {bb}: {string.Join(" ", coefficients.AsSpan(bb * 16, 16).ToArray())}"); }
                Reconstruct(y, u, v, stride, uvStride, mbX, mbY, mbWidth, yMode, subModes, uvMode, coefficients);
                filterInfo[(mbY * mbWidth) + mbX] = (FilterLevel(header, segment, yMode == BPred), yMode == BPred || nonZero, yMode == BPred);
            }
        }

        if (header.FilterLevel > 0 && Environment.GetEnvironmentVariable("VP8NOLF") is null)
        {
            LoopFilter(header, y, u, v, stride, uvStride, mbWidth, mbHeight, filterInfo);
        }

        return (width, height, ToRgb(y, u, v, stride, uvStride, width, height));
    }

    private static Header ReadHeader(ref BoolDecoder bits, byte[] data, int afterFirst, out BoolDecoder[] partitions)
    {
        var header = new Header();
        bits.Literal(1); // Colour space.
        bits.Literal(1); // Clamping type.
        header.Segmentation = bits.Literal(1) == 1;
        if (header.Segmentation)
        {
            header.UpdateMap = bits.Literal(1) == 1;
            var updateData = bits.Literal(1) == 1;
            if (updateData)
            {
                header.AbsoluteDeltas = bits.Literal(1) == 1;
                for (var i = 0; i < 4; i++)
                {
                    header.SegmentQuantizer[i] = bits.Literal(1) == 1 ? bits.Signed(7) : 0;
                }

                for (var i = 0; i < 4; i++)
                {
                    header.SegmentFilter[i] = bits.Literal(1) == 1 ? bits.Signed(6) : 0;
                }
            }

            if (header.UpdateMap)
            {
                for (var i = 0; i < 3; i++)
                {
                    header.SegmentProbabilities[i] = bits.Literal(1) == 1 ? (byte)bits.Literal(8) : (byte)255;
                }
            }
        }

        header.SimpleFilter = bits.Literal(1) == 1;
        header.FilterLevel = bits.Literal(6);
        header.Sharpness = bits.Literal(3);
        header.FilterDeltas = bits.Literal(1) == 1;
        if (header.FilterDeltas && bits.Literal(1) == 1)
        {
            for (var i = 0; i < 4; i++)
            {
                header.RefDeltas[i] = bits.Literal(1) == 1 ? bits.Signed(6) : 0;
            }

            for (var i = 0; i < 4; i++)
            {
                header.ModeDeltas[i] = bits.Literal(1) == 1 ? bits.Signed(6) : 0;
            }
        }

        var count = 1 << bits.Literal(2);
        header.Partitions = count;
        partitions = new BoolDecoder[count];
        var sizes = afterFirst;
        var start = afterFirst + (3 * (count - 1));
        for (var p = 0; p < count; p++)
        {
            var size = p < count - 1 ? data[sizes + (3 * p)] | (data[sizes + (3 * p) + 1] << 8) | (data[sizes + (3 * p) + 2] << 16) : data.Length - start;
            if (size < 0 || start + size > data.Length)
            {
                throw new InvalidDataException();
            }

            partitions[p] = new BoolDecoder(data, start, size);
            start += size;
        }

        var baseQ = bits.Literal(7);
        var y1Dc = bits.Literal(1) == 1 ? bits.Signed(4) : 0;
        var y2Dc = bits.Literal(1) == 1 ? bits.Signed(4) : 0;
        var y2Ac = bits.Literal(1) == 1 ? bits.Signed(4) : 0;
        var uvDc = bits.Literal(1) == 1 ? bits.Signed(4) : 0;
        var uvAc = bits.Literal(1) == 1 ? bits.Signed(4) : 0;
        for (var s = 0; s < 4; s++)
        {
            var q = header.Segmentation ? (header.AbsoluteDeltas ? header.SegmentQuantizer[s] : baseQ + header.SegmentQuantizer[s]) : baseQ;
            var seg = header.Segments[s];
            seg.Quantizer = q;
            seg.Y1Dc = WebpTables.DcQuantizer[Clamp(q + y1Dc)];
            seg.Y1Ac = WebpTables.AcQuantizer[Clamp(q)];
            seg.Y2Dc = WebpTables.DcQuantizer[Clamp(q + y2Dc)] * 2;
            seg.Y2Ac = Math.Max(8, WebpTables.AcQuantizer[Clamp(q + y2Ac)] * 155 / 100);
            seg.UvDc = Math.Min(132, (int)WebpTables.DcQuantizer[Clamp(q + uvDc)]);
            seg.UvAc = WebpTables.AcQuantizer[Clamp(q + uvAc)];
        }

        bits.Literal(1); // Refresh entropy probabilities: one frame only here.
        for (var i = 0; i < 4 * 8 * 3 * 11; i++)
        {
            if (bits.Bool(WebpTables.CoefficientUpdateProbabilities[i]))
            {
                header.Coefficients[i] = (byte)bits.Literal(8);
            }
        }

        header.SkipEnabled = bits.Literal(1) == 1;
        header.SkipProbability = header.SkipEnabled ? bits.Literal(8) : 0;
        return header;
    }

    private static int Clamp(int q) => Math.Clamp(q, 0, 127);

    private static int FilterLevel(Header header, int segment, bool bPred)
    {
        var level = header.FilterLevel;
        if (header.Segmentation)
        {
            level = header.AbsoluteDeltas ? header.SegmentFilter[segment] : level + header.SegmentFilter[segment];
        }

        if (header.FilterDeltas)
        {
            level += header.RefDeltas[0]; // Intra frame.
            if (bPred)
            {
                level += header.ModeDeltas[0];
            }
        }

        return Math.Clamp(level, 0, 63);
    }

    /// <summary>Reads the coefficients of a macroblock, dequantized; whether any is not zero.</summary>
    private static bool ReadResiduals(ref BoolDecoder bits, Header header, Segment q, bool hasY2, short[] coefficients, Span<int> top, int[] left)
    {
        var any = false;
        var firstY = 0;
        var yType = 3;
        if (hasY2)
        {
            Span<short> y2 = stackalloc short[16];
            var nz = ReadBlock(ref bits, header, 1, top[8] + left[8], 0, q.Y2Dc, q.Y2Ac, y2);
            top[8] = left[8] = nz ? 1 : 0;
            any |= nz;
            InverseWalshHadamard(y2, coefficients);
            firstY = 1;
            yType = 0;
        }

        for (var by = 0; by < 4; by++)
        {
            for (var bx = 0; bx < 4; bx++)
            {
                var block = coefficients.AsSpan(((by * 4) + bx) * 16, 16);
                var nz = ReadBlock(ref bits, header, yType, top[bx] + left[by], firstY, q.Y1Dc, q.Y1Ac, block);
                top[bx] = left[by] = nz ? 1 : 0;
                any |= nz;
            }
        }

        for (var plane = 0; plane < 2; plane++)
        {
            for (var by = 0; by < 2; by++)
            {
                for (var bx = 0; bx < 2; bx++)
                {
                    var block = coefficients.AsSpan((16 + (plane * 4) + (by * 2) + bx) * 16, 16);
                    var t = 4 + (plane * 2) + bx;
                    var l = 4 + (plane * 2) + by;
                    var nz = ReadBlock(ref bits, header, 2, top[t] + left[l], 0, q.UvDc, q.UvAc, block);
                    top[t] = left[l] = nz ? 1 : 0;
                    any |= nz;
                }
            }
        }

        return any;
    }

    /// <summary>Reads one block's tokens from coefficient <paramref name="first"/>; whether any token but end of block was read.</summary>
    private static bool ReadBlock(ref BoolDecoder bits, Header header, int type, int context, int first, int dc, int ac, Span<short> block)
    {
        var probabilities = header.Coefficients.AsSpan(type * 8 * 3 * 11);
        var i = first;
        var p = probabilities.Slice(((Bands[i] * 3) + context) * 11, 11);
        if (!bits.Bool(p[0]))
        {
            return false;
        }

        while (true)
        {
            while (!bits.Bool(p[1]))
            {
                i++;
                if (i == 16)
                {
                    return true;
                }

                p = probabilities.Slice(Bands[i] * 3 * 11, 11); // After a zero: context 0.
            }

            int value;
            int next;
            if (!bits.Bool(p[2]))
            {
                value = 1;
                next = 1;
            }
            else
            {
                if (!bits.Bool(p[3]))
                {
                    value = !bits.Bool(p[4]) ? 2 : 3 + (bits.Bool(p[5]) ? 1 : 0);
                }
                else
                {
                    int category;
                    if (!bits.Bool(p[6]))
                    {
                        category = bits.Bool(p[7]) ? 1 : 0;
                    }
                    else
                    {
                        var high = bits.Bool(p[8]) ? 1 : 0;
                        category = 2 + (2 * high) + (bits.Bool(p[9 + high]) ? 1 : 0);
                    }

                    var extra = 0;
                    foreach (var probability in Categories[category])
                    {
                        extra = (extra << 1) | (bits.Bool(probability) ? 1 : 0);
                    }

                    value = CategoryBase[category] + extra;
                }

                next = 2;
            }

            var signed = bits.Bool(128) ? -value : value;
            block[ZigZag[i]] = (short)(signed * (i > 0 ? ac : dc));
            i++;
            if (i == 16)
            {
                return true;
            }

            p = probabilities.Slice(((Bands[i] * 3) + next) * 11, 11);
            if (!bits.Bool(p[0]))
            {
                return true;
            }
        }
    }

    private static void InverseWalshHadamard(ReadOnlySpan<short> input, short[] output)
    {
        Span<int> temp = stackalloc int[16];
        for (var i = 0; i < 4; i++)
        {
            var a1 = input[i] + input[12 + i];
            var b1 = input[4 + i] + input[8 + i];
            var c1 = input[4 + i] - input[8 + i];
            var d1 = input[i] - input[12 + i];
            temp[i] = a1 + b1;
            temp[4 + i] = c1 + d1;
            temp[8 + i] = a1 - b1;
            temp[12 + i] = d1 - c1;
        }

        for (var i = 0; i < 4; i++)
        {
            var a1 = temp[(4 * i) + 0] + temp[(4 * i) + 3];
            var b1 = temp[(4 * i) + 1] + temp[(4 * i) + 2];
            var c1 = temp[(4 * i) + 1] - temp[(4 * i) + 2];
            var d1 = temp[(4 * i) + 0] - temp[(4 * i) + 3];
            output[((4 * i) + 0) * 16] = (short)((a1 + b1 + 3) >> 3);
            output[((4 * i) + 1) * 16] = (short)((c1 + d1 + 3) >> 3);
            output[((4 * i) + 2) * 16] = (short)((a1 - b1 + 3) >> 3);
            output[((4 * i) + 3) * 16] = (short)((d1 - c1 + 3) >> 3);
        }
    }

    /// <summary>Adds the inverse DCT of <paramref name="block"/> to the 4×4 pixels at <paramref name="at"/>.</summary>
    private static void AddInverseDct(ReadOnlySpan<short> block, byte[] plane, int at, int stride)
    {
        const int C1 = 20091, S1 = 35468;
        Span<int> temp = stackalloc int[16];
        for (var i = 0; i < 4; i++)
        {
            int i0 = block[i], i1 = block[4 + i], i2 = block[8 + i], i3 = block[12 + i];
            var a1 = i0 + i2;
            var b1 = i0 - i2;
            var c1 = ((i1 * S1) >> 16) - (i3 + ((i3 * C1) >> 16));
            var d1 = (i1 + ((i1 * C1) >> 16)) + ((i3 * S1) >> 16);
            temp[i] = a1 + d1;
            temp[12 + i] = a1 - d1;
            temp[4 + i] = b1 + c1;
            temp[8 + i] = b1 - c1;
        }

        for (var r = 0; r < 4; r++)
        {
            int i0 = temp[(r * 4) + 0], i1 = temp[(r * 4) + 1], i2 = temp[(r * 4) + 2], i3 = temp[(r * 4) + 3];
            var a1 = i0 + i2;
            var b1 = i0 - i2;
            var c1 = ((i1 * S1) >> 16) - (i3 + ((i3 * C1) >> 16));
            var d1 = (i1 + ((i1 * C1) >> 16)) + ((i3 * S1) >> 16);
            var row = at + (r * stride);
            plane[row] = Pixel(plane[row] + ((a1 + d1 + 4) >> 3));
            plane[row + 3] = Pixel(plane[row + 3] + ((a1 - d1 + 4) >> 3));
            plane[row + 1] = Pixel(plane[row + 1] + ((b1 + c1 + 4) >> 3));
            plane[row + 2] = Pixel(plane[row + 2] + ((b1 - c1 + 4) >> 3));
        }
    }

    private static byte Pixel(int value) => (byte)Math.Clamp(value, 0, 255);

    private static void Reconstruct(byte[] y, byte[] u, byte[] v, int stride, int uvStride, int mbX, int mbY, int mbWidth, int yMode, int[] subModes, int uvMode, short[] coefficients)
    {
        var x0 = mbX * 16;
        var y0 = mbY * 16;
        if (yMode == BPred)
        {
            for (var i = 0; i < 16; i++)
            {
                var (bx, by) = (i & 3, i >> 2);
                var at = ((y0 + (by * 4)) * stride) + x0 + (bx * 4);
                PredictSubblock(y, stride, at, mbX, mbY, mbWidth, bx, by, subModes[i]);
                AddInverseDct(coefficients.AsSpan(i * 16, 16), y, at, stride);
            }
        }
        else
        {
            PredictBlock(y, stride, x0, y0, 16, yMode, mbX, mbY);
            for (var i = 0; i < 16; i++)
            {
                AddInverseDct(coefficients.AsSpan(i * 16, 16), y, ((y0 + ((i >> 2) * 4)) * stride) + x0 + ((i & 3) * 4), stride);
            }
        }

        for (var plane = 0; plane < 2; plane++)
        {
            var target = plane == 0 ? u : v;
            PredictBlock(target, uvStride, mbX * 8, mbY * 8, 8, uvMode, mbX, mbY);
            for (var i = 0; i < 4; i++)
            {
                AddInverseDct(coefficients.AsSpan((16 + (plane * 4) + i) * 16, 16), target, (((mbY * 8) + ((i >> 1) * 4)) * uvStride) + (mbX * 8) + ((i & 1) * 4), uvStride);
            }
        }
    }

    /// <summary>16×16 luma or 8×8 chroma prediction, with 127 above the frame and 129 left of it.</summary>
    private static void PredictBlock(byte[] plane, int stride, int x0, int y0, int size, int mode, int mbX, int mbY)
    {
        int Above(int i) => mbY > 0 ? plane[((y0 - 1) * stride) + x0 + i] : 127;
        int Left(int i) => mbX > 0 ? plane[((y0 + i) * stride) + x0 - 1] : 129;
        var corner = mbY == 0 ? 127 : mbX == 0 ? 129 : plane[((y0 - 1) * stride) + x0 - 1];
        for (var r = 0; r < size; r++)
        {
            for (var c = 0; c < size; c++)
            {
                int value;
                switch (mode)
                {
                    case VPred:
                        value = Above(c);
                        break;
                    case HPred:
                        value = Left(r);
                        break;
                    case TmPred:
                        value = Left(r) + Above(c) - corner;
                        break;
                    default:
                        value = Dc(size, mbX, mbY, Above, Left);
                        break;
                }

                plane[((y0 + r) * stride) + x0 + c] = Pixel(value);
            }
        }
    }

    private static int Dc(int size, int mbX, int mbY, Func<int, int> above, Func<int, int> left)
    {
        var shift = size == 16 ? 4 : 3;
        var sum = 0;
        if (mbX > 0 && mbY > 0)
        {
            for (var i = 0; i < size; i++)
            {
                sum += above(i) + left(i);
            }

            return (sum + size) >> (shift + 1);
        }

        if (mbY > 0 || mbX > 0)
        {
            for (var i = 0; i < size; i++)
            {
                sum += mbY > 0 ? above(i) : left(i);
            }

            return (sum + (size >> 1)) >> shift;
        }

        return 128;
    }

    private static void PredictSubblock(byte[] y, int stride, int at, int mbX, int mbY, int mbWidth, int bx, int by, int mode)
    {
        // A: the row above (A[-1] the corner, A[4..7] above right); L: the column to the left.
        var above = new int[9];
        var left = new int[4];
        var row = at / stride;
        var column = at % stride;
        for (var i = 0; i < 4; i++)
        {
            left[i] = column > 0 ? y[at + (i * stride) - 1] : 129;
        }

        above[0] = row == 0 ? 127 : column == 0 ? 129 : y[at - stride - 1];
        for (var i = 0; i < 4; i++)
        {
            above[1 + i] = row == 0 ? 127 : y[at - stride + i];
        }

        // Above right: from the macroblock above right for the top row of sub-blocks, and for the right column of
        // sub-blocks the same pixels again (those below have not been decoded yet).
        for (var i = 0; i < 4; i++)
        {
            int value;
            if (mbY == 0)
            {
                value = 127;
            }
            else if (bx < 3 && by == 0)
            {
                value = y[at - stride + 4 + i];
            }
            else if (bx < 3)
            {
                value = y[at - stride + 4 + i]; // Inside the macroblock: already decoded.
            }
            else
            {
                var mbTop = (mbY * 16) - 1;
                value = mbX < mbWidth - 1 ? y[(mbTop * stride) + ((mbX + 1) * 16) + i] : y[(mbTop * stride) + (mbX * 16) + 15];
            }

            above[5 + i] = value;
        }

        // E: the edge, L[3] up to A[3] through the corner.
        int[] edge = [left[3], left[2], left[1], left[0], above[0], above[1], above[2], above[3], above[4]];
        var b = new int[16];
        static int Avg3(int a, int bb, int c) => (a + (2 * bb) + c + 2) >> 2;
        static int Avg2(int a, int bb) => (a + bb + 1) >> 1;
        int A(int i) => above[i + 1];
        int L(int i) => i < 0 ? above[0] : left[i];
        int E(int i) => edge[i];
        void Set(int r, int c, int value) => b[(r * 4) + c] = value;
        switch (mode)
        {
            case BDc:
                var sum = 4;
                for (var i = 0; i < 4; i++)
                {
                    sum += A(i) + L(i);
                }

                Array.Fill(b, sum >> 3);
                break;
            case BTm:
                for (var r = 0; r < 4; r++)
                {
                    for (var c = 0; c < 4; c++)
                    {
                        Set(r, c, Pixel(L(r) + A(c) - A(-1)));
                    }
                }

                break;
            case BVe:
                for (var c = 0; c < 4; c++)
                {
                    var value = Avg3(A(c - 1), A(c), A(c + 1));
                    for (var r = 0; r < 4; r++)
                    {
                        Set(r, c, value);
                    }
                }

                break;
            case BHe:
                for (var r = 0; r < 4; r++)
                {
                    var value = r < 3 ? Avg3(L(r - 1), L(r), L(r + 1)) : Avg3(L(2), L(3), L(3));
                    for (var c = 0; c < 4; c++)
                    {
                        Set(r, c, value);
                    }
                }

                break;
            case BLd:
                for (var r = 0; r < 4; r++)
                {
                    for (var c = 0; c < 4; c++)
                    {
                        var i = r + c;
                        Set(r, c, i < 6 ? Avg3(A(i), A(i + 1), A(i + 2)) : Avg3(A(6), A(7), A(7)));
                    }
                }

                break;
            case BRd:
                for (var r = 0; r < 4; r++)
                {
                    for (var c = 0; c < 4; c++)
                    {
                        var i = 4 - r + c;
                        Set(r, c, Avg3(E(i - 1), E(i), E(i + 1)));
                    }
                }

                break;
            case BVr:
                Set(3, 0, Avg3(E(1), E(2), E(3)));
                Set(2, 0, Avg3(E(2), E(3), E(4)));
                Set(3, 1, Avg3(E(3), E(4), E(5))); Set(1, 0, b[(3 * 4) + 1]);
                Set(2, 1, Avg2(E(4), E(5))); Set(0, 0, b[(2 * 4) + 1]);
                Set(3, 2, Avg3(E(4), E(5), E(6))); Set(1, 1, b[(3 * 4) + 2]);
                Set(2, 2, Avg2(E(5), E(6))); Set(0, 1, b[(2 * 4) + 2]);
                Set(3, 3, Avg3(E(5), E(6), E(7))); Set(1, 2, b[(3 * 4) + 3]);
                Set(2, 3, Avg2(E(6), E(7))); Set(0, 2, b[(2 * 4) + 3]);
                Set(1, 3, Avg3(E(6), E(7), E(8)));
                Set(0, 3, Avg2(E(7), E(8)));
                break;
            case BVl:
                Set(0, 0, Avg2(A(0), A(1)));
                Set(1, 0, Avg3(A(0), A(1), A(2)));
                Set(2, 0, Avg2(A(1), A(2))); Set(0, 1, b[2 * 4]);
                Set(1, 1, Avg3(A(1), A(2), A(3))); Set(3, 0, b[(1 * 4) + 1]);
                Set(2, 1, Avg2(A(2), A(3))); Set(0, 2, b[(2 * 4) + 1]);
                Set(3, 1, Avg3(A(2), A(3), A(4))); Set(1, 2, b[(3 * 4) + 1]);
                Set(2, 2, Avg2(A(3), A(4))); Set(0, 3, b[(2 * 4) + 2]);
                Set(3, 2, Avg3(A(3), A(4), A(5))); Set(1, 3, b[(3 * 4) + 2]);
                Set(2, 3, Avg3(A(4), A(5), A(6)));
                Set(3, 3, Avg3(A(5), A(6), A(7)));
                break;
            case BHd:
                Set(3, 0, Avg2(E(0), E(1)));
                Set(3, 1, Avg3(E(0), E(1), E(2)));
                Set(2, 0, Avg2(E(1), E(2))); Set(3, 2, b[2 * 4]);
                Set(2, 1, Avg3(E(1), E(2), E(3))); Set(3, 3, b[(2 * 4) + 1]);
                Set(2, 2, Avg2(E(2), E(3))); Set(1, 0, b[(2 * 4) + 2]);
                Set(2, 3, Avg3(E(2), E(3), E(4))); Set(1, 1, b[(2 * 4) + 3]);
                Set(1, 2, Avg2(E(3), E(4))); Set(0, 0, b[(1 * 4) + 2]);
                Set(1, 3, Avg3(E(3), E(4), E(5))); Set(0, 1, b[(1 * 4) + 3]);
                Set(0, 2, Avg3(E(4), E(5), E(6)));
                Set(0, 3, Avg3(E(5), E(6), E(7)));
                break;
            default: // BHu
                Set(0, 0, Avg2(L(0), L(1)));
                Set(0, 1, Avg3(L(0), L(1), L(2)));
                Set(0, 2, Avg2(L(1), L(2))); Set(1, 0, b[2]);
                Set(0, 3, Avg3(L(1), L(2), L(3))); Set(1, 1, b[3]);
                Set(1, 2, Avg2(L(2), L(3))); Set(2, 0, b[(1 * 4) + 2]);
                Set(1, 3, Avg3(L(2), L(3), L(3))); Set(2, 1, b[(1 * 4) + 3]);
                Set(2, 2, L(3)); Set(2, 3, L(3)); Set(3, 0, L(3)); Set(3, 1, L(3)); Set(3, 2, L(3)); Set(3, 3, L(3));
                break;
        }

        for (var r = 0; r < 4; r++)
        {
            for (var c = 0; c < 4; c++)
            {
                y[at + (r * stride) + c] = (byte)b[(r * 4) + c];
            }
        }
    }

    private static void LoopFilter(Header header, byte[] y, byte[] u, byte[] v, int stride, int uvStride, int mbWidth, int mbHeight,
        (int Level, bool Inner, bool BPred)[] info)
    {
        for (var mbY = 0; mbY < mbHeight; mbY++)
        {
            for (var mbX = 0; mbX < mbWidth; mbX++)
            {
                var (level, inner, _) = info[(mbY * mbWidth) + mbX];
                if (level == 0)
                {
                    continue;
                }

                var interior = level;
                if (header.Sharpness > 0)
                {
                    interior >>= header.Sharpness > 4 ? 2 : 1;
                    interior = Math.Min(interior, 9 - header.Sharpness);
                }

                interior = Math.Max(1, interior);
                var hev = level >= 40 ? 2 : level >= 15 ? 1 : 0;
                var mbEdge = ((level + 2) * 2) + interior;
                var subEdge = (level * 2) + interior;
                var yAt = (mbY * 16 * stride) + (mbX * 16);
                var uvAt = (mbY * 8 * uvStride) + (mbX * 8);
                if (header.SimpleFilter)
                {
                    if (mbX > 0)
                    {
                        SimpleEdge(y, yAt, 1, stride, 16, mbEdge);
                    }

                    if (inner)
                    {
                        for (var i = 4; i < 16; i += 4)
                        {
                            SimpleEdge(y, yAt + i, 1, stride, 16, subEdge);
                        }
                    }

                    if (mbY > 0)
                    {
                        SimpleEdge(y, yAt, stride, 1, 16, mbEdge);
                    }

                    if (inner)
                    {
                        for (var i = 4; i < 16; i += 4)
                        {
                            SimpleEdge(y, yAt + (i * stride), stride, 1, 16, subEdge);
                        }
                    }

                    continue;
                }

                if (mbX > 0)
                {
                    NormalEdge(y, yAt, 1, stride, 16, mbEdge, interior, hev, macroblock: true);
                    NormalEdge(u, uvAt, 1, uvStride, 8, mbEdge, interior, hev, macroblock: true);
                    NormalEdge(v, uvAt, 1, uvStride, 8, mbEdge, interior, hev, macroblock: true);
                }

                if (inner)
                {
                    for (var i = 4; i < 16; i += 4)
                    {
                        NormalEdge(y, yAt + i, 1, stride, 16, subEdge, interior, hev, macroblock: false);
                    }

                    NormalEdge(u, uvAt + 4, 1, uvStride, 8, subEdge, interior, hev, macroblock: false);
                    NormalEdge(v, uvAt + 4, 1, uvStride, 8, subEdge, interior, hev, macroblock: false);
                }

                if (mbY > 0)
                {
                    NormalEdge(y, yAt, stride, 1, 16, mbEdge, interior, hev, macroblock: true);
                    NormalEdge(u, uvAt, uvStride, 1, 8, mbEdge, interior, hev, macroblock: true);
                    NormalEdge(v, uvAt, uvStride, 1, 8, mbEdge, interior, hev, macroblock: true);
                }

                if (inner)
                {
                    for (var i = 4; i < 16; i += 4)
                    {
                        NormalEdge(y, yAt + (i * stride), stride, 1, 16, subEdge, interior, hev, macroblock: false);
                    }

                    NormalEdge(u, uvAt + (4 * uvStride), uvStride, 1, 8, subEdge, interior, hev, macroblock: false);
                    NormalEdge(v, uvAt + (4 * uvStride), uvStride, 1, 8, subEdge, interior, hev, macroblock: false);
                }
            }
        }
    }

    private static int S(int value) => Math.Clamp(value, -128, 127);

    /// <summary>
    /// Filters the edge before <paramref name="at"/>: <paramref name="across"/> steps over it (1 for a vertical edge),
    /// <paramref name="along"/> steps along it, <paramref name="length"/> pixels long.
    /// </summary>
    private static void SimpleEdge(byte[] p, int at, int across, int along, int length, int limit)
    {
        for (var i = 0; i < length; i++)
        {
            var o = at + (i * along);
            int p1 = p[o - (2 * across)], p0 = p[o - across], q0 = p[o], q1 = p[o + across];
            if ((Math.Abs(p0 - q0) * 2) + (Math.Abs(p1 - q1) >> 1) <= limit)
            {
                CommonAdjust(p, o, across, outer: true);
            }
        }
    }

    private static int CommonAdjust(byte[] p, int o, int across, bool outer)
    {
        int p1 = p[o - (2 * across)] - 128, p0 = p[o - across] - 128, q0 = p[o] - 128, q1 = p[o + across] - 128;
        var a = S((outer ? S(p1 - q1) : 0) + (3 * (q0 - p0)));
        var b = S(a + 3) >> 3;
        a = S(a + 4) >> 3;
        p[o] = (byte)(S(q0 - a) + 128);
        p[o - across] = (byte)(S(p0 + b) + 128);
        return a;
    }

    private static void NormalEdge(byte[] p, int at, int across, int along, int length, int edge, int interior, int hev, bool macroblock)
    {
        for (var i = 0; i < length; i++)
        {
            var o = at + (i * along);
            int p3 = p[o - (4 * across)], p2 = p[o - (3 * across)], p1 = p[o - (2 * across)], p0 = p[o - across];
            int q0 = p[o], q1 = p[o + across], q2 = p[o + (2 * across)], q3 = p[o + (3 * across)];
            if ((Math.Abs(p0 - q0) * 2) + (Math.Abs(p1 - q1) >> 1) > edge
                || Math.Abs(p3 - p2) > interior || Math.Abs(p2 - p1) > interior || Math.Abs(p1 - p0) > interior
                || Math.Abs(q3 - q2) > interior || Math.Abs(q2 - q1) > interior || Math.Abs(q1 - q0) > interior)
            {
                continue;
            }

            var highVariance = Math.Abs(p1 - p0) > hev || Math.Abs(q1 - q0) > hev;
            if (macroblock)
            {
                if (highVariance)
                {
                    CommonAdjust(p, o, across, outer: true);
                    continue;
                }

                int sp2 = p2 - 128, sp1 = p1 - 128, sp0 = p0 - 128, sq0 = q0 - 128, sq1 = q1 - 128, sq2 = q2 - 128;
                var w = S(S(sp1 - sq1) + (3 * (sq0 - sp0)));
                var a = S(((27 * w) + 63) >> 7);
                p[o] = (byte)(S(sq0 - a) + 128);
                p[o - across] = (byte)(S(sp0 + a) + 128);
                a = S(((18 * w) + 63) >> 7);
                p[o + across] = (byte)(S(sq1 - a) + 128);
                p[o - (2 * across)] = (byte)(S(sp1 + a) + 128);
                a = S(((9 * w) + 63) >> 7);
                p[o + (2 * across)] = (byte)(S(sq2 - a) + 128);
                p[o - (3 * across)] = (byte)(S(sp2 + a) + 128);
            }
            else
            {
                var a = (CommonAdjust(p, o, across, outer: highVariance) + 1) >> 1;
                if (!highVariance)
                {
                    p[o + across] = (byte)(S(q1 - 128 - a) + 128);
                    p[o - (2 * across)] = (byte)(S(p1 - 128 + a) + 128);
                }
            }
        }
    }

    private static byte[] ToRgb(byte[] y, byte[] u, byte[] v, int stride, int uvStride, int width, int height)
    {
        var rgb = new byte[width * height * 3];
        var chromaWidth = (width + 1) / 2;
        var chromaHeight = (height + 1) / 2;
        for (var row = 0; row < height; row++)
        {
            var sy = Math.Clamp(((row + 0.5f) / 2) - 0.5f, 0, chromaHeight - 1);
            int y0 = (int)sy, y1 = Math.Min(y0 + 1, chromaHeight - 1);
            var fy = sy - y0;
            for (var col = 0; col < width; col++)
            {
                var sx = Math.Clamp(((col + 0.5f) / 2) - 0.5f, 0, chromaWidth - 1);
                int x0 = (int)sx, x1 = Math.Min(x0 + 1, chromaWidth - 1);
                var fx = sx - x0;
                float Sample(byte[] plane) =>
                    (((plane[(y0 * uvStride) + x0] * (1 - fx)) + (plane[(y0 * uvStride) + x1] * fx)) * (1 - fy))
                    + (((plane[(y1 * uvStride) + x0] * (1 - fx)) + (plane[(y1 * uvStride) + x1] * fx)) * fy);
                var luma = 1.164f * (y[(row * stride) + col] - 16);
                var cb = Sample(u) - 128;
                var cr = Sample(v) - 128;
                var at = ((row * width) + col) * 3;
                rgb[at] = Pixel((int)MathF.Round(luma + (1.596f * cr)));
                rgb[at + 1] = Pixel((int)MathF.Round(luma - (0.813f * cr) - (0.391f * cb)));
                rgb[at + 2] = Pixel((int)MathF.Round(luma + (2.018f * cb)));
            }
        }

        return rgb;
    }

    /// <summary>The boolean entropy decoder (RFC 6386, 7).</summary>
    private struct BoolDecoder(byte[] data, int start, int length)
    {
        private readonly byte[] _data = data;
        private readonly int _end = start + length;
        private int _pos = start + 2;
        private uint _value = (uint)(((start < data.Length ? data[start] : 0) << 8) | (start + 1 < data.Length && length > 1 ? data[start + 1] : 0));
        private uint _range = 255;
        private int _bitCount;

        public bool Bool(int probability)
        {
            var split = 1 + (uint)(((_range - 1) * probability) >> 8);
            var bigSplit = split << 8;
            bool bit;
            if (_value >= bigSplit)
            {
                bit = true;
                _range -= split;
                _value -= bigSplit;
            }
            else
            {
                bit = false;
                _range = split;
            }

            while (_range < 128)
            {
                _value <<= 1;
                _range <<= 1;
                if (++_bitCount == 8)
                {
                    _bitCount = 0;
                    _value |= _pos < _end ? _data[_pos] : 0u;
                    _pos++;
                }
            }

            return bit;
        }

        public int Literal(int bits)
        {
            var value = 0;
            for (var i = 0; i < bits; i++)
            {
                value = (value << 1) | (Bool(128) ? 1 : 0);
            }

            return value;
        }

        public int Signed(int bits)
        {
            var value = Literal(bits);
            return Bool(128) ? -value : value;
        }
    }
}
