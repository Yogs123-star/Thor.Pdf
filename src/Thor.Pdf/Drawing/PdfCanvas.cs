// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Text;
using Thor.Pdf.Document;
using Thor.Pdf.Model;
using Thor.Pdf.Writing;

namespace Thor.Pdf.Drawing;

/// <summary>The shape at the open ends of stroked lines (ISO 32000-1, 8.4.3.3).</summary>
public enum PdfLineCap
{
    /// <summary>Square end at the end point.</summary>
    Butt = 0,

    /// <summary>Semicircle around the end point.</summary>
    Round = 1,

    /// <summary>Square end half a line width past the end point.</summary>
    Square = 2,
}

/// <summary>The shape at the corners of stroked paths (ISO 32000-1, 8.4.3.4).</summary>
public enum PdfLineJoin
{
    /// <summary>Sharp corner, cut to a bevel past the miter limit.</summary>
    Miter = 0,

    /// <summary>Rounded corner.</summary>
    Round = 1,

    /// <summary>Cut corner.</summary>
    Bevel = 2,
}

/// <summary>
/// Draws on a page of a document (ISO 32000-1, clause 8): paths, filled, stroked or used to clip, in device colours,
/// with the line state, transformations, saved states and opacity. Coordinates are in the page's user space, in points
/// unless the page has another user unit; the origin is at the bottom left when the media box starts at (0, 0), as on a
/// page from <see cref="PdfDocument.AddBlankPage"/>. Each method writes one operator and returns the canvas. Operators are
/// checked as they come: a path is started with <see cref="MoveTo"/> or <see cref="Rectangle"/> and ended by a painting
/// or clipping method, and nothing else is accepted inside it. Numbers are finite and at most 3.4e38 in size, the limit
/// of ISO 32000-1, Annex C; saved states nest without a limit here, while Annex C gives readers 28 levels.
/// <para>
/// Disposing the canvas ends a path left open without painting it, restores every state still saved, and adds the drawing
/// to the page as a new content stream inside q ... Q, after what the page already shows. That content is wrapped once in
/// q ... Q, so that a transformation it leaves cannot shift the drawing, as long as it saves and restores states in pairs.
/// Opacity adds graphics states at once, under names the page does not use, to a copy of its resources put on the page,
/// so that resources shared with other pages are left unchanged. Opacity needs PDF 1.4; the version in the file header is
/// not raised.
/// </para>
/// <para>
/// The canvas draws on the page object it was made for: moving the page keeps the drawing on it, and removing the page
/// before the canvas is disposed drops the drawing with the page. <see cref="PdfDocument.Pages"/> and the text read from it
/// show the page as it was before the drawing until the document is saved and opened again. A canvas is not thread-safe.
/// </para>
/// </summary>
public sealed partial class PdfCanvas : IDisposable
{
    /// <summary>The largest real of ISO 32000-1, Annex C.</summary>
    private const double MaxReal = 3.403e38;

    private readonly PdfDocument _document;
    private readonly int _pageNumber;
    private readonly PdfStream? _form; // Set when drawing a form XObject's content instead of a page's.
    private readonly StringBuilder _content = new();
    private readonly Dictionary<(string Key, double Value), string> _states = [];
    private readonly Dictionary<object, string> _names = []; // Images and fonts, by the resource name this canvas gave them.
    private int _savedStates;
    private bool _inPath;
    private bool _hasCurrentPoint;
    private bool _disposed;

    internal PdfCanvas(PdfDocument document, int pageNumber)
    {
        _document = document;
        _pageNumber = pageNumber;
    }

    /// <summary>A canvas whose drawing becomes the whole content of <paramref name="form"/>, its resources the form's.</summary>
    internal PdfCanvas(PdfDocument document, PdfStream form)
    {
        _document = document;
        _form = form;
    }

    /// <summary>Writes <paramref name="operators"/> as they are: marked content and other operators the canvas has no method for.</summary>
    internal PdfCanvas WriteOperators(string operators)
    {
        RequireNoPath();
        Write(operators);
        return this;
    }

    /// <summary>Draws the form XObject <paramref name="form"/> through the matrix (<c>q a b c d e f cm /Fm Do Q</c>).</summary>
    internal PdfCanvas DrawForm(PdfReference form, double a, double b, double c, double d, double e, double f)
    {
        RequireNoPath();
        if (!_names.TryGetValue(form, out var name))
        {
            name = AddResource("XObject", "Fm", form);
            _names[form] = name;
        }

        Write("q");
        Operator("cm", [a, b, c, d, e, f]);
        Write($"/{name} Do");
        Write("Q");
        return this;
    }

