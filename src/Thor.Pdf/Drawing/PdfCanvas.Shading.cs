// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Thor.Pdf.Model;

namespace Thor.Pdf.Drawing;

/// <summary>A colour of a gradient and where it sits along it, from 0 (its start) to 1 (its end).</summary>
/// <param name="Offset">Where the colour sits, from 0 to 1.</param>
/// <param name="Color">The colour there.</param>
public readonly record struct PdfGradientStop(double Offset, PdfColor Color);

public sealed partial class PdfCanvas
{
    /// <summary>
    /// Paints a linear gradient over the whole current clip (an axial shading, ISO 32000-1, 8.7.4.5.3, <c>sh</c>): the
    /// colours change along the line from (<paramref name="x1"/>, <paramref name="y1"/>) to (<paramref name="x2"/>,
    /// <paramref name="y2"/>) and go on unchanged beyond its ends. To fill a shape, clip to it first, inside a saved
    /// state: <c>SaveState().Rectangle(…).Clip().PaintLinearGradient(…).RestoreState()</c>. For a gradient that fades
    /// out, paint it through <see cref="SetSoftMask"/>.
    /// </summary>
    /// <param name="x1">Horizontal coordinate of the start.</param>
    /// <param name="y1">Vertical coordinate of the start.</param>
    /// <param name="x2">Horizontal coordinate of the end.</param>
    /// <param name="y2">Vertical coordinate of the end.</param>
    /// <param name="stops">The colours, at least two, by offset from 0 to 1 never going back, all in one colour space; the first and last colours reach the ends.</param>
    /// <returns>This canvas.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stops"/> is null.</exception>
    /// <exception cref="ArgumentException">There are fewer than two stops, they mix colour spaces, or they are CMYK in a PDF/A document.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A coordinate is not finite, or an offset is outside 0 to 1 or below the one before.</exception>
    /// <exception cref="InvalidOperationException">A path is under way.</exception>
    /// <exception cref="ObjectDisposedException">The canvas was disposed.</exception>
    public PdfCanvas PaintLinearGradient(double x1, double y1, double x2, double y2, IReadOnlyList<PdfGradientStop> stops) =>
        PaintGradient(2, [Finite(x1), Finite(y1), Finite(x2), Finite(y2)], stops);

    /// <summary>
    /// Paints a radial gradient over the whole current clip (a radial shading, ISO 32000-1, 8.7.4.5.4, <c>sh</c>): the
    /// colours change from the start circle, centred on (<paramref name="x1"/>, <paramref name="y1"/>) with radius
    /// <paramref name="r1"/>, to the end circle, centred on (<paramref name="x2"/>, <paramref name="y2"/>) with radius
    /// <paramref name="r2"/>, and go on unchanged beyond them. Equal centres and a start radius of 0 make the usual
    /// gradient from a point outwards. Clip first, as for <see cref="PaintLinearGradient"/>.
    /// </summary>
    /// <param name="x1">Horizontal coordinate of the start circle's centre.</param>
    /// <param name="y1">Vertical coordinate of the start circle's centre.</param>
    /// <param name="r1">Radius of the start circle, 0 or more.</param>
    /// <param name="x2">Horizontal coordinate of the end circle's centre.</param>
    /// <param name="y2">Vertical coordinate of the end circle's centre.</param>
    /// <param name="r2">Radius of the end circle, 0 or more.</param>
    /// <param name="stops">The colours, as for <see cref="PaintLinearGradient"/>.</param>
    /// <returns>This canvas.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stops"/> is null.</exception>
    /// <exception cref="ArgumentException">There are fewer than two stops, they mix colour spaces, or they are CMYK in a PDF/A document.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// A coordinate is not finite, a radius is negative, or an offset is outside 0 to 1 or below the one before.
    /// </exception>
    /// <exception cref="InvalidOperationException">A path is under way.</exception>
    /// <exception cref="ObjectDisposedException">The canvas was disposed.</exception>
    public PdfCanvas PaintRadialGradient(double x1, double y1, double r1, double x2, double y2, double r2, IReadOnlyList<PdfGradientStop> stops) =>
        PaintGradient(3, [Finite(x1), Finite(y1), NonNegative(r1), Finite(x2), Finite(y2), NonNegative(r2)], stops);

