// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;

namespace Thor.Pdf.Html;

internal enum SvgSegmentKind
{
    Move,
    Line,
    Curve,
    Close,
}

/// <summary>A piece of an outline: a move or a line to (X3, Y3), a cubic Bézier curve through two control points to it, or a close.</summary>
internal readonly record struct SvgSegment(SvgSegmentKind Kind, double X1, double Y1, double X2, double Y2, double X3, double Y3)
{
    public static SvgSegment Move(double x, double y) => new(SvgSegmentKind.Move, 0, 0, 0, 0, x, y);

    public static SvgSegment Line(double x, double y) => new(SvgSegmentKind.Line, 0, 0, 0, 0, x, y);

    public static SvgSegment Curve(double x1, double y1, double x2, double y2, double x3, double y3) =>
        new(SvgSegmentKind.Curve, x1, y1, x2, y2, x3, y3);

    public static SvgSegment Close { get; } = new(SvgSegmentKind.Close, 0, 0, 0, 0, 0, 0);
}

/// <summary>
/// Reads the numbers of SVG attributes (SVG 2, 9.3.9 path grammar): separated by white space and at most one comma, a
/// sign or a second point starting the next one (<c>1.5.5-2</c> is three numbers).
/// </summary>
internal ref struct SvgNumbers(ReadOnlySpan<char> text)
{
    private readonly ReadOnlySpan<char> _text = text;
    private int _position;

    public readonly bool AtEnd => _position >= _text.Length;

    public readonly int Position => _position;

    public readonly char Peek => _text[_position];

    public void SkipSpaces()
    {
        while (_position < _text.Length && _text[_position] is ' ' or '\t' or '\n' or '\r' or '\f')
        {
            _position++;
        }
    }

    /// <summary>Skips the white space and the one comma between two numbers.</summary>
    public void SkipSeparator()
    {
        SkipSpaces();
        if (_position < _text.Length && _text[_position] == ',')
        {
            _position++;
            SkipSpaces();
        }
    }

    public void Advance() => _position++;

    /// <summary>Reads a number, and the separator after it; false, unmoved, when none starts here.</summary>
    public bool Number(out double value)
    {
        value = 0;
        var start = _position;
        var i = start;
        if (i < _text.Length && _text[i] is '+' or '-')
        {
            i++;
        }

        var digits = Digits(ref i);
        if (i < _text.Length && _text[i] == '.')
        {
            i++;
            digits += Digits(ref i);
        }

        if (digits == 0)
        {
            return false;
        }

        if (i < _text.Length && _text[i] is 'e' or 'E')
        {
            var exponent = i + 1;
            if (exponent < _text.Length && _text[exponent] is '+' or '-')
            {
                exponent++;
            }

            if (Digits(ref exponent) > 0)
            {
                i = exponent;
            }
        }

        if (!double.TryParse(_text[start..i], NumberStyles.Float, CultureInfo.InvariantCulture, out value) || !double.IsFinite(value))
        {
            return false;
        }

        _position = i;
        SkipSeparator();
        return true;
    }

    /// <summary>Reads an arc flag, a lone 0 or 1 that needs no separator after it.</summary>
    public bool Flag(out bool value)
    {
        value = false;
        if (_position >= _text.Length || _text[_position] is not ('0' or '1'))
        {
            return false;
        }

        value = _text[_position] == '1';
        _position++;
        SkipSeparator();
        return true;
    }

    private readonly int Digits(ref int i)
    {
        var start = i;
        while (i < _text.Length && char.IsAsciiDigit(_text[i]))
        {
            i++;
        }

        return i - start;
    }
}