    /// <summary>Paints <paramref name="shading"/>, a direct shading dictionary, over the current clip (<c>/Sh sh</c>).</summary>
    internal PdfCanvas PaintShading(PdfDictionary shading)
    {
        RequireNoPath();
        Write($"/{AddResource("Shading", "Sh", shading)} sh");
        return this;
    }

    /// <summary>
    /// Sets as soft mask (ISO 32000-1, 11.6.5.2) the luminosity of what <paramref name="draw"/> draws on a transparency
    /// group, in the current user space and inside the box from (<paramref name="left"/>, <paramref name="bottom"/>) to
    /// (<paramref name="right"/>, <paramref name="top"/>): what it draws white shows what is drawn next, grey shows it
    /// partly, and what it leaves black, or does not draw, is masked out. A grey gradient
    /// (<see cref="PaintLinearGradient"/>) makes a fade. The mask holds until <see cref="RestoreState"/>: set it
    /// after <see cref="SaveState"/>.
    /// </summary>
    /// <param name="left">Horizontal coordinate of one side of the mask's box.</param>
    /// <param name="bottom">Vertical coordinate of one side of the mask's box.</param>
    /// <param name="right">Horizontal coordinate of the other side.</param>
    /// <param name="top">Vertical coordinate of the other side.</param>
    /// <param name="draw">Draws the mask on the canvas it is given, which is disposed after it returns.</param>
    /// <returns>This canvas.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="draw"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A coordinate is not finite.</exception>
    /// <exception cref="InvalidOperationException">A path is under way.</exception>
    /// <exception cref="ObjectDisposedException">The canvas was disposed.</exception>
    public PdfCanvas SetSoftMask(double left, double bottom, double right, double top, Action<PdfCanvas> draw)
    {
        ArgumentNullException.ThrowIfNull(draw);
        RequireNoPath();
        var group = new PdfStream();
        group.Dictionary["Type"] = new PdfName("XObject");
        group.Dictionary["Subtype"] = new PdfName("Form");
        group.Dictionary["BBox"] = new PdfArray([new PdfNumber(Finite(left)), new PdfNumber(Finite(bottom)), new PdfNumber(Finite(right)), new PdfNumber(Finite(top))]);
        group.Dictionary["Group"] = new PdfDictionary
        {
            ["Type"] = new PdfName("Group"),
            ["S"] = new PdfName("Transparency"),
            ["CS"] = new PdfName("DeviceRGB"),
        };
        using (var canvas = new PdfCanvas(_document, group))
        {
            draw(canvas);
        }

        var mask = new PdfDictionary { ["Type"] = new PdfName("Mask"), ["S"] = new PdfName("Luminosity"), ["G"] = _document.AddObject(group) };
        var state = new PdfDictionary { ["Type"] = new PdfName("ExtGState"), ["SMask"] = mask };
        Write($"/{AddResource("ExtGState", "GS", state)} gs");
        return this;
    }

    /// <summary>
    /// Shows <paramref name="runs"/> in one text object in render <paramref name="mode"/> (0 fill, 1 stroke, 2 both, 7
    /// clip to the glyphs), each placed by its text matrix (<c>Tm</c>) and its characters spaced by its <c>Tc</c>.
    /// </summary>
    internal PdfCanvas ShowText(int mode, IReadOnlyList<(string Text, PdfDrawingFont Font, double Size, double[] Matrix, double Spacing)> runs)
    {
        RequireNoPath();
        var content = new StringBuilder("BT\n").Append((char)('0' + Math.Clamp(mode, 0, 7))).Append(" Tr\n");
        var spacing = 0.0;
        foreach (var (text, font, size, matrix, runSpacing) in runs)
        {
            var (codes, reference) = font.Show(text, _document);
            content.Append(FontOperator(font, reference, Finite(size)));
            if (runSpacing != spacing)
            {
                spacing = Finite(runSpacing);
                content.AppendNumber(spacing, Decimals).Append(" Tc\n");
            }

            foreach (var value in matrix)
            {
                content.AppendNumber(Finite(value), Decimals).Append(' ');
            }

            content.Append("Tm\n").Append(Shown(codes));
        }

        // The text state outlives the text object: the canvas's other text expects no spacing.
        _content.Append(content.Append(spacing != 0 ? "0 Tc\nET\n" : "ET\n"));
        return this;
    }

