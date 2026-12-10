// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

namespace Thor.Pdf.Filters;

/// <summary>
/// Decodes baseline and extended sequential JPEG (ITU-T T.81, Huffman coding, 8-bit samples) to interleaved 8-bit
/// samples, as the <c>DCTDecode</c> filter gives them (ISO 32000-1, 7.4.8): YCbCr turned to RGB and YCCK to CMYK when
/// the colour transform applies. Used to cut images under a redaction; progressive and arithmetic-coded JPEG are not
/// read (null), and such images go whole.
/// </summary>
internal static class JpegDecoder
{
    private static readonly int[] ZigZag =
    [
        0, 1, 8, 16, 9, 2, 3, 10, 17, 24, 32, 25, 18, 11, 4, 5, 12, 19, 26, 33, 40, 48, 41, 34, 27, 20, 13, 6, 7, 14, 21, 28,
        35, 42, 49, 56, 57, 50, 43, 36, 29, 22, 15, 23, 30, 37, 44, 51, 58, 59, 52, 45, 38, 31, 39, 46, 53, 60, 61, 54, 47, 55, 62, 63,
    ];

    private static readonly float[] Cosines = MakeCosines();

    private sealed class Component
    {
        public int Id;
        public int H;
        public int V;
        public int Table;
        public int DcTable;
        public int AcTable;
        public int Predictor;
        public int BlocksPerLine;
        public int BlocksPerColumn;
        public byte[] Plane = [];
        public int PlaneWidth;
    }

    private sealed class Huffman
    {
        public readonly int[] MaxCode = new int[18];
        public readonly int[] ValueOffset = new int[18];
        public byte[] Values = [];
    }

    /// <summary>
    /// The samples of <paramref name="data"/>: rows of width × components bytes, top first; null when the JPEG is not
    /// baseline or extended sequential Huffman with 8-bit samples, or is broken.
    /// </summary>
    /// <param name="data">The JPEG data.</param>
    /// <param name="colorTransform">The <c>/ColorTransform</c> of the filter's parameters, or null to follow the Adobe marker or the default.</param>
    /// <param name="maxBytes">The most bytes the samples may take.</param>
    public static (byte[] Samples, int Width, int Height, int Components)? Decode(ReadOnlySpan<byte> data, int? colorTransform, long maxBytes)
    {
        try
        {
            return DecodeCore(data, colorTransform, maxBytes);
        }
        catch (Exception ex) when (ex is IndexOutOfRangeException or ArgumentOutOfRangeException or InvalidDataException)
        {
            return null;
        }
    }