/// <summary>
/// Turns the <c>d</c> of a <c>path</c> (SVG 2, 9.3) into moves, lines, cubic curves and closes: quadratic curves are
/// raised to cubic ones, arcs cut into quarter turns at most. An error ends the path where it is, as the standard says.
/// </summary>
internal static class SvgPath
{
    /// <summary>The segments of <paramref name="data"/>, up to its first error.</summary>
    public static List<SvgSegment> Parse(string data)
    {
        var segments = new List<SvgSegment>();
        var numbers = new SvgNumbers(data);
        double x = 0, y = 0, startX = 0, startY = 0, controlX = 0, controlY = 0;
        var previous = ' ';
        numbers.SkipSpaces();
        while (!numbers.AtEnd)
        {
            var command = numbers.Peek;
            if (char.IsAsciiLetter(command))
            {
                numbers.Advance();
                numbers.SkipSpaces();
            }
            else if (previous is ' ' or 'z' or 'Z')
            {
                return segments; // numbers with no command before them
            }
            else
            {
                command = previous switch { 'M' => 'L', 'm' => 'l', _ => previous };
            }

            if (segments.Count == 0 && command is not ('M' or 'm'))
            {
                return segments;
            }

            var relative = char.IsAsciiLetterLower(command);
            var (dx, dy) = relative ? (x, y) : (0, 0);
            double a, b, c, d, e, f;
            switch (char.ToUpperInvariant(command))
            {
                case 'M' when Two(ref numbers, out a, out b):
                    (x, y, startX, startY) = (a + dx, b + dy, a + dx, b + dy);
                    segments.Add(SvgSegment.Move(x, y));
                    break;
                case 'L' when Two(ref numbers, out a, out b):
                    (x, y) = (a + dx, b + dy);
                    segments.Add(SvgSegment.Line(x, y));
                    break;
                case 'H' when numbers.Number(out a):
                    x = a + dx;
                    segments.Add(SvgSegment.Line(x, y));
                    break;
                case 'V' when numbers.Number(out a):
                    y = a + dy;
                    segments.Add(SvgSegment.Line(x, y));
                    break;
                case 'C' when Two(ref numbers, out a, out b) && Two(ref numbers, out c, out d) && Two(ref numbers, out e, out f):
                    segments.Add(SvgSegment.Curve(a + dx, b + dy, c + dx, d + dy, e + dx, f + dy));
                    (controlX, controlY, x, y) = (c + dx, d + dy, e + dx, f + dy);
                    break;
                case 'S' when Two(ref numbers, out c, out d) && Two(ref numbers, out e, out f):
                    (a, b) = previous is 'C' or 'c' or 'S' or 's' ? (2 * x - controlX, 2 * y - controlY) : (x, y);
                    segments.Add(SvgSegment.Curve(a, b, c + dx, d + dy, e + dx, f + dy));
                    (controlX, controlY, x, y) = (c + dx, d + dy, e + dx, f + dy);
                    break;
                case 'Q' when Two(ref numbers, out a, out b) && Two(ref numbers, out e, out f):
                    Quadratic(segments, x, y, a + dx, b + dy, e + dx, f + dy);
                    (controlX, controlY, x, y) = (a + dx, b + dy, e + dx, f + dy);
                    break;
                case 'T' when Two(ref numbers, out e, out f):
                    (a, b) = previous is 'Q' or 'q' or 'T' or 't' ? (2 * x - controlX, 2 * y - controlY) : (x, y);
                    Quadratic(segments, x, y, a, b, e + dx, f + dy);
                    (controlX, controlY, x, y) = (a, b, e + dx, f + dy);
                    break;
                case 'A' when numbers.Number(out a) && numbers.Number(out b) && numbers.Number(out c) &&
                    numbers.Flag(out var large) && numbers.Flag(out var sweep) && Two(ref numbers, out e, out f):
                    Arc(segments, x, y, a, b, c, large, sweep, e + dx, f + dy);
                    (x, y) = (e + dx, f + dy);
                    break;
                case 'Z':
                    segments.Add(SvgSegment.Close);
                    (x, y) = (startX, startY);
                    numbers.SkipSeparator();
                    break;
                default:
                    return segments;
            }

            previous = command;
        }

        return segments;
    }

    private static bool Two(ref SvgNumbers numbers, out double a, out double b)
    {
        b = 0;
        return numbers.Number(out a) && numbers.Number(out b);
    }