    /// <summary>Starts a new subpath at a point (<c>m</c>).</summary>
    /// <param name="x">Horizontal coordinate.</param>
    /// <param name="y">Vertical coordinate.</param>
    /// <returns>This canvas.</returns>
    /// <exception cref="ArgumentOutOfRangeException">A coordinate is not finite.</exception>
    /// <exception cref="ObjectDisposedException">The canvas was disposed.</exception>
    public PdfCanvas MoveTo(double x, double y)
    {
        PathOperator("m", x, y);
        _hasCurrentPoint = true;
        return this;
    }

    /// <summary>Adds a straight line from the current point (<c>l</c>).</summary>
    /// <param name="x">Horizontal coordinate of the end.</param>
    /// <param name="y">Vertical coordinate of the end.</param>
    /// <returns>This canvas.</returns>
    /// <exception cref="InvalidOperationException">There is no current point: no <see cref="MoveTo"/> or <see cref="Rectangle"/> first.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A coordinate is not finite.</exception>
    /// <exception cref="ObjectDisposedException">The canvas was disposed.</exception>
    public PdfCanvas LineTo(double x, double y)
    {
        RequireCurrentPoint();
        PathOperator("l", x, y);
        return this;
    }

    /// <summary>Adds a cubic Bézier curve from the current point (<c>c</c>).</summary>
    /// <param name="x1">Horizontal coordinate of the first control point.</param>
    /// <param name="y1">Vertical coordinate of the first control point.</param>
    /// <param name="x2">Horizontal coordinate of the second control point.</param>
    /// <param name="y2">Vertical coordinate of the second control point.</param>
    /// <param name="x3">Horizontal coordinate of the end.</param>
    /// <param name="y3">Vertical coordinate of the end.</param>
    /// <returns>This canvas.</returns>
    /// <exception cref="InvalidOperationException">There is no current point.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A coordinate is not finite.</exception>
    /// <exception cref="ObjectDisposedException">The canvas was disposed.</exception>
    public PdfCanvas CurveTo(double x1, double y1, double x2, double y2, double x3, double y3)
    {
        RequireCurrentPoint();
        PathOperator("c", x1, y1, x2, y2, x3, y3);
        return this;
    }

    /// <summary>Adds a rectangle as a closed subpath (<c>re</c>).</summary>
    /// <param name="x">Horizontal coordinate of a corner.</param>
    /// <param name="y">Vertical coordinate of that corner.</param>
    /// <param name="width">Width, negative to the left.</param>
    /// <param name="height">Height, negative downwards.</param>
    /// <returns>This canvas.</returns>
    /// <exception cref="ArgumentOutOfRangeException">A value is not finite.</exception>
    /// <exception cref="ObjectDisposedException">The canvas was disposed.</exception>
    public PdfCanvas Rectangle(double x, double y, double width, double height)
    {
        PathOperator("re", x, y, width, height);
        _hasCurrentPoint = true;
        return this;
    }

    /// <summary>Closes the current subpath with a straight line to its start (<c>h</c>).</summary>
    /// <returns>This canvas.</returns>
    /// <exception cref="InvalidOperationException">There is no current point.</exception>
    /// <exception cref="ObjectDisposedException">The canvas was disposed.</exception>
    public PdfCanvas ClosePath()
    {
        RequireCurrentPoint();
        Write("h");
        return this;
    }

    /// <summary>Fills the path and ends it (<c>f</c>, or <c>f*</c>).</summary>
    /// <param name="evenOdd">True for the even-odd rule, false for the nonzero winding number rule.</param>
    /// <returns>This canvas.</returns>
    /// <exception cref="InvalidOperationException">No path is under construction.</exception>
    /// <exception cref="ObjectDisposedException">The canvas was disposed.</exception>
    public PdfCanvas Fill(bool evenOdd = false) => EndPath(evenOdd ? "f*" : "f");

    /// <summary>Strokes the path and ends it (<c>S</c>).</summary>
    /// <returns>This canvas.</returns>
    /// <exception cref="InvalidOperationException">No path is under construction.</exception>
    /// <exception cref="ObjectDisposedException">The canvas was disposed.</exception>
    public PdfCanvas Stroke() => EndPath("S");

