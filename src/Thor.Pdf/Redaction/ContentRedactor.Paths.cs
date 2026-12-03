// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using Thor.Pdf.Geometry;
using Thor.Pdf.Text;

namespace Thor.Pdf.Redaction;

/// <summary>
/// Path construction and painting (ISO 32000-1, 8.5). A subpath under an area goes: what it draws cannot be cut
/// along the area without flattening its curves. A filled rectangle is cut, so that a background or a table cell
/// keeps its colour around the area. A clipping path stays whole: it hides, it shows nothing.
/// </summary>
internal sealed partial class ContentRedactor
{
    private readonly List<Subpath> _subpaths = [];
    private Subpath? _current;
    private PdfPoint _lastPoint;
    private ReadOnlyMemory<byte>? _clip;

    private bool ApplyPathOperator(string op, ReadOnlySpan<ContentOperand> o, ReadOnlyMemory<byte> original)
    {
        switch (op)
        {
            case "m":
                _current = new Subpath();
                _subpaths.Add(_current);
                AddSegment(original, o, 0);
                return true;
            case "l":
                AddSegment(original, o, 0);
                return true;
            case "c":
                AddSegment(original, o, 0, 2, 4);
                return true;
            case "v" or "y":
                AddSegment(original, o, 0, 2);
                return true;
            case "h":
                // After re, h closes nothing new: it goes with the rectangle rather than start a subpath of one point.
                (_current ?? (_subpaths.Count > 0 ? _subpaths[^1] : Current())).Operations.Add(original);
                return true;
            case "re":
                var (x, y, w, h) = (Number(o, 0), Number(o, 1), Number(o, 2), Number(o, 3));
                var rectangle = new Subpath { Rectangle = (Math.Min(x, x + w), Math.Min(y, y + h), Math.Max(x, x + w), Math.Max(y, y + h)) };
                rectangle.Operations.Add(original);
                foreach (var (px, py) in (ReadOnlySpan<(double, double)>)[(x, y), (x + w, y), (x + w, y + h), (x, y + h)])
                {
                    rectangle.Include(_state.Ctm.Transform(px, py));
                }

                _subpaths.Add(rectangle);
                _current = null; // A segment after re starts a subpath of its own, at the rectangle's corner.
                _lastPoint = _state.Ctm.Transform(x, y);
                return true;
            case "W" or "W*":
                _clip = op == "W" ? "W n"u8.ToArray() : "W* n"u8.ToArray();
                return true;
            case "S" or "s" or "f" or "F" or "f*" or "B" or "B*" or "b" or "b*" or "n":
                Paint(op, original);
                return true;
            default:
                return false;
        }
    }

    private void AddSegment(ReadOnlyMemory<byte> original, ReadOnlySpan<ContentOperand> o, params ReadOnlySpan<int> points)
    {
        var subpath = Current();
        subpath.Operations.Add(original);
        foreach (var at in points)
        {
            _lastPoint = _state.Ctm.Transform(Number(o, at), Number(o, at + 1));
            subpath.Include(_lastPoint);
        }
    }

    /// <summary>The subpath being built; one is started, at the current point, by a segment that no m began.</summary>
    private Subpath Current()
    {
        if (_current is null)
        {
            _current = new Subpath();
            _current.Include(_lastPoint);
            _subpaths.Add(_current);
        }

        return _current;
    }

    private void Paint(string op, ReadOnlyMemory<byte> original)
    {
        var stroke = op is "S" or "s" or "B" or "B*" or "b" or "b*";
        var fill = op is "f" or "F" or "f*" or "B" or "B*" or "b" or "b*";
        var ctm = _state.Ctm;

        // shortcut: a stroke is widened by its whole line width, which covers joins up to a miter limit of 2; a longer
        // miter reaching into an area stays. Widen by the miter limit if that ever shows up.
        var widen = stroke ? Math.Max(_state.LineWidth * Math.Max(Length(ctm.A, ctm.B), Length(ctm.C, ctm.D)), 1) : 0;
        var anyHit = false;
        foreach (var subpath in _subpaths)
        {
            subpath.Hit = (stroke || fill) && subpath.HasPoints
                && _context.Hits(new PdfRectangle(subpath.MinX - widen, subpath.MinY - widen, subpath.MaxX + widen, subpath.MaxY + widen));
            anyHit |= subpath.Hit;
        }

        if (!anyHit)
        {
            FlushPath();
            Copy(original);
            return;
        }

        MarkRemoved();
        var painted = false;
        foreach (var subpath in _subpaths)
        {
            if (!subpath.Hit)
            {
                subpath.Operations.ForEach(Copy);
                painted = true;
            }
            else if (!stroke && subpath.Rectangle is { } rectangle && CutRectangle(rectangle, ctm) is { Count: > 0 } pieces)
            {
                pieces.ForEach(Write);
                painted = true;
            }
        }

        if (painted)
        {
            Copy(original);
        }

        if (_clip is { } clip)
        {
            // The path still clips what follows, as the original did once painted.
            foreach (var subpath in _subpaths)
            {
                subpath.Operations.ForEach(Copy);
            }

            Copy(clip);
        }

        ResetPath();
    }

