// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Thor.Pdf.Geometry;
using Thor.Pdf.Tests.TestSupport;

namespace Thor.Pdf.Tests.Geometry;

public sealed class PdfGeometryTests
{
    private static readonly double Cos30 = Math.Cos(Math.PI / 6);

    /// <summary>A 10 x 4 box turned by 30 degrees around (100, 200).</summary>
    private static readonly PdfQuad Rotated = new(
        new PdfPoint(100, 200),
        new PdfPoint(100 + (10 * Cos30), 205),
        new PdfPoint(100 + (10 * Cos30) - 2, 205 + (4 * Cos30)),
        new PdfPoint(98, 200 + (4 * Cos30)));

    public static TheoryData<PdfQuad> Quads => new()
    {
        Rotated,
        new PdfQuad(new PdfPoint(5, -1), new PdfPoint(-3, 2), new PdfPoint(-7, -9), new PdfPoint(4, 8)),
        new PdfQuad(new PdfPoint(0.0, -0.0), new PdfPoint(-0.0, 0.0), new PdfPoint(0.0, 0.0), new PdfPoint(-0.0, -0.0)),
        new PdfQuad(new PdfPoint(double.PositiveInfinity, 1), new PdfPoint(double.PositiveInfinity, 2), new PdfPoint(double.PositiveInfinity, 3), new PdfPoint(double.PositiveInfinity, 4)),
        new PdfQuad(new PdfPoint(double.NegativeInfinity, 1), new PdfPoint(2, double.NegativeInfinity), new PdfPoint(3, 3), new PdfPoint(4, 4)),
        new PdfQuad(new PdfPoint(double.NaN, 1), new PdfPoint(2, 2), new PdfPoint(3, double.NaN), new PdfPoint(4, 4)),
        new PdfQuad(new PdfPoint(double.MaxValue, double.MinValue), new PdfPoint(1, 1), new PdfPoint(1, 1), new PdfPoint(1, 1)),
    };

    [Fact]
    public void BoundingBox_OfARotatedQuad_EnclosesItsFourCorners()
    {
        var box = Rotated.BoundingBox;
        Assert.Equal(98, box.Left, 12);
        Assert.Equal(200, box.Bottom, 12);
        Assert.Equal(100 + (10 * Cos30), box.Right, 12);
        Assert.Equal(205 + (4 * Cos30), box.Top, 12);
    }

    /// <summary>The box must keep every bit FromPoints gives, including signed zeros, infinities and NaN.</summary>
    [Theory]
    [MemberData(nameof(Quads))]
    public void BoundingBox_IsExactlyTheRectangleOfItsCorners(PdfQuad quad)
    {
        var expected = PdfRectangle.FromPoints(new List<PdfPoint> { quad.BottomLeft, quad.BottomRight, quad.TopRight, quad.TopLeft });
        var actual = quad.BoundingBox;
        Assert.Equal(Bits(expected), Bits(actual));
    }

    [OptimizedBuildFact]
    public void BoundingBox_DoesNotAllocate()
    {
        var quad = Rotated;
        _ = quad.BoundingBox;
        var before = GC.GetAllocatedBytesForCurrentThread();
        var sum = 0.0;
        for (var i = 0; i < 1000; i++)
        {
            sum += quad.BoundingBox.Width;
        }

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        Assert.True(sum > 0);
    }

    private static long[] Bits(PdfRectangle box) =>
        [BitConverter.DoubleToInt64Bits(box.Left), BitConverter.DoubleToInt64Bits(box.Bottom), BitConverter.DoubleToInt64Bits(box.Right), BitConverter.DoubleToInt64Bits(box.Top)];
}