    private static void Quadratic(List<SvgSegment> segments, double x0, double y0, double x1, double y1, double x, double y) =>
        segments.Add(SvgSegment.Curve(
            x0 + (2.0 / 3 * (x1 - x0)), y0 + (2.0 / 3 * (y1 - y0)), x + (2.0 / 3 * (x1 - x)), y + (2.0 / 3 * (y1 - y)), x, y));

    /// <summary>
    /// An elliptical arc from (x1, y1) to (x2, y2) as cubic curves (SVG 2, B.2.4 and B.2.5): radii too small grow until
    /// the arc fits, a zero radius makes it a line, and an arc to where it starts is nothing.
    /// </summary>
    internal static void Arc(
        List<SvgSegment> segments, double x1, double y1, double rx, double ry, double degrees, bool large, bool sweep, double x2, double y2)
    {
        if (x1 == x2 && y1 == y2)
        {
            return;
        }

        (rx, ry) = (Math.Abs(rx), Math.Abs(ry));
        if (rx == 0 || ry == 0)
        {
            segments.Add(SvgSegment.Line(x2, y2));
            return;
        }

        var (sin, cos) = Math.SinCos(degrees % 360 * Math.PI / 180);
        var (hx, hy) = ((x1 - x2) / 2, (y1 - y2) / 2);
        var (px, py) = ((cos * hx) + (sin * hy), (-sin * hx) + (cos * hy));
        var lambda = (px * px / (rx * rx)) + (py * py / (ry * ry));
        if (lambda > 1)
        {
            (rx, ry) = (rx * Math.Sqrt(lambda), ry * Math.Sqrt(lambda));
        }

        // Radii so large or small that their squares leave the range of a double make a line.
        var numerator = (rx * rx * ry * ry) - (rx * rx * py * py) - (ry * ry * px * px);
        var denominator = (rx * rx * py * py) + (ry * ry * px * px);
        var quotient = numerator / denominator;
        if (!double.IsFinite(quotient) || !double.IsFinite(rx) || !double.IsFinite(ry))
        {
            segments.Add(SvgSegment.Line(x2, y2));
            return;
        }

        var coefficient = Math.Sqrt(Math.Max(0, quotient)) * (large == sweep ? -1 : 1);
        var (cx, cy) = (coefficient * rx * py / ry, -coefficient * ry * px / rx);
        var start = Math.Atan2((py - cy) / ry, (px - cx) / rx);
        var sweepAngle = Math.Atan2((-py - cy) / ry, (-px - cx) / rx) - start;
        if (!sweep && sweepAngle > 0)
        {
            sweepAngle -= 2 * Math.PI;
        }
        else if (sweep && sweepAngle < 0)
        {
            sweepAngle += 2 * Math.PI;
        }

        var (centerX, centerY) = ((cos * cx) - (sin * cy) + ((x1 + x2) / 2), (sin * cx) + (cos * cy) + ((y1 + y2) / 2));
        var count = Math.Max(1, (int)Math.Ceiling((Math.Abs(sweepAngle) / (Math.PI / 2)) - 1e-9));
        var step = sweepAngle / count;
        var handle = 4.0 / 3 * Math.Tan(step / 4);
        for (var i = 0; i < count; i++)
        {
            var (a0, a1) = (start + (i * step), start + ((i + 1) * step));
            var (s0, c0) = Math.SinCos(a0);
            var (s1, c1) = Math.SinCos(a1);
            var points = new[] { (c0 - (handle * s0), s0 + (handle * c0)), (c1 + (handle * s1), s1 - (handle * c1)), (c1, s1) };
            var mapped = points.Select(p => (
                X: centerX + (cos * rx * p.Item1) - (sin * ry * p.Item2),
                Y: centerY + (sin * rx * p.Item1) + (cos * ry * p.Item2))).ToArray();
            segments.Add(SvgSegment.Curve(mapped[0].X, mapped[0].Y, mapped[1].X, mapped[1].Y, i == count - 1 ? x2 : mapped[2].X, i == count - 1 ? y2 : mapped[2].Y));
        }
    }
}
