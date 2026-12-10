// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

namespace Thor.Pdf.Drawing;

/// <summary>The device colour spaces a <see cref="PdfColor"/> is given in (ISO 32000-1, 8.6.4).</summary>
public enum PdfColorSpace
{
    /// <summary>DeviceGray: one component, 0 black to 1 white.</summary>
    Gray,

    /// <summary>DeviceRGB: red, green and blue, each from 0 to 1.</summary>
    Rgb,

    /// <summary>DeviceCMYK: cyan, magenta, yellow and black, each from 0 to 1.</summary>
    Cmyk,
}

/// <summary>A colour in a device colour space, its components from 0 to 1.</summary>
public readonly record struct PdfColor
{
    private readonly double _c0;
    private readonly double _c1;
    private readonly double _c2;
    private readonly double _c3;

    private PdfColor(PdfColorSpace space, double c0, double c1, double c2, double c3)
    {
        Space = space;
        _c0 = c0;
        _c1 = c1;
        _c2 = c2;
        _c3 = c3;
    }

    /// <summary>
    /// How transparent the colour paints, from 0 (opaque, the default) to 1: the alpha of a CSS colour, applied by the
    /// HTML converter where it paints with it. Drawing with the canvas ignores it.
    /// </summary>
    internal double Transparency { get; init; }

    internal PdfColor WithTransparency(double transparency) => this with { Transparency = transparency };

    /// <summary>The colour space; the number of <see cref="Components"/> follows from it.</summary>
    public PdfColorSpace Space { get; }

    /// <summary>The components: one for gray, three for RGB, four for CMYK.</summary>
    public IReadOnlyList<double> Components => Space switch
    {
        PdfColorSpace.Gray => [_c0],
        PdfColorSpace.Rgb => [_c0, _c1, _c2],
        _ => [_c0, _c1, _c2, _c3],
    };

    /// <summary>A gray level.</summary>
    /// <param name="gray">From 0, black, to 1, white.</param>
    /// <returns>The colour.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The level is outside 0 to 1.</exception>
    public static PdfColor Gray(double gray) => new(PdfColorSpace.Gray, Check(gray), 0, 0, 0);

    /// <summary>An RGB colour.</summary>
    /// <param name="red">Red, from 0 to 1.</param>
    /// <param name="green">Green, from 0 to 1.</param>
    /// <param name="blue">Blue, from 0 to 1.</param>
    /// <returns>The colour.</returns>
    /// <exception cref="ArgumentOutOfRangeException">A component is outside 0 to 1.</exception>
    public static PdfColor Rgb(double red, double green, double blue) =>
        new(PdfColorSpace.Rgb, Check(red), Check(green), Check(blue), 0);

    /// <summary>A CMYK colour.</summary>
    /// <param name="cyan">Cyan, from 0 to 1.</param>
    /// <param name="magenta">Magenta, from 0 to 1.</param>
    /// <param name="yellow">Yellow, from 0 to 1.</param>
    /// <param name="black">Black, from 0 to 1.</param>
    /// <returns>The colour.</returns>
    /// <exception cref="ArgumentOutOfRangeException">A component is outside 0 to 1.</exception>
    public static PdfColor Cmyk(double cyan, double magenta, double yellow, double black) =>
        new(PdfColorSpace.Cmyk, Check(cyan), Check(magenta), Check(yellow), Check(black));

    private static double Check(double component, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(component))] string? name = null) =>
        component is >= 0 and <= 1 ? component : throw new ArgumentOutOfRangeException(name, component, "A colour component goes from 0 to 1.");
}