    /// <summary>
    /// The pieces of a filled rectangle outside the areas, as <c>re</c> operators; null when the transformation is not
    /// a scaling (or a quarter turn), under which the areas would no longer be rectangles of the path's space.
    /// </summary>
    private List<string>? CutRectangle((double X0, double Y0, double X1, double Y1) rectangle, Matrix ctm)
    {
        if (!((ctm.B == 0 && ctm.C == 0) || (ctm.A == 0 && ctm.D == 0)) || RedactionContext.Invert(ctm) is not { } inverse)
        {
            return null;
        }

        var pieces = new List<(double X0, double Y0, double X1, double Y1)> { rectangle };
        foreach (var area in _context.Areas)
        {
            var a = RedactionContext.Bounds(inverse, area.Left, area.Bottom, area.Right, area.Top);
            var next = new List<(double X0, double Y0, double X1, double Y1)>();
            foreach (var p in pieces)
            {
                if (!(p.X0 < a.Right && a.Left < p.X1 && p.Y0 < a.Top && a.Bottom < p.Y1))
                {
                    next.Add(p);
                    continue;
                }

                var bottom = Math.Max(p.Y0, a.Bottom);
                var top = Math.Min(p.Y1, a.Top);
                if (a.Bottom > p.Y0)
                {
                    next.Add((p.X0, p.Y0, p.X1, a.Bottom));
                }

                if (a.Top < p.Y1)
                {
                    next.Add((p.X0, a.Top, p.X1, p.Y1));
                }

                if (a.Left > p.X0)
                {
                    next.Add((p.X0, bottom, a.Left, top));
                }

                if (a.Right < p.X1)
                {
                    next.Add((a.Right, bottom, p.X1, top));
                }
            }

            pieces = next;
        }

        return [.. pieces.Select(p => string.Create(CultureInfo.InvariantCulture, $"{Format(p.X0)} {Format(p.Y0)} {Format(p.X1 - p.X0)} {Format(p.Y1 - p.Y0)} re"))];
    }

    /// <summary>Writes a path left without painting as it was, before an operator that does not belong to it.</summary>
    private void FlushPath()
    {
        foreach (var subpath in _subpaths)
        {
            subpath.Operations.ForEach(Copy);
        }

        if (_clip is { } clip)
        {
            Copy(clip[..^2]); // W or W*, its n being the operator that comes.
        }

        ResetPath();
    }

    private void ResetPath()
    {
        _subpaths.Clear();
        _current = null;
        _clip = null;
    }

    private static double Length(double x, double y) => Math.Sqrt((x * x) + (y * y));

    /// <summary>One subpath: its operators as read, and the box of its points and control points in default user space.</summary>
    private sealed class Subpath
    {
        public List<ReadOnlyMemory<byte>> Operations { get; } = [];

        /// <summary>The rectangle of an <c>re</c>, in the path's own space.</summary>
        public (double X0, double Y0, double X1, double Y1)? Rectangle { get; init; }

        public double MinX { get; private set; } = double.PositiveInfinity;

        public double MinY { get; private set; } = double.PositiveInfinity;

        public double MaxX { get; private set; } = double.NegativeInfinity;

        public double MaxY { get; private set; } = double.NegativeInfinity;

        public bool HasPoints => MinX <= MaxX;

        public bool Hit { get; set; }

        public void Include(PdfPoint point)
        {
            if (!double.IsFinite(point.X) || !double.IsFinite(point.Y))
            {
                return;
            }

            MinX = Math.Min(MinX, point.X);
            MinY = Math.Min(MinY, point.Y);
            MaxX = Math.Max(MaxX, point.X);
            MaxY = Math.Max(MaxY, point.Y);
        }
    }
}
