// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using Thor.Pdf.Geometry;
using Thor.Pdf.Objects;
using Thor.Pdf.Search;
using Thor.Pdf.Text;

namespace Thor.Pdf.Document;

/// <summary>One page of a <see cref="PdfDocument"/>. Text is read on first use and then cached. Thread-safe.</summary>
public sealed class PdfPage
{
    private static readonly PdfRectangle UsLetter = new(0, 0, 612, 792);

    private readonly PdfDocument _document;
    private readonly PageNode _node;
    private readonly object _textLock = new();
    private PdfPageText? _cachedText;

    internal PdfPage(PdfDocument document, PageNode node, int number)
    {
        _document = document;
        _node = node;
        Number = number;
        MediaBox = ToRectangle(node.MediaBox, document) ?? UsLetter;
        var crop = ToRectangle(node.CropBox, document) ?? MediaBox;
        CropBox = crop.IntersectsWith(MediaBox)
            ? new PdfRectangle(Math.Max(crop.Left, MediaBox.Left), Math.Max(crop.Bottom, MediaBox.Bottom), Math.Min(crop.Right, MediaBox.Right), Math.Min(crop.Top, MediaBox.Top))
            : MediaBox;
        Rotation = (((node.Rotate / 90 * 90) % 360) + 360) % 360;
    }

    internal PageNode Node => _node;

    /// <summary>Whether the page cache holds the text of this page.</summary>
    internal bool IsTextKept => _cachedText is not null;

    /// <summary>The document the page is read from.</summary>
    internal PdfDocument Document => _document;

    /// <summary>The 1-based page number.</summary>
    public int Number { get; }

    /// <summary>The boundaries of the physical medium, in user space.</summary>
    public PdfRectangle MediaBox { get; }

    /// <summary>The visible region of the page, in user space.</summary>
    public PdfRectangle CropBox { get; }

    /// <summary>Clockwise rotation applied when the page is displayed: 0, 90, 180 or 270.</summary>
    public int Rotation { get; }

    /// <summary>Width of the page as displayed, in points, after rotation.</summary>
    public double DisplayWidth => Rotation is 90 or 270 ? CropBox.Height : CropBox.Width;

    /// <summary>Height of the page as displayed, in points, after rotation.</summary>
    public double DisplayHeight => Rotation is 90 or 270 ? CropBox.Width : CropBox.Height;

    /// <summary>
    /// Reads the text of the page with the position of every glyph. The result is kept for later calls unless
    /// <see cref="PdfOpenOptions.CachePageText"/> is false.
    /// </summary>
    /// <returns>The page text in reading order.</returns>
    /// <exception cref="PdfException">The page content cannot be read, or exceeds a limit of <see cref="PdfOpenOptions"/>.</exception>
    public PdfPageText GetText() => GetText(CancellationToken.None);

    /// <param name="cancellationToken">Stops the reading.</param>
    /// <param name="keep">False to read a page not read yet without keeping it, for a single pass over every page.</param>
    internal PdfPageText GetText(CancellationToken cancellationToken, bool keep = true)
    {
        _document.ThrowIfDisposed();
        lock (_textLock)
        {
            if (_cachedText is not null)
            {
                return _cachedText;
            }

            keep &= _document.Options.CachePageText;
            var text = ReadText(keep, cancellationToken);
            if (keep)
            {
                _cachedText = text;
            }

            return text;
        }
    }

    /// <summary>Reads the text of the page in reading order, lines separated by '\n'.</summary>
    /// <returns>The page text.</returns>
    /// <exception cref="PdfException">The page content cannot be read.</exception>
    public string ExtractText() => GetText().Text;

    /// <summary>Searches the page for <paramref name="query"/>.</summary>
    /// <param name="query">The text, or regular expression, to find.</param>
    /// <param name="options">How to match; <see cref="PdfSearchOptions.Default"/> when null. <see cref="PdfSearchOptions.PageNumbers"/> is ignored.</param>
    /// <returns>The hits in reading order.</returns>
    /// <exception cref="ArgumentException">The query is empty, too long, or an invalid regular expression.</exception>
    /// <exception cref="PdfException">The page content cannot be read.</exception>
    /// <exception cref="System.Text.RegularExpressions.RegexMatchTimeoutException">A regular expression ran too long.</exception>
    public IReadOnlyList<PdfSearchHit> Search(string query, PdfSearchOptions? options = null)
    {
        options ??= PdfSearchOptions.Default;
        PdfSearchOptions.Validate(options, _document.Pages.Count);
        var prepared = SearchQuery.Create(query, options);
        var hits = PageTextSearcher.Search(GetText(), prepared);
        return [.. options.MaxHits is { } max ? hits.Take(max) : hits];
    }

    /// <summary>
    /// Converts a point from PDF user space to display coordinates: origin at the top-left of the visible page,
    /// Y growing downwards, rotation applied. Use it to draw highlights over a rendered page.
    /// </summary>
    /// <param name="point">A point in user space.</param>
    /// <returns>The point in display coordinates, in points.</returns>
    public PdfPoint ToDisplayPoint(PdfPoint point)
    {
        var x = point.X - CropBox.Left;
        var y = CropBox.Top - point.Y;
        return Rotation switch
        {
            90 => new PdfPoint(CropBox.Height - y, x),
            180 => new PdfPoint(CropBox.Width - x, CropBox.Height - y),
            270 => new PdfPoint(y, CropBox.Width - x),
            _ => new PdfPoint(x, y),
        };
    }