    /// <summary>Fills, then strokes the path, and ends it (<c>B</c>, or <c>B*</c>).</summary>
    /// <param name="evenOdd">True for the even-odd rule, false for the nonzero winding number rule.</param>
    /// <returns>This canvas.</returns>
    /// <exception cref="InvalidOperationException">No path is under construction.</exception>
    /// <exception cref="ObjectDisposedException">The canvas was disposed.</exception>
    public PdfCanvas FillAndStroke(bool evenOdd = false) => EndPath(evenOdd ? "B*" : "B");

    /// <summary>
    /// Intersects the clipping path with the path, and ends it without painting (<c>W n</c>). The clip lasts until the
    /// state saved before it is restored.
    /// </summary>
    /// <param name="evenOdd">True for the even-odd rule, false for the nonzero winding number rule.</param>
    /// <returns>This canvas.</returns>
    /// <exception cref="InvalidOperationException">No path is under construction.</exception>
    /// <exception cref="ObjectDisposedException">The canvas was disposed.</exception>
    public PdfCanvas Clip(bool evenOdd = false) => EndPath(evenOdd ? "W* n" : "W n");

    /// <summary>Sets the colour used to fill (<c>g</c>, <c>rg</c> or <c>k</c>).</summary>
    /// <param name="color">The colour.</param>
    /// <returns>This canvas.</returns>
    /// <exception cref="InvalidOperationException">A path is under construction.</exception>
    /// <exception cref="ObjectDisposedException">The canvas was disposed.</exception>
    public PdfCanvas SetFillColor(PdfColor color) => Color(color, stroke: false);

    /// <summary>Sets the colour used to stroke (<c>G</c>, <c>RG</c> or <c>K</c>).</summary>
    /// <param name="color">The colour.</param>
    /// <returns>This canvas.</returns>
    /// <exception cref="InvalidOperationException">A path is under construction.</exception>
    /// <exception cref="ObjectDisposedException">The canvas was disposed.</exception>
    public PdfCanvas SetStrokeColor(PdfColor color) => Color(color, stroke: true);

    /// <summary>Sets the line width (<c>w</c>); 0 is the thinnest line the device can draw.</summary>
    /// <param name="width">The width, 0 or more.</param>
    /// <returns>This canvas.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The width is negative or not finite.</exception>
    /// <exception cref="InvalidOperationException">A path is under construction.</exception>
    /// <exception cref="ObjectDisposedException">The canvas was disposed.</exception>
    public PdfCanvas SetLineWidth(double width)
    {
        StateOperator("w", NonNegative(width));
        return this;
    }

    /// <summary>Sets the shape of line ends (<c>J</c>).</summary>
    /// <param name="cap">The shape.</param>
    /// <returns>This canvas.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The value is not one of <see cref="PdfLineCap"/>.</exception>
    /// <exception cref="InvalidOperationException">A path is under construction.</exception>
    /// <exception cref="ObjectDisposedException">The canvas was disposed.</exception>
    public PdfCanvas SetLineCap(PdfLineCap cap)
    {
        StateOperator("J", Defined(cap));
        return this;
    }

    /// <summary>Sets the shape of corners (<c>j</c>).</summary>
    /// <param name="join">The shape.</param>
    /// <returns>This canvas.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The value is not one of <see cref="PdfLineJoin"/>.</exception>
    /// <exception cref="InvalidOperationException">A path is under construction.</exception>
    /// <exception cref="ObjectDisposedException">The canvas was disposed.</exception>
    public PdfCanvas SetLineJoin(PdfLineJoin join)
    {
        StateOperator("j", Defined(join));
        return this;
    }

    /// <summary>Sets the miter limit (<c>M</c>): the ratio of miter length to line width past which a corner is beveled.</summary>
    /// <param name="limit">The limit, 1 or more.</param>
    /// <returns>This canvas.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The limit is below 1 or not finite.</exception>
    /// <exception cref="InvalidOperationException">A path is under construction.</exception>
    /// <exception cref="ObjectDisposedException">The canvas was disposed.</exception>
    public PdfCanvas SetMiterLimit(double limit)
    {
        StateOperator("M", double.IsFinite(limit) && limit >= 1 ? limit : throw new ArgumentOutOfRangeException(nameof(limit), limit, "The miter limit is 1 or more."));
        return this;
    }