    private PdfCanvas PaintGradient(int type, double[] coords, IReadOnlyList<PdfGradientStop> stops)
    {
        ArgumentNullException.ThrowIfNull(stops);
        RequireNoPath();
        if (stops.Count < 2)
        {
            throw new ArgumentException("A gradient needs at least two stops.", nameof(stops));
        }

        var space = stops[0].Color.Space;
        var list = new List<(double Offset, double[] Values)>(stops.Count + 2);
        foreach (var stop in stops)
        {
            if (stop.Color.Space != space)
            {
                throw new ArgumentException("The stops of a gradient must all be in one colour space.", nameof(stops));
            }

            if (stop.Offset is not (>= 0 and <= 1) || (list.Count > 0 && stop.Offset < list[^1].Offset))
            {
                throw new ArgumentOutOfRangeException(nameof(stops), stop.Offset, "An offset must be from 0 to 1, and not below the one before.");
            }

            list.Add((stop.Offset, [.. stop.Color.Components]));
        }

        _document.RequireAllowed(space == PdfColorSpace.Cmyk, "a CMYK colour cannot be drawn under its sRGB output intent", nameof(stops));
        if (list[0].Offset > 0)
        {
            list.Insert(0, (0, list[0].Values));
        }

        if (list[^1].Offset < 1)
        {
            list.Add((1, list[^1].Values));
        }

        var shading = new PdfDictionary
        {
            ["ShadingType"] = new PdfNumber(type),
            ["ColorSpace"] = new PdfName(space switch { PdfColorSpace.Gray => "DeviceGray", PdfColorSpace.Rgb => "DeviceRGB", _ => "DeviceCMYK" }),
            ["Coords"] = new PdfArray(coords.Select(value => new PdfNumber(value))),
            ["Function"] = GradientFunction(list),
            ["Extend"] = new PdfArray([PdfBoolean.True, PdfBoolean.True]),
        };
        return PaintShading(shading);
    }

    /// <summary>
    /// The colour of a gradient from 0 to 1, its stops from offset 0 to 1: one exponential function from each stop to the
    /// next, stitched at their offsets; two stops at the same offset make a sharp edge there, with no function between them.
    /// </summary>
    internal static PdfDictionary GradientFunction(List<(double Offset, double[] Values)> stops)
    {
        var parts = new List<PdfDictionary>();
        var bounds = new List<double>();
        for (var i = 0; i + 1 < stops.Count; i++)
        {
            if (stops[i + 1].Offset > stops[i].Offset)
            {
                if (parts.Count > 0)
                {
                    bounds.Add(stops[i].Offset);
                }

                parts.Add(new PdfDictionary
                {
                    ["FunctionType"] = new PdfNumber(2),
                    ["Domain"] = Rounded([0, 1]),
                    ["C0"] = Rounded(stops[i].Values),
                    ["C1"] = Rounded(stops[i + 1].Values),
                    ["N"] = new PdfNumber(1),
                });
            }
        }

        if (parts.Count == 1)
        {
            return parts[0];
        }

        return new PdfDictionary
        {
            ["FunctionType"] = new PdfNumber(3),
            ["Domain"] = Rounded([0, 1]),
            ["Functions"] = new PdfArray(parts),
            ["Bounds"] = Rounded([.. bounds]),
            ["Encode"] = Rounded([.. parts.SelectMany(_ => new double[] { 0, 1 })]),
        };
    }

    private static PdfArray Rounded(double[] values) =>
        new(values.Select(value => new PdfNumber(Math.Round(value, 6, MidpointRounding.AwayFromZero))));
}