    /// <summary>Converts a rectangle from user space to display coordinates. See <see cref="ToDisplayPoint"/>.</summary>
    /// <param name="rectangle">A rectangle in user space.</param>
    /// <returns>The enclosing rectangle in display coordinates, where <see cref="PdfRectangle.Bottom"/> is the smaller Y.</returns>
    public PdfRectangle ToDisplayRectangle(PdfRectangle rectangle) => PdfRectangle.FromPoints(
    [
        ToDisplayPoint(new PdfPoint(rectangle.Left, rectangle.Bottom)),
        ToDisplayPoint(new PdfPoint(rectangle.Right, rectangle.Bottom)),
        ToDisplayPoint(new PdfPoint(rectangle.Right, rectangle.Top)),
        ToDisplayPoint(new PdfPoint(rectangle.Left, rectangle.Top)),
    ]);

    /// <summary>The page's link annotations, in order, with the web address or page each goes to; those added by
    /// <see cref="PdfDocument.AddLink(int, PdfRectangle, string)"/> included. Read again on each call.</summary>
    /// <exception cref="ObjectDisposedException">The document was disposed.</exception>
    public IReadOnlyList<PdfLink> Links
    {
        get
        {
            _document.ThrowIfDisposed();
            return _document.LinksOf(_node.Number);
        }
    }

    /// <summary>
    /// The images the page draws, in drawing order, those in form XObjects included; an image drawn twice is listed
    /// twice, with each placement. Inline images (<c>BI</c> … <c>EI</c>) are not listed. Read again on each call, from
    /// the document as opened.
    /// </summary>
    /// <returns>The images.</returns>
    /// <exception cref="PdfException">The page content cannot be read, or exceeds a limit of <see cref="PdfOpenOptions"/>.</exception>
    public IReadOnlyList<PdfPageImage> GetImages()
    {
        _document.ThrowIfDisposed();
        try
        {
            var budget = new PageBudget(_document.Options, CancellationToken.None);
            using var interpreter = new TextInterpreter(_document.Reader, _document.Fonts, _document.Options.MaxFormXObjectDepth, budget);
            interpreter.Run(ReadContent([], budget), _node.Resources);
            return [.. interpreter.Images.Select(placed =>
            {
                var m = placed.Ctm;
                var quad = new PdfQuad(m.Transform(0, 0), m.Transform(1, 0), m.Transform(1, 1), m.Transform(0, 1));
                return new PdfPageImage(_document.Reader, placed.Image, placed.Name, placed.Number, quad);
            })];
        }
        catch (Exception ex) when (ex is not (PdfException or OperationCanceledException or OutOfMemoryException))
        {
            throw new PdfParseException(string.Create(CultureInfo.InvariantCulture, $"Page {Number} could not be read: {ex.Message}"), ex);
        }
    }

    private PdfPageText ReadText(bool keep, CancellationToken cancellationToken)
    {
        try
        {
            var budget = new PageBudget(_document.Options, cancellationToken);
            var warnings = new List<string>();
            using var interpreter = new TextInterpreter(_document.Reader, _document.Fonts, _document.Options.MaxFormXObjectDepth, budget);
            interpreter.Run(ReadContent(warnings, budget), _node.Resources);
            var annotationOrder = interpreter.RunAnnotations(_node.Page.GetArray("Annots", _document.Reader), _node.Resources, out var annotationBoxes);
            return TextLayoutEngine.Build(Number, interpreter.Glyphs, interpreter.FontNames, [.. warnings, .. interpreter.Warnings], keep ? _document.RecordArena : null, annotationOrder, annotationBoxes);
        }
        catch (Exception ex) when (ex is not (PdfException or OperationCanceledException or OutOfMemoryException))
        {
            // Keep the documented contract: a malformed page surfaces as a PdfException, never as a runtime error.
            throw new PdfParseException(string.Create(CultureInfo.InvariantCulture, $"Page {Number} could not be read: {ex.Message}"), ex);
        }
    }

    private byte[] ReadContent(List<string> warnings, PageBudget budget)
    {
        var reader = _document.Reader;
        var parts = reader.Resolve(_node.Page.Get("Contents")) switch
        {
            PdfStream stream => [stream],
            PdfArray array => array.Select(reader.Resolve).OfType<PdfStream>().ToList(),
            _ => [],
        };
        if (parts.Count == 1)
        {
            // Read as it is, without a copy: the end of the data ends its last token, as the newline after each part does.
            return DecodePart(parts[0], warnings, budget) ?? [];
        }

        var content = new MemoryStream();
        foreach (var part in parts)
        {
            if (DecodePart(part, warnings, budget) is { } decoded)
            {
                content.Write(decoded);
                content.WriteByte((byte)'\n');
            }
        }

        return content.ToArray();
    }

    private byte[]? DecodePart(PdfStream part, List<string> warnings, PageBudget budget)
    {
        try
        {
            var decoded = _document.Reader.DecodeStream(part);
            budget.CountContentBytes(decoded.Length + 1);
            return decoded;
        }
        catch (PdfException ex) when (ex is PdfParseException or PdfUnsupportedFeatureException)
        {
            warnings.Add(string.Create(CultureInfo.InvariantCulture, $"Part of the page content could not be decoded: {ex.Message}"));
            return null;
        }
    }

    private static PdfRectangle? ToRectangle(PdfArray? array, PdfDocument document)
    {
        var values = array.ToNumbers(document.Reader);
        if (values is not { Length: 4 })
        {
            return null;
        }

        var rectangle = new PdfRectangle(Math.Min(values[0], values[2]), Math.Min(values[1], values[3]), Math.Max(values[0], values[2]), Math.Max(values[1], values[3]));
        return rectangle.Width > 0 && rectangle.Height > 0 ? rectangle : null;
    }
}