    /// <summary>Sets the dash pattern (<c>d</c>): lengths of dashes and gaps in turn, repeated.</summary>
    /// <param name="pattern">The lengths, none negative and not all 0; empty for a solid line.</param>
    /// <param name="phase">How far into the pattern the line starts.</param>
    /// <returns>This canvas.</returns>
    /// <exception cref="ArgumentOutOfRangeException">A length is negative or not finite, all are 0, or the phase is negative or not finite.</exception>
    /// <exception cref="InvalidOperationException">A path is under construction.</exception>
    /// <exception cref="ObjectDisposedException">The canvas was disposed.</exception>
    public PdfCanvas SetDash(ReadOnlySpan<double> pattern, double phase = 0)
    {
        RequireNoPath();
        var allZero = true;
        foreach (var length in pattern)
        {
            NonNegative(length, nameof(pattern));
            allZero &= length == 0;
        }

        if (allZero && !pattern.IsEmpty)
        {
            throw new ArgumentOutOfRangeException(nameof(pattern), "A dash pattern cannot be all zeros.");
        }

        NonNegative(phase);
        _content.Append('[');
        for (var i = 0; i < pattern.Length; i++)
        {
            _content.Append(i == 0 ? "" : " ").AppendNumber(pattern[i], Decimals);
        }

        _content.Append("] ").AppendNumber(phase, Decimals).Append(" d\n");
        return this;
    }

    /// <summary>Sets the opacity of what is filled, through a graphics state (<c>/ca</c>, PDF 1.4).</summary>
    /// <param name="opacity">From 0, transparent, to 1, opaque.</param>
    /// <returns>This canvas.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The opacity is outside 0 to 1.</exception>
    /// <exception cref="InvalidOperationException">A path is under construction, or the page object is no longer a dictionary.</exception>
    /// <exception cref="ObjectDisposedException">The canvas or its document was disposed.</exception>
    public PdfCanvas SetFillOpacity(double opacity) => Opacity("ca", opacity);

    /// <summary>Sets the opacity of what is stroked, through a graphics state (<c>/CA</c>, PDF 1.4).</summary>
    /// <param name="opacity">From 0, transparent, to 1, opaque.</param>
    /// <returns>This canvas.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The opacity is outside 0 to 1.</exception>
    /// <exception cref="InvalidOperationException">A path is under construction, or the page object is no longer a dictionary.</exception>
    /// <exception cref="ObjectDisposedException">The canvas or its document was disposed.</exception>
    public PdfCanvas SetStrokeOpacity(double opacity) => Opacity("CA", opacity);

    /// <summary>Saves the graphics state (<c>q</c>), to restore it with <see cref="RestoreState"/>.</summary>
    /// <returns>This canvas.</returns>
    /// <exception cref="InvalidOperationException">A path is under construction.</exception>
    /// <exception cref="ObjectDisposedException">The canvas was disposed.</exception>
    public PdfCanvas SaveState()
    {
        RequireNoPath();
        Write("q");
        _savedStates++;
        return this;
    }

    /// <summary>Restores the graphics state last saved (<c>Q</c>).</summary>
    /// <returns>This canvas.</returns>
    /// <exception cref="InvalidOperationException">A path is under construction, or no state saved by this canvas is left.</exception>
    /// <exception cref="ObjectDisposedException">The canvas was disposed.</exception>
    public PdfCanvas RestoreState()
    {
        RequireNoPath();
        if (_savedStates == 0)
        {
            throw new InvalidOperationException("No state saved by this canvas is left to restore.");
        }

        Write("Q");
        _savedStates--;
        return this;
    }

    /// <summary>Concatenates a matrix to the current transformation (<c>cm</c>): a point (x, y) becomes (a x + c y + e, b x + d y + f).</summary>
    /// <param name="a">First element.</param>
    /// <param name="b">Second element.</param>
    /// <param name="c">Third element.</param>
    /// <param name="d">Fourth element.</param>
    /// <param name="e">Horizontal translation.</param>
    /// <param name="f">Vertical translation.</param>
    /// <returns>This canvas.</returns>
    /// <exception cref="ArgumentOutOfRangeException">An element is not finite.</exception>
    /// <exception cref="InvalidOperationException">A path is under construction.</exception>
    /// <exception cref="ObjectDisposedException">The canvas was disposed.</exception>
    public PdfCanvas Transform(double a, double b, double c, double d, double e, double f)
    {
        StateOperator("cm", a, b, c, d, e, f);
        return this;
    }