    private static (byte[], int, int, int)? DecodeCore(ReadOnlySpan<byte> data, int? colorTransform, long maxBytes)
    {
        var quant = new int[4][];
        var dc = new Huffman?[4];
        var ac = new Huffman?[4];
        Component[] components = [];
        int width = 0, height = 0, restart = 0, adobe = -1;
        var frame = false;
        var pos = 2;
        if (data.Length < 4 || data[0] != 0xFF || data[1] != 0xD8)
        {
            return null;
        }

        while (pos + 4 <= data.Length)
        {
            if (data[pos] != 0xFF)
            {
                pos++;
                continue;
            }

            var marker = data[pos + 1];
            if (marker is 0xFF or 0x00 or 0x01 || marker is >= 0xD0 and <= 0xD7)
            {
                pos += marker == 0xFF ? 1 : 2;
                continue;
            }

            if (marker == 0xD9)
            {
                break;
            }

            var length = (data[pos + 2] << 8) | data[pos + 3];
            var segment = data.Slice(pos + 4, length - 2);
            switch (marker)
            {
                case 0xDB: // DQT
                    for (var i = 0; i < segment.Length;)
                    {
                        var wide = segment[i] >> 4;
                        var id = segment[i] & 3;
                        i++;
                        var table = new int[64];
                        for (var k = 0; k < 64; k++)
                        {
                            table[k] = wide == 0 ? segment[i++] : (segment[i++] << 8) | segment[i++];
                        }

                        quant[id] = table;
                    }

                    break;
                case 0xC4: // DHT
                    for (var i = 0; i < segment.Length;)
                    {
                        var kind = segment[i] >> 4;
                        var id = segment[i] & 3;
                        var counts = segment.Slice(i + 1, 16);
                        var total = 0;
                        foreach (var c in counts)
                        {
                            total += c;
                        }

                        var table = BuildHuffman(counts, segment.Slice(i + 17, total).ToArray());
                        (kind == 0 ? dc : ac)[id] = table;
                        i += 17 + total;
                    }

                    break;
                case 0xDD: // DRI
                    restart = (segment[0] << 8) | segment[1];
                    break;
                case 0xEE when segment.Length >= 12 && segment[..5].SequenceEqual("Adobe"u8):
                    adobe = segment[11];
                    break;
                case 0xC0 or 0xC1: // Baseline, extended sequential
                    if (segment[0] != 8)
                    {
                        return null;
                    }

                    height = (segment[1] << 8) | segment[2];
                    width = (segment[3] << 8) | segment[4];
                    components = new Component[segment[5]];
                    for (var c = 0; c < components.Length; c++)
                    {
                        var s = segment.Slice(6 + (3 * c), 3);
                        components[c] = new Component { Id = s[0], H = Math.Max(1, s[1] >> 4), V = Math.Max(1, s[1] & 15), Table = s[2] & 3 };
                    }

                    if (width <= 0 || height <= 0 || components.Length is not (1 or 3 or 4) || (long)width * height * components.Length > maxBytes)
                    {
                        return null;
                    }

                    frame = true;
                    break;
                case >= 0xC2 and <= 0xCF when marker is not (0xC4 or 0xC8 or 0xCC):
                    return null; // Progressive, lossless, hierarchical or arithmetic coding.
                case 0xDA: // SOS
                    if (!frame)
                    {
                        return null;
                    }

                    var scan = new Component[segment[0]];
                    for (var i = 0; i < scan.Length; i++)
                    {
                        var id = segment[1 + (2 * i)];
                        var tables = segment[2 + (2 * i)];
                        scan[i] = Array.Find(components, c => c.Id == id) ?? throw new InvalidDataException();
                        scan[i].DcTable = tables >> 4;
                        scan[i].AcTable = tables & 15;
                    }

                    pos = DecodeScan(data, pos + 2 + length, components, scan, width, height, restart, quant, dc, ac);
                    continue;
            }

            pos += 2 + length;
        }

        if (!frame || components.Any(c => c.Plane.Length == 0))
        {
            return null;
        }

        var transform = colorTransform ?? (adobe >= 0 ? adobe : components.Length == 3 ? 1 : 0);
        return (Assemble(components, width, height, transform), width, height, components.Length);
    }

    private static Huffman BuildHuffman(ReadOnlySpan<byte> counts, byte[] values)
    {
        var table = new Huffman { Values = values };
        int code = 0, k = 0;
        for (var length = 1; length <= 16; length++)
        {
            table.ValueOffset[length] = k - code;
            code += counts[length - 1];
            k += counts[length - 1];
            table.MaxCode[length] = counts[length - 1] == 0 ? -1 : code - 1;
            code <<= 1;
        }

        table.MaxCode[17] = int.MaxValue;
        return table;
    }

    /// <summary>Reads the entropy-coded data of a scan into the components' planes; returns where the data ends.</summary>
    private static int DecodeScan(ReadOnlySpan<byte> data, int pos, Component[] all, Component[] scan, int width, int height, int restart,
        int[][] quant, Huffman?[] dc, Huffman?[] ac)
    {
        var hMax = all.Max(c => c.H);
        var vMax = all.Max(c => c.V);
        var mcusX = (width + (8 * hMax) - 1) / (8 * hMax);
        var mcusY = (height + (8 * vMax) - 1) / (8 * vMax);
        foreach (var c in all)
        {
            if (c.Plane.Length == 0)
            {
                c.BlocksPerLine = mcusX * c.H;
                c.BlocksPerColumn = mcusY * c.V;
                c.PlaneWidth = c.BlocksPerLine * 8;
                c.Plane = new byte[c.PlaneWidth * c.BlocksPerColumn * 8];
            }

            c.Predictor = 0;
        }

        var bits = new BitReader(data, pos);
        var block = new float[64];
        var single = scan.Length == 1;
        var units = single
            ? ((width * scan[0].H / hMax) + 7) / 8 * (((height * scan[0].V / vMax) + 7) / 8)
            : mcusX * mcusY;
        var unitsPerLine = single ? ((width * scan[0].H / hMax) + 7) / 8 : mcusX;
        for (var unit = 0; unit < units; unit++)
        {
            if (restart > 0 && unit > 0 && unit % restart == 0)
            {
                bits.Restart();
                foreach (var c in scan)
                {
                    c.Predictor = 0;
                }
            }

            if (single)
            {
                var c = scan[0];
                DecodeBlock(ref bits, c, quant, dc, ac, block);
                Store(c, unit / unitsPerLine, unit % unitsPerLine, block);
                continue;
            }

            var (mcuY, mcuX) = (unit / mcusX, unit % mcusX);
            foreach (var c in scan)
            {
                for (var v = 0; v < c.V; v++)
                {
                    for (var h = 0; h < c.H; h++)
                    {
                        DecodeBlock(ref bits, c, quant, dc, ac, block);
                        Store(c, (mcuY * c.V) + v, (mcuX * c.H) + h, block);
                    }
                }
            }
        }

        return bits.End;
    }

