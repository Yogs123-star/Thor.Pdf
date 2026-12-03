// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Thor.Pdf.Objects;

namespace Thor.Pdf.Filters;

/// <summary>TIFF and PNG predictors for Flate and LZW data (ISO 32000-1, 7.4.4.4).</summary>
internal static class PredictorDecoder
{
    public static byte[] Apply(byte[] data, PdfDictionary? parameters, IPdfObjectResolver resolver)
    {
        if (parameters is null)
        {
            return data;
        }

        var predictor = parameters.GetInt("Predictor", resolver, 1);
        if (predictor <= 1)
        {
            return data;
        }

        // Values come from the file: compute in 64 bits and never let a row exceed the data, which bounds allocations.
        long colors = Math.Clamp(parameters.GetInt("Colors", resolver, 1), 1, 32);
        long bitsPerComponent = Math.Clamp(parameters.GetInt("BitsPerComponent", resolver, 8), 1, 16);
        long columns = Math.Max(1, parameters.GetInt("Columns", resolver, 1));
        var bytesPerPixel = (int)Math.Max(1, ((colors * bitsPerComponent) + 7) / 8);
        var rowLength = (int)Math.Clamp(((colors * bitsPerComponent * columns) + 7) / 8, 1, Math.Max(1, data.Length));

        return predictor == 2
            ? DecodeTiff(data, rowLength, bytesPerPixel, (int)bitsPerComponent)
            : DecodePng(data, rowLength, bytesPerPixel);
    }

    private static byte[] DecodeTiff(byte[] data, int rowLength, int bytesPerPixel, int bitsPerComponent)
    {
        if (bitsPerComponent != 8)
        {
            return data;
        }

        var output = (byte[])data.Clone();
        for (var rowStart = 0; rowStart < output.Length; rowStart += rowLength)
        {
            var rowEnd = Math.Min(rowStart + rowLength, output.Length);
            for (var i = rowStart + bytesPerPixel; i < rowEnd; i++)
            {
                output[i] = (byte)(output[i] + output[i - bytesPerPixel]);
            }
        }

        return output;
    }

    private static byte[] DecodePng(byte[] data, int rowLength, int bytesPerPixel)
    {
        var output = new List<byte>(data.Length);
        var previous = new byte[rowLength];
        var current = new byte[rowLength];
        var position = 0;
        while (position < data.Length)
        {
            var filterType = data[position++];
            var count = Math.Min(rowLength, data.Length - position);
            Array.Clear(current);
            Array.Copy(data, position, current, 0, count);
            position += count;
            Unfilter(filterType, current, previous, bytesPerPixel);
            for (var i = 0; i < count; i++)
            {
                output.Add(current[i]);
            }

            (previous, current) = (current, previous);
        }

        return [.. output];
    }

    private static void Unfilter(byte filterType, byte[] row, byte[] previous, int bytesPerPixel)
    {
        for (var i = 0; i < row.Length; i++)
        {
            var left = i >= bytesPerPixel ? row[i - bytesPerPixel] : 0;
            var up = previous[i];
            var upLeft = i >= bytesPerPixel ? previous[i - bytesPerPixel] : 0;
            row[i] = filterType switch
            {
                1 => (byte)(row[i] + left),
                2 => (byte)(row[i] + up),
                3 => (byte)(row[i] + ((left + up) / 2)),
                4 => (byte)(row[i] + Paeth(left, up, upLeft)),
                _ => row[i],
            };
        }
    }

    private static int Paeth(int left, int up, int upLeft)
    {
        var estimate = left + up - upLeft;
        var distanceLeft = Math.Abs(estimate - left);
        var distanceUp = Math.Abs(estimate - up);
        var distanceUpLeft = Math.Abs(estimate - upLeft);
        if (distanceLeft <= distanceUp && distanceLeft <= distanceUpLeft)
        {
            return left;
        }

        return distanceUp <= distanceUpLeft ? up : upLeft;
    }
}
