// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

namespace Thor.Pdf.Geometry;

/// <summary>A point in PDF user space, in points (1/72 inch), with the origin at the bottom-left of the page.</summary>
/// <param name="X">Horizontal coordinate, growing to the right.</param>
/// <param name="Y">Vertical coordinate, growing upwards.</param>
public readonly record struct PdfPoint(double X, double Y);

/// <summary>An axis-aligned rectangle in PDF user space.</summary>
/// <param name="Left">Smallest X coordinate.</param>
/// <param name="Bottom">Smallest Y coordinate.</param>
/// <param name="Right">Largest X coordinate.</param>
/// <param name="Top">Largest Y coordinate.</param>
public readonly record struct PdfRectangle(double Left, double Bottom, double Right, double Top)
{
    /// <summary>Width of the rectangle, in points.</summary>
    public double Width => Right - Left;

    /// <summary>Height of the rectangle, in points.</summary>
    public double Height => Top - Bottom;

    /// <summary>Builds the rectangle that encloses all the given points.</summary>
    /// <param name="points">At least one point.</param>
    /// <returns>The bounding rectangle.</returns>
    /// <exception cref="ArgumentException"><paramref name="points"/> is empty.</exception>
    public static PdfRectangle FromPoints(IEnumerable<PdfPoint> points)
    {
        ArgumentNullException.ThrowIfNull(points);
        double left = double.MaxValue, bottom = double.MaxValue, right = double.MinValue, top = double.MinValue;
        var any = false;
        foreach (var point in points)
        {
            any = true;
            left = Math.Min(left, point.X);
            bottom = Math.Min(bottom, point.Y);
            right = Math.Max(right, point.X);
            top = Math.Max(top, point.Y);
        }

        return any ? new PdfRectangle(left, bottom, right, top) : throw new ArgumentException("At least one point is required.", nameof(points));
    }

    /// <summary>Returns the smallest rectangle containing this rectangle and <paramref name="other"/>.</summary>
    /// <param name="other">The rectangle to include.</param>
    /// <returns>The union of both rectangles.</returns>
    public PdfRectangle Union(PdfRectangle other) =>
        new(Math.Min(Left, other.Left), Math.Min(Bottom, other.Bottom), Math.Max(Right, other.Right), Math.Max(Top, other.Top));

    /// <summary>Tells whether the point lies inside the rectangle or on its edge.</summary>
    /// <param name="point">The point to test.</param>
    /// <returns>True when the point is inside.</returns>
    public bool Contains(PdfPoint point) => point.X >= Left && point.X <= Right && point.Y >= Bottom && point.Y <= Top;

    /// <summary>Tells whether the two rectangles overlap.</summary>
    /// <param name="other">The other rectangle.</param>
    /// <returns>True when they share at least one point.</returns>
    public bool IntersectsWith(PdfRectangle other) =>
        Left <= other.Right && other.Left <= Right && Bottom <= other.Top && other.Bottom <= Top;
}

/// <summary>The four corners of a box that may be rotated or skewed, such as rotated text.</summary>
/// <param name="BottomLeft">Corner at the start of the baseline side.</param>
/// <param name="BottomRight">Corner at the end of the baseline side.</param>
/// <param name="TopRight">Corner above <paramref name="BottomRight"/>.</param>
/// <param name="TopLeft">Corner above <paramref name="BottomLeft"/>.</param>
public readonly record struct PdfQuad(PdfPoint BottomLeft, PdfPoint BottomRight, PdfPoint TopRight, PdfPoint TopLeft)
{
    /// <summary>The axis-aligned rectangle that encloses the four corners.</summary>
    public PdfRectangle BoundingBox => new(
        Min(BottomLeft.X, BottomRight.X, TopRight.X, TopLeft.X),
        Min(BottomLeft.Y, BottomRight.Y, TopRight.Y, TopLeft.Y),
        Max(BottomLeft.X, BottomRight.X, TopRight.X, TopLeft.X),
        Max(BottomLeft.Y, BottomRight.Y, TopRight.Y, TopLeft.Y));

    // The same fold as PdfRectangle.FromPoints, seeded the same way, so that the box keeps every bit it gave before,
    // infinities included, without the array and enumerator a call to FromPoints allocates for every glyph.
    private static double Min(double a, double b, double c, double d) =>
        Math.Min(Math.Min(Math.Min(Math.Min(double.MaxValue, a), b), c), d);

    private static double Max(double a, double b, double c, double d) =>
        Math.Max(Math.Max(Math.Max(Math.Max(double.MinValue, a), b), c), d);
}

/// <summary>A 2D affine transformation in PDF row-vector form <c>[a b c d e f]</c> (ISO 32000-1, 8.3.4).</summary>
internal readonly record struct Matrix(double A, double B, double C, double D, double E, double F)
{
    public static readonly Matrix Identity = new(1, 0, 0, 1, 0, 0);

    public static Matrix Translation(double x, double y) => new(1, 0, 0, 1, x, y);

    /// <summary>Returns <c>this × other</c>: apply this transformation first, then <paramref name="other"/>.</summary>
    public Matrix Multiply(Matrix other) => new(
        (A * other.A) + (B * other.C),
        (A * other.B) + (B * other.D),
        (C * other.A) + (D * other.C),
        (C * other.B) + (D * other.D),
        (E * other.A) + (F * other.C) + other.E,
        (E * other.B) + (F * other.D) + other.F);

    public PdfPoint Transform(double x, double y) => new((A * x) + (C * y) + E, (B * x) + (D * y) + F);

    public PdfPoint TransformVector(double x, double y) => new((A * x) + (C * y), (B * x) + (D * y));

    public static Matrix? FromNumbers(double[]? values) =>
        values is { Length: 6 } ? new Matrix(values[0], values[1], values[2], values[3], values[4], values[5]) : null;
}