    /// <summary>Moves the origin; see <see cref="Transform"/>.</summary>
    /// <param name="x">Horizontal offset.</param>
    /// <param name="y">Vertical offset.</param>
    /// <returns>This canvas.</returns>
    /// <exception cref="ArgumentOutOfRangeException">An offset is not finite.</exception>
    /// <exception cref="InvalidOperationException">A path is under construction.</exception>
    /// <exception cref="ObjectDisposedException">The canvas was disposed.</exception>
    public PdfCanvas Translate(double x, double y) => Transform(1, 0, 0, 1, x, y);

    /// <summary>Scales the axes; see <see cref="Transform"/>.</summary>
    /// <param name="x">Horizontal factor.</param>
    /// <param name="y">Vertical factor.</param>
    /// <returns>This canvas.</returns>
    /// <exception cref="ArgumentOutOfRangeException">A factor is not finite.</exception>
    /// <exception cref="InvalidOperationException">A path is under construction.</exception>
    /// <exception cref="ObjectDisposedException">The canvas was disposed.</exception>
    public PdfCanvas Scale(double x, double y) => Transform(x, 0, 0, y, 0, 0);

    /// <summary>Turns the axes counterclockwise around the origin; quarter turns are exact. See <see cref="Transform"/>.</summary>
    /// <param name="degrees">The angle in degrees.</param>
    /// <returns>This canvas.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The angle is not finite.</exception>
    /// <exception cref="InvalidOperationException">A path is under construction.</exception>
    /// <exception cref="ObjectDisposedException">The canvas was disposed.</exception>
    public PdfCanvas Rotate(double degrees)
    {
        var (sin, cos) = double.SinCosPi(Finite(degrees) % 360 / 180);
        return Transform(cos, sin, -sin, cos, 0, 0);
    }

    /// <summary>
    /// Draws an image in a rectangle (<c>q ... cm /Im Do Q</c>, ISO 32000-1, 8.9.5): its pixels fill the rectangle,
    /// stretched as needed, its first row at the top. A negative width or height mirrors it. The image object is added to
    /// the document the first time it is drawn there, and to the page's resources under a free name at once.
    /// </summary>
    /// <param name="image">The image.</param>
    /// <param name="x">Horizontal coordinate of the bottom left corner.</param>
    /// <param name="y">Vertical coordinate of the bottom left corner.</param>
    /// <param name="width">Width of the rectangle.</param>
    /// <param name="height">Height of the rectangle.</param>
    /// <returns>This canvas.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="image"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A coordinate or size is not finite.</exception>
    /// <exception cref="InvalidOperationException">A path is under way.</exception>
    /// <exception cref="ObjectDisposedException">The canvas was disposed.</exception>
    public PdfCanvas DrawImage(PdfImage image, double x, double y, double width, double height)
    {
        ArgumentNullException.ThrowIfNull(image);
        RequireNoPath();
        ReadOnlySpan<double> matrix = image.Placement(Finite(x), Finite(y), Finite(width), Finite(height));
        if (!_names.TryGetValue(image, out var name))
        {
            name = AddResource("XObject", "Im", _document.ImageObject(image));
            _names[image] = name;
        }

        Write("q");
        Operator("cm", matrix);
        _content.Append('/').Append(name).Append(" Do\n");
        Write("Q");
        return this;
    }

    /// <summary>
    /// Ends a path left open, restores the states still saved, and adds the drawing to the page. Nothing is added when
    /// nothing was drawn. Disposing again does nothing, unless the drawing could not be added: it is tried again then.
    /// </summary>
    /// <exception cref="InvalidOperationException">The page object is no longer a dictionary.</exception>
    /// <exception cref="ObjectDisposedException">The document was disposed.</exception>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        if (_inPath)
        {
            Write("n");
            _inPath = false;
        }

        for (; _savedStates > 0; _savedStates--)
        {
            Write("Q");
        }

        if (_form is not null)
        {
            _form.SetData(ContentBytes(prefix: "", suffix: ""), _document.CompressionLevel);
            // Acrobat fails on a signed field whose appearance has none ("Expected a dict object"): always write one.
            _form.Dictionary["Resources"] ??= new PdfDictionary();
        }
        else if (_content.Length > 0)
        {
            // Inside q ... Q of its own: a later canvas starts from the page's state, whatever this one changed.
            AddToPage(ContentBytes(prefix: "q\n", suffix: "Q\n"));
        }