    private static void DecodeBlock(ref BitReader bits, Component c, int[][] quant, Huffman?[] dc, Huffman?[] ac, float[] block)
    {
        var q = quant[c.Table] ?? throw new InvalidDataException();
        var dcTable = dc[c.DcTable & 3] ?? throw new InvalidDataException();
        var acTable = ac[c.AcTable & 3] ?? throw new InvalidDataException();
        Array.Clear(block);
        var t = bits.Decode(dcTable);
        c.Predictor += t == 0 ? 0 : Extend(bits.Receive(t), t);
        block[0] = c.Predictor * q[0];
        for (var k = 1; k < 64;)
        {
            var rs = bits.Decode(acTable);
            var (r, s) = (rs >> 4, rs & 15);
            if (s == 0)
            {
                if (r != 15)
                {
                    break;
                }

                k += 16;
                continue;
            }

            k += r;
            if (k > 63)
            {
                break;
            }

            block[ZigZag[k]] = Extend(bits.Receive(s), s) * q[k];
            k++;
        }
    }

    private static int Extend(int value, int bits) => value < (1 << (bits - 1)) ? value - (1 << bits) + 1 : value;

    /// <summary>Inverse DCT of <paramref name="block"/>, written into the component's plane at block (row, column).</summary>
    private static void Store(Component c, int blockRow, int blockColumn, float[] block)
    {
        if (blockRow >= c.BlocksPerColumn || blockColumn >= c.BlocksPerLine)
        {
            return;
        }

        Span<float> rows = stackalloc float[64];
        for (var y = 0; y < 8; y++)
        {
            for (var x = 0; x < 8; x++)
            {
                var sum = 0f;
                for (var u = 0; u < 8; u++)
                {
                    sum += Cosines[(x * 8) + u] * block[(y * 8) + u];
                }

                rows[(y * 8) + x] = sum;
            }
        }

        for (var x = 0; x < 8; x++)
        {
            for (var y = 0; y < 8; y++)
            {
                var sum = 0f;
                for (var v = 0; v < 8; v++)
                {
                    sum += Cosines[(y * 8) + v] * rows[(v * 8) + x];
                }

                var value = (int)MathF.Round((sum / 4) + 128);
                c.Plane[((((blockRow * 8) + y) * c.PlaneWidth) + (blockColumn * 8)) + x] = (byte)Math.Clamp(value, 0, 255);
            }
        }
    }

    /// <summary>cos((2x + 1)uπ / 16), times 1/√2 for u = 0, at [x * 8 + u].</summary>
    private static float[] MakeCosines()
    {
        var table = new float[64];
        for (var x = 0; x < 8; x++)
        {
            for (var u = 0; u < 8; u++)
            {
                table[(x * 8) + u] = (float)((u == 0 ? 1 / Math.Sqrt(2) : 1) * Math.Cos(((2 * x) + 1) * u * Math.PI / 16));
            }
        }

        return table;
    }

    private static byte[] Assemble(Component[] components, int width, int height, int transform)
    {
        var hMax = components.Max(c => c.H);
        var vMax = components.Max(c => c.V);
        var n = components.Length;
        var output = new byte[width * height * n];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var at = ((y * width) + x) * n;
                for (var i = 0; i < n; i++)
                {
                    var c = components[i];
                    output[at + i] = c.H == hMax && c.V == vMax ? c.Plane[(y * c.PlaneWidth) + x] : Upsampled(c, x, y, hMax, vMax, width, height);
                }

                if (transform != 0 && n >= 3)
                {
                    float luma = output[at], cb = output[at + 1] - 128f, cr = output[at + 2] - 128f;
                    var r = Clamp(luma + (1.402f * cr));
                    var g = Clamp(luma - (0.344136f * cb) - (0.714136f * cr));
                    var b = Clamp(luma + (1.772f * cb));
                    // YCCK: the colour part is the complement of CMY; K stays.
                    (output[at], output[at + 1], output[at + 2]) = n == 4 ? ((byte)(255 - r), (byte)(255 - g), (byte)(255 - b)) : (r, g, b);
                }
            }
        }

        return output;
    }

    /// <summary>A subsampled component at a full-size pixel: bilinear between its sample centres, as libjpeg's fancy upsampling does.</summary>
    private static byte Upsampled(Component c, int x, int y, int hMax, int vMax, int width, int height)
    {
        var columns = ((width * c.H) + hMax - 1) / hMax;
        var rows = ((height * c.V) + vMax - 1) / vMax;
        var sx = Math.Clamp(((x + 0.5f) * c.H / hMax) - 0.5f, 0, columns - 1);
        var sy = Math.Clamp(((y + 0.5f) * c.V / vMax) - 0.5f, 0, rows - 1);
        int x0 = (int)sx, y0 = (int)sy;
        int x1 = Math.Min(x0 + 1, columns - 1), y1 = Math.Min(y0 + 1, rows - 1);
        float fx = sx - x0, fy = sy - y0;
        float top = (c.Plane[(y0 * c.PlaneWidth) + x0] * (1 - fx)) + (c.Plane[(y0 * c.PlaneWidth) + x1] * fx);
        float bottom = (c.Plane[(y1 * c.PlaneWidth) + x0] * (1 - fx)) + (c.Plane[(y1 * c.PlaneWidth) + x1] * fx);
        return Clamp((top * (1 - fy)) + (bottom * fy));
    }

    private static byte Clamp(float value) => (byte)Math.Clamp((int)MathF.Round(value), 0, 255);

    /// <summary>Reads bits of entropy-coded data, skipping stuffed zero bytes, stopping at a marker.</summary>
    private ref struct BitReader(ReadOnlySpan<byte> data, int start)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        private int _pos = start;
        private int _buffer;
        private int _count;

        public readonly int End => _pos;

        public int Bit()
        {
            if (_count == 0)
            {
                if (_pos >= _data.Length)
                {
                    throw new InvalidDataException();
                }

                var b = _data[_pos];
                if (b == 0xFF)
                {
                    var next = _pos + 1 < _data.Length ? _data[_pos + 1] : 0xD9;
                    if (next != 0)
                    {
                        // A marker in the middle of the data: the data ran out; feed zeros as decoders do.
                        b = 0;
                    }
                    else
                    {
                        _pos += 2;
                        _buffer = 0xFF;
                        _count = 8;
                        return Bit();
                    }
                }
                else
                {
                    _pos++;
                }

                _buffer = b;
                _count = 8;
            }

            _count--;
            return (_buffer >> _count) & 1;
        }

        public int Receive(int length)
        {
            var value = 0;
            for (var i = 0; i < length; i++)
            {
                value = (value << 1) | Bit();
            }

            return value;
        }

        public int Decode(Huffman table)
        {
            var code = 0;
            for (var length = 1; length <= 16; length++)
            {
                code = (code << 1) | Bit();
                if (code <= table.MaxCode[length])
                {
                    return table.Values[table.ValueOffset[length] + code];
                }
            }

            throw new InvalidDataException();
        }

        /// <summary>After a restart interval: drops the bits left and steps over the RSTn marker.</summary>
        public void Restart()
        {
            _count = 0;
            while (_pos + 1 < _data.Length && !(_data[_pos] == 0xFF && _data[_pos + 1] is >= 0xD0 and <= 0xD7))
            {
                _pos++;
            }

            _pos += 2;
        }
    }
}