        _disposed = true;
    }

    /// <summary>The content in ASCII between <paramref name="prefix"/> and <paramref name="suffix"/>, encoded once from the builder's chunks.</summary>
    private byte[] ContentBytes(string prefix, string suffix)
    {
        var bytes = new byte[prefix.Length + _content.Length + suffix.Length];
        var at = Encoding.ASCII.GetBytes(prefix, bytes);
        foreach (var chunk in _content.GetChunks())
        {
            at += Encoding.ASCII.GetBytes(chunk.Span, bytes.AsSpan(at));
        }

        Encoding.ASCII.GetBytes(suffix, bytes.AsSpan(at));
        return bytes;
    }

    private PdfCanvas Color(PdfColor color, bool stroke)
    {
        RequireNoPath();
        _document.RequireColor(color.Space, nameof(color));
        foreach (var component in color.Components)
        {
            _content.AppendNumber(component, Decimals).Append(' ');
        }

        var name = color.Space switch
        {
            PdfColorSpace.Gray => "g",
            PdfColorSpace.Rgb => "rg",
            _ => "k",
        };
        Write(stroke ? name.ToUpperInvariant() : name);
        return this;
    }

    /// <summary>
    /// Sets how what is painted from now on mixes with what is under it, through a graphics state (<c>/BM</c>, PDF 1.4).
    /// Set it after <see cref="SaveState"/> to go back to <see cref="PdfBlendMode.Normal"/> with <see cref="RestoreState"/>.
    /// </summary>
    /// <param name="mode">The blend mode.</param>
    /// <returns>This canvas.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The mode is unknown.</exception>
    /// <exception cref="InvalidOperationException">A path is under construction, or the page object is no longer a dictionary.</exception>
    /// <exception cref="ObjectDisposedException">The canvas or its document was disposed.</exception>
    public PdfCanvas SetBlendMode(PdfBlendMode mode) =>
        Enum.IsDefined(mode) ? SetBlendMode(mode.ToString()) : throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown blend mode.");

    /// <summary>Sets the blend mode (<c>/BM</c>, ISO 32000-1, 11.3.5), one of its PDF names such as <c>Multiply</c>.</summary>
    internal PdfCanvas SetBlendMode(string mode)
    {
        RequireNoPath();
        if (!_states.TryGetValue(("BM " + mode, 0), out var name))
        {
            var state = new PdfDictionary { ["Type"] = new PdfName("ExtGState"), ["BM"] = new PdfName(mode) };
            name = AddResource("ExtGState", "GS", state);
            _states[("BM " + mode, 0)] = name;
        }

        _content.Append('/').Append(name).Append(" gs\n");
        return this;
    }

    private PdfCanvas Opacity(string key, double opacity)
    {
        RequireNoPath();
        if (opacity is not (>= 0 and <= 1))
        {
            throw new ArgumentOutOfRangeException(nameof(opacity), opacity, "An opacity goes from 0 to 1.");
        }

        if (!_states.TryGetValue((key, opacity), out var name))
        {
            var state = new PdfDictionary { ["Type"] = new PdfName("ExtGState"), [key] = new PdfNumber(opacity) };
            name = AddResource("ExtGState", "GS", state);
            _states[(key, opacity)] = name;
        }

        _content.Append('/').Append(name).Append(" gs\n");
        return this;
    }

    private PdfCanvas EndPath(string painting)
    {
        ThrowIfDisposed();
        if (!_inPath)
        {
            throw new InvalidOperationException("No path to paint: start one with MoveTo or Rectangle.");
        }

        Write(painting);
        _inPath = false;
        _hasCurrentPoint = false;
        return this;
    }

    private void PathOperator(string name, params ReadOnlySpan<double> operands)
    {
        ThrowIfDisposed();
        Operator(name, operands);
        _inPath = true;
    }

    private void StateOperator(string name, params ReadOnlySpan<double> operands)
    {
        RequireNoPath();
        Operator(name, operands);
    }

    private void Operator(string name, ReadOnlySpan<double> operands)
    {
        foreach (var operand in operands)
        {
            Finite(operand);
        }

        foreach (var operand in operands)
        {
            _content.AppendNumber(operand, Decimals).Append(' ');
        }

        Write(name);
    }

    private void Write(string name) => _content.Append(name).Append('\n');

    private void RequireCurrentPoint()
    {
        ThrowIfDisposed();
        if (!_hasCurrentPoint)
        {
            throw new InvalidOperationException("There is no current point: start a path with MoveTo or Rectangle.");
        }
    }

    private void RequireNoPath()
    {
        ThrowIfDisposed();
        if (_inPath)
        {
            throw new InvalidOperationException("Only path operators are allowed until the path is painted or clipped.");
        }
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    /// <summary>
    /// Adds <paramref name="value"/> to the page's resources of <paramref name="category"/> under a free name, and returns
    /// it. The resources and that category are copied, never changed in place: either may be shared with other pages.
    /// </summary>
    private string AddResource(string category, string prefix, PdfObject value)
    {
        lock (_document.EditSync)
        {
            var page = _form?.Dictionary ?? PageObject();
            var resources = CopyOf(page["Resources"]);
            var entries = CopyOf(resources[category]);
            foreach (var (key, entry) in entries)
            {
                if (value is PdfReference && value.Equals(entry))
                {
                    return key; // Already there, as from an earlier canvas drawing the same image.
                }
            }

            var number = 1;
            while (entries.ContainsKey(prefix + number))
            {
                number++;
            }

            entries[prefix + number] = value;
            resources[category] = entries;
            page["Resources"] = resources;
            return prefix + number;
        }
    }

    /// <summary>A new dictionary with the entries of the one <paramref name="value"/> is or refers to; empty when it is none.</summary>
    private PdfDictionary CopyOf(PdfObject? value)
    {
        var copy = new PdfDictionary();
        if (_document.Resolve(value) is PdfDictionary dictionary)
        {
            foreach (var (key, entry) in dictionary)
            {
                copy[key] = entry;
            }
        }

        return copy;
    }

    private void AddToPage(byte[] drawing)
    {
        lock (_document.EditSync)
        {
            var page = PageObject();
            var contents = new PdfArray();
            var existing = page["Contents"] is PdfReference reference && _document.Resolve(reference) is PdfStream
                ? [reference]
                : _document.Resolve(page["Contents"]) is PdfArray array ? array.ToArray() : [];
            if (existing.Length > 0)
            {
                // The page's own content may leave its transformation changed: it runs inside q ... Q, once, before the
                // drawings. shortcut: content with more q than Q still shifts the drawing; scan it for balance if that shows up.
                var wrapped = _document.WrappedContents.TryGetValue(_pageNumber, out var save) && existing[0].Equals(save);
                if (!wrapped)
                {
                    var stream = new PdfStream();
                    stream.SetData("q\n"u8, compress: false);
                    save = _document.AddObject(stream);
                    _document.WrappedContents[_pageNumber] = save;
                    contents.Add(save);
                }

                foreach (var item in existing)
                {
                    contents.Add(item);
                }

                drawing = [.. wrapped ? "\n"u8 : "\nQ\n"u8, .. drawing];
            }

            var added = new PdfStream();
            added.SetData(drawing, _document.CompressionLevel);
            contents.Add(_document.AddObject(added));
            page["Contents"] = contents;
        }
    }

    private PdfDictionary PageObject() =>
        _document.GetObject(new PdfReference(_pageNumber, 0)) as PdfDictionary
        ?? throw new InvalidOperationException("The page object was replaced by an object that is not a dictionary.");

    /// <summary>The decimals drawn numbers are rounded to; null for none (see <see cref="PdfDocument.DrawingDecimals"/>).</summary>
    private int? Decimals => _document.DrawingDecimals;

    private static double Finite(double value, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(value))] string? name = null) =>
        Math.Abs(value) <= MaxReal ? value : throw new ArgumentOutOfRangeException(name, value, "The value is not a finite number of at most 3.4e38 in size.");

    private static double NonNegative(double value, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(value))] string? name = null) =>
        value is >= 0 and <= MaxReal ? value : throw new ArgumentOutOfRangeException(name, value, "The value is negative or not finite.");

    private static double Defined<T>(T value, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(value))] string? name = null)
        where T : struct, Enum =>
        Enum.IsDefined(value) ? Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture) : throw new ArgumentOutOfRangeException(name, value, "The value is not defined.");
}
