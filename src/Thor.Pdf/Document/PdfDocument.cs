// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Runtime.CompilerServices;
using Thor.Pdf.Drawing;
using Thor.Pdf.Fonts;
using Thor.Pdf.Geometry;
using Thor.Pdf.Parsing;
using Thor.Pdf.Search;
using Thor.Pdf.Text;

namespace Thor.Pdf.Document;

/// <summary>
/// A PDF document opened for reading. The whole file is held in memory; pages and fonts are read on demand.
/// Instances are thread-safe: several pages may be read or searched in parallel, and the editing methods lock; the
/// editable objects they return are not thread-safe, so one thread at a time should change them.
/// </summary>
public sealed partial class PdfDocument : IDisposable
{
    private readonly Lazy<PageList> _pages;
    private volatile bool _disposed;
    private readonly object _editsSync = new();
    private EditedObjects? _edits;
    private PageEdits? _pageEdits;
    private bool _redacted;
    private PdfDocumentInfo? _info;

    private PdfDocument(PdfFileReader reader, PdfOpenOptions options)
    {
        Reader = reader;
        Options = options;
        RecordArena = options.CachePageText ? new GlyphRecordArena() : null;
        Fonts = new FontCache(reader);
        _pages = new Lazy<PageList>(() => new PageList(this, reader), LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <summary>The PDF version written in the file header, such as "1.7".</summary>
    public string Version => Reader.Version;

    /// <summary>True when the cross-reference table was damaged and Thor.Pdf rebuilt it by scanning the file.</summary>
    public bool WasRepaired => Reader.WasRecovered;

    /// <summary>
    /// What the author allows the user of an encrypted document to do; <see cref="PdfPermissions.All"/> when the
    /// document is not encrypted or was opened with its owner password. Thor.Pdf reports these permissions and does
    /// not enforce them.
    /// </summary>
    public PdfPermissions Permissions => Reader.Permissions;

    /// <summary>
    /// The pages of the document, in order. Each page is found when first asked for, so reading one page of a large file
    /// does not load the others. The count is the one the page tree declares. When the tree proves it wrong, the whole
    /// tree is walked and the count changes to the number of pages actually found.
    /// </summary>
    /// <remarks>
    /// To read pages on several threads, take <c>Pages.ToArray()</c> first and read the array, with
    /// <see cref="Parallel.For(int, int, Action{int})"/> or <see cref="Parallel.ForEach{TSource}(IEnumerable{TSource}, Action{TSource})"/>.
    /// An array is split into ranges, one per thread. This list is lazy: <c>Parallel.ForEach</c> takes its pages one at a time
    /// from a shared enumerator, which was up to 30 % slower on a document of 2,000 small pages. <c>ToArray</c> enumerates
    /// the list, so it finds every page even in a tree whose counts are wrong; size anything by the array, not by an earlier
    /// <see cref="IReadOnlyCollection{T}.Count"/>.
    /// </remarks>
    /// <exception cref="PdfException">The page tree cannot be read. Reading a page, or the count, can raise it too, when the tree must then be walked.</exception>
    public IReadOnlyList<PdfPage> Pages
    {
        get
        {
            ThrowIfDisposed();
            if (Volatile.Read(ref _pageEdits) is { } edited)
            {
                lock (_editsSync)
                {
                    return edited.Pages;
                }
            }

            return _pages.Value;
        }
    }

    internal PdfFileReader Reader { get; }

    /// <summary>The lock that page operations and metadata changes take.</summary>
    internal object EditSync => _editsSync;

    /// <summary>For each page object whose content a canvas wrapped in q ... Q: the stream holding that q. Under the edit lock.</summary>
    internal Dictionary<int, Model.PdfReference> WrappedContents { get; } = [];

    /// <summary>The objects added for images and fonts drawn in this document, so that each is added once. Under the edit lock.</summary>
    private readonly Dictionary<object, Model.PdfReference> _drawn = [];

    /// <summary>The object of <paramref name="image"/> in this document, added on first use.</summary>
    internal Model.PdfReference ImageObject(Drawing.PdfImage image)
    {
        if (image.Space is { } space)
        {
            RequireColor(space, nameof(image));
        }
        return DrawnObject(image, image.AddTo);
    }

    /// <summary>The font dictionary of <paramref name="font"/> in this document, added on first use.</summary>
    internal Model.PdfReference FontObject(Drawing.PdfStandardFont font)
    {
        if (Conformance != PdfConformance.None)
        {
            // The message is built only when it is thrown: this runs for every text drawn.
            RequireAllowed(true, $"{font.Name} is a standard font, which is not embedded; draw with a PdfEmbeddedFont", nameof(font));
        }
        return DrawnObject(font, font.AddTo);
    }

    /// <summary>The objects of each embedded font drawn in this document. Under the edit lock.</summary>
    private readonly Dictionary<Drawing.PdfEmbeddedFont, Drawing.EmbeddedFontObjects> _embeddedFonts = [];

    /// <summary>
    /// The Type 0 font of <paramref name="font"/> in this document, its <c>Identity-V</c> one when <paramref name="vertical"/>,
    /// noting the glyphs of <paramref name="text"/> as drawn with it.
    /// </summary>
    internal Model.PdfReference EmbeddedFontObject(Drawing.PdfEmbeddedFont font, string text, bool vertical = false)
    {
        lock (_editsSync)
        {
            if (!_embeddedFonts.TryGetValue(font, out var objects))
            {
                objects = new(font, AddObject(new Model.PdfDictionary()));
                _embeddedFonts[font] = objects;
            }

            objects.Use(text, vertical);
            return vertical ? objects.VerticalReference(this) : objects.Reference;
        }
    }

    private Model.PdfReference DrawnObject(object key, Func<PdfDocument, Model.PdfReference> add)
    {
        lock (_editsSync)
        {
            if (!_drawn.TryGetValue(key, out var reference))
            {
                reference = add(this);
                _drawn[key] = reference;
            }

            return reference;
        }
    }

    internal FontCache Fonts { get; }

    internal PdfOpenOptions Options { get; }

    /// <summary>Where the pages the cache keeps take their glyph records; null without the cache.</summary>
    internal GlyphRecordArena? RecordArena { get; }

    /// <summary>Opens a PDF file.</summary>
    /// <param name="path">Path of the file.</param>
    /// <param name="options">Safety limits; <see cref="PdfOpenOptions.Default"/> when null.</param>
    /// <returns>The opened document.</returns>
    /// <exception cref="IOException">The file cannot be read.</exception>
    /// <exception cref="PdfParseException">The file is not a readable PDF.</exception>
    /// <exception cref="PdfEncryptedDocumentException">
    /// The document is encrypted and <see cref="PdfOpenOptions.Password"/> is missing or wrong, or its encryption is not supported.
    /// </exception>
    public static PdfDocument Open(string path, PdfOpenOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        return Open(File.ReadAllBytes(path), options);
    }

    /// <summary>Opens a PDF from a stream, which is read to its end.</summary>
    /// <param name="stream">A readable stream.</param>
    /// <param name="options">Safety limits; <see cref="PdfOpenOptions.Default"/> when null.</param>
    /// <returns>The opened document.</returns>
    /// <exception cref="PdfParseException">The data is not a readable PDF.</exception>
    /// <exception cref="PdfEncryptedDocumentException">
    /// The document is encrypted and <see cref="PdfOpenOptions.Password"/> is missing or wrong, or its encryption is not supported.
    /// </exception>
    public static PdfDocument Open(Stream stream, PdfOpenOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        return Open(ReadToEnd(stream), options);
    }

    /// <summary>Opens a PDF held in memory. The data must not change while the document is in use.</summary>
    /// <param name="data">The bytes of the PDF file.</param>
    /// <param name="options">Safety limits; <see cref="PdfOpenOptions.Default"/> when null.</param>
    /// <returns>The opened document.</returns>
    /// <exception cref="PdfParseException">The data is not a readable PDF.</exception>
    /// <exception cref="PdfEncryptedDocumentException">
    /// The document is encrypted and <see cref="PdfOpenOptions.Password"/> is missing or wrong, or its encryption is not supported.
    /// </exception>
    public static PdfDocument Open(ReadOnlyMemory<byte> data, PdfOpenOptions? options = null)
    {
        options ??= PdfOpenOptions.Default;
        options.Validate();
        return new PdfDocument(PdfFileReader.Open(data, options), options);
    }

    /// <summary>Opens a PDF file, reading it asynchronously.</summary>
    /// <param name="path">Path of the file.</param>
    /// <param name="options">Safety limits; <see cref="PdfOpenOptions.Default"/> when null.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The opened document.</returns>
    /// <exception cref="IOException">The file cannot be read.</exception>
    /// <exception cref="PdfParseException">The file is not a readable PDF.</exception>
    /// <exception cref="PdfEncryptedDocumentException">
    /// The document is encrypted and <see cref="PdfOpenOptions.Password"/> is missing or wrong, or its encryption is not supported.
    /// </exception>
    public static async Task<PdfDocument> OpenAsync(string path, PdfOpenOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        var data = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        return Open(data, options);
    }

    /// <summary>Opens a PDF from a stream, reading it asynchronously to its end.</summary>
    /// <param name="stream">A readable stream.</param>
    /// <param name="options">Safety limits; <see cref="PdfOpenOptions.Default"/> when null.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The opened document.</returns>
    /// <exception cref="PdfParseException">The data is not a readable PDF.</exception>
    /// <exception cref="PdfEncryptedDocumentException">
    /// The document is encrypted and <see cref="PdfOpenOptions.Password"/> is missing or wrong, or its encryption is not supported.
    /// </exception>
    public static async Task<PdfDocument> OpenAsync(Stream stream, PdfOpenOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        return Open(await ReadToEndAsync(stream, cancellationToken).ConfigureAwait(false), options);
    }

    /// <summary>
    /// Reads what is left of a stream. A seekable stream is read straight into an array of its remaining length, instead
    /// of the growing buffer and final copy of a <see cref="MemoryStream"/>, which allocate two to three times the file.
    /// </summary>
    internal static byte[] ReadToEnd(Stream stream)
    {
        using var copy = new MemoryStream();
        if (RemainingLength(stream) is { } length)
        {
            // shortcut: a stream that claims far more than it holds makes this array that large, upgrade if such streams show up.
            var data = new byte[length];
            var read = stream.ReadAtLeast(data, length, throwOnEndOfStream: false);
            var next = read < length ? -1 : stream.ReadByte();
            if (next < 0)
            {
                return read < length ? data[..read] : data;
            }

            // The stream holds more than its length said: the rest is read as from an unseekable stream.
            copy.Write(data);
            copy.WriteByte((byte)next);
        }

        stream.CopyTo(copy);
        return copy.ToArray();
    }

    /// <summary>The same as <see cref="ReadToEnd"/>, reading asynchronously.</summary>
    internal static async Task<byte[]> ReadToEndAsync(Stream stream, CancellationToken cancellationToken)
    {
        using var copy = new MemoryStream();
        if (RemainingLength(stream) is { } length)
        {
            var data = new byte[length];
            var read = await stream.ReadAtLeastAsync(data, length, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
            var next = new byte[1];
            if (read < length || await stream.ReadAsync(next, cancellationToken).ConfigureAwait(false) == 0)
            {
                return read < length ? data[..read] : data;
            }

            copy.Write(data);
            copy.Write(next);
        }

        await stream.CopyToAsync(copy, cancellationToken).ConfigureAwait(false);
        return copy.ToArray();
    }

    /// <returns>What is left to read of a seekable stream, or null when the stream cannot tell or an array cannot hold it.</returns>
    private static int? RemainingLength(Stream stream)
    {
        if (!stream.CanSeek)
        {
            return null;
        }

        var length = Math.Max(0, stream.Length - stream.Position);
        return length <= Array.MaxLength ? (int)length : null;
    }

    /// <summary>
    /// Reads the text of every page. Pages are separated by a form feed ('\f'). A page not read before is not kept in
    /// the page cache: a single pass over the whole document is faster without it.
    /// </summary>
    /// <returns>The document text.</returns>
    /// <exception cref="PdfException">A page cannot be read.</exception>
    public string ExtractText() => string.Join('\f', Pages.Select(page => page.GetText(CancellationToken.None, keep: false).Text));

    /// <summary>Searches the document page by page. Hits are produced as each page is read.</summary>
    /// <param name="query">The text, or regular expression, to find.</param>
    /// <param name="options">How to match; <see cref="PdfSearchOptions.Default"/> when null.</param>
    /// <returns>The hits in page order, then in reading order.</returns>
    /// <exception cref="ArgumentException">The query or the options are invalid. Raised before any page is read.</exception>
    /// <exception cref="PdfException">A page cannot be read and <see cref="PdfSearchOptions.OnPageError"/> is null.</exception>
    /// <exception cref="System.Text.RegularExpressions.RegexMatchTimeoutException">A regular expression ran too long.</exception>
    public IEnumerable<PdfSearchHit> Search(string query, PdfSearchOptions? options = null)
    {
        var prepared = Prepare(query, options);
        return SearchCore(prepared);
    }

    /// <summary>Searches the document page by page, reading each page on the thread pool.</summary>
    /// <param name="query">The text, or regular expression, to find.</param>
    /// <param name="options">How to match; <see cref="PdfSearchOptions.Default"/> when null.</param>
    /// <param name="cancellationToken">Stops the search between pages.</param>
    /// <returns>The hits in page order, then in reading order.</returns>
    /// <exception cref="ArgumentException">The query or the options are invalid. Raised before any page is read.</exception>
    /// <exception cref="PdfException">A page cannot be read and <see cref="PdfSearchOptions.OnPageError"/> is null.</exception>
    /// <exception cref="OperationCanceledException">The search was cancelled.</exception>
    public IAsyncEnumerable<PdfSearchHit> SearchAsync(string query, PdfSearchOptions? options = null, CancellationToken cancellationToken = default)
    {
        var prepared = Prepare(query, options);
        return SearchCoreAsync(prepared, cancellationToken);
    }

    /// <summary>
    /// The document catalog (ISO 32000-1, 7.7.2), editable: see <see cref="GetObject"/>.
    /// </summary>
    /// <exception cref="ObjectDisposedException">The document was disposed.</exception>
    public Model.PdfDictionary Catalog
    {
        get
        {
            var edits = Edits;
            return edits.Get(edits.RootNumber) as Model.PdfDictionary
                ?? throw new InvalidOperationException("The catalog was replaced by an object that is not a dictionary.");
        }
    }

    /// <summary>
    /// The indirect object <paramref name="reference"/> points to, as an editable copy made on first access: the same
    /// instance is returned on every call, and what is changed in it is what <see cref="Save(Stream, PdfSaveOptions?)"/> writes.
    /// Pages and text keep showing the document as it was opened. The generation number is not checked, as when reading.
    /// </summary>
    /// <param name="reference">The reference.</param>
    /// <returns>The object, or <see cref="Model.PdfNull.Instance"/> when there is none.</returns>
    /// <exception cref="PdfException">The object cannot be read.</exception>
    /// <exception cref="ObjectDisposedException">The document was disposed.</exception>
    public Model.PdfObject GetObject(Model.PdfReference reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        FlushEmbeddedFonts(reference.Number);
        return Edits.Get(reference.Number);
    }

    /// <summary>Follows references, through <see cref="GetObject"/>, to the object they point to.</summary>
    /// <param name="value">An object, a reference, or null.</param>
    /// <returns>The object; <see cref="Model.PdfNull.Instance"/> for null, a missing object, or a chain of more than 32 references.</returns>
    /// <exception cref="PdfException">An object cannot be read.</exception>
    /// <exception cref="ObjectDisposedException">The document was disposed.</exception>
    public Model.PdfObject Resolve(Model.PdfObject? value)
    {
        for (var i = 0; i < 32 && value is Model.PdfReference reference; i++)
        {
            value = GetObject(reference);
        }

        return value is null or Model.PdfReference ? Model.PdfNull.Instance : value;
    }

    /// <summary>Adds a new indirect object. It is saved only if something saved refers to it.</summary>
    /// <param name="value">The object.</param>
    /// <returns>The reference to put where the object is used.</returns>
    /// <exception cref="ObjectDisposedException">The document was disposed.</exception>
    public Model.PdfReference AddObject(Model.PdfObject value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return Edits.Add(value);
    }

    /// <summary>Replaces the whole indirect object <paramref name="reference"/> points to.</summary>
    /// <param name="reference">A reference to an object of the document, or to one added.</param>
    /// <param name="value">The new object.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="reference"/> is to no object of the document.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="reference"/> is to the encryption dictionary.</exception>
    /// <exception cref="ObjectDisposedException">The document was disposed.</exception>
    public void SetObject(Model.PdfReference reference, Model.PdfObject value)
    {
        ArgumentNullException.ThrowIfNull(reference);
        ArgumentNullException.ThrowIfNull(value);
        Edits.Set(reference.Number, value);
    }

    /// <summary>
    /// The document information, read from the /Info dictionary or else from the XMP packet, and written to both:
    /// see <see cref="PdfDocumentInfo"/>. The same instance on every call.
    /// </summary>
    /// <exception cref="ObjectDisposedException">The document was disposed.</exception>
    public PdfDocumentInfo Info
    {
        get
        {
            ThrowIfDisposed();
            return LazyInitializer.EnsureInitialized(ref _info, () => new PdfDocumentInfo(this));
        }
    }

    /// <summary>The XMP packet of the catalog's /Metadata stream (ISO 32000-1, 14.3.2), decoded, as edited.</summary>
    /// <returns>The packet's bytes; null when the catalog has no metadata stream.</returns>
    /// <exception cref="PdfException">The stream cannot be decoded.</exception>
    /// <exception cref="InvalidOperationException">The catalog was replaced by an object that is not a dictionary.</exception>
    /// <exception cref="ObjectDisposedException">The document was disposed.</exception>
    public byte[]? GetXmpMetadata()
    {
        lock (_editsSync)
        {
            return Resolve(Catalog["Metadata"]) is Model.PdfStream stream ? stream.GetData() : null;
        }
    }

    /// <summary>
    /// Replaces the XMP packet of the catalog with a new uncompressed /Metadata stream, or removes it. The document
    /// information dictionary is not changed: set <see cref="Info"/> to keep both in step. In a PDF/A-2b document the
    /// PDF/A identification (<c>pdfaid:part</c> 2, <c>pdfaid:conformance</c> B) is written into the packet.
    /// </summary>
    /// <param name="packet">The packet, well-formed XML without DTD; null to remove the metadata stream.</param>
    /// <exception cref="ArgumentException">
    /// <paramref name="packet"/> is not well-formed XML, or has a DTD; or the document is PDF/A-2b and the packet has no
    /// <c>rdf:RDF</c> element to hold its identification.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The catalog was replaced by an object that is not a dictionary, or the document is PDF/A-2b and
    /// <paramref name="packet"/> is null: such a document keeps its packet.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The document was disposed.</exception>
    public void SetXmpMetadata(byte[]? packet)
    {
        ThrowIfDisposed();
        if (packet is not null && XmpPacket.Load(packet) is null)
        {
            throw new ArgumentException("The XMP packet is not well-formed XML, or has a DTD.", nameof(packet));
        }

        if (packet is null && Conformance != PdfConformance.None)
        {
            throw new InvalidOperationException("A PDF/A document keeps its XMP packet, which holds its identification.");
        }

        packet = packet is null ? null : WithIdentification(packet);

        lock (_editsSync)
        {
            if (packet is null)
            {
                Catalog.Remove("Metadata");
                return;
            }

            var stream = new Model.PdfStream();
            stream.Dictionary["Type"] = new Model.PdfName("Metadata");
            stream.Dictionary["Subtype"] = new Model.PdfName("XML");
            stream.SetData(packet, compress: false);
            Catalog["Metadata"] = AddObject(stream);
        }
    }

    /// <summary>Creates an empty document, PDF 1.7, with a catalog and no page, to add pages to.</summary>
    /// <returns>The new document.</returns>
    public static PdfDocument Create()
    {
        var text = new System.Text.StringBuilder("%PDF-1.7\n");
        var first = text.Length;
        text.Append("1 0 obj\n<</Type /Catalog /Pages 2 0 R>>\nendobj\n");
        var second = text.Length;
        text.Append("2 0 obj\n<</Type /Pages /Kids [] /Count 0>>\nendobj\n");
        var xref = text.Length;
        text.Append(System.Globalization.CultureInfo.InvariantCulture,
            $"xref\n0 3\n0000000000 65535 f \n{first:D10} 00000 n \n{second:D10} 00000 n \ntrailer\n<</Size 3 /Root 1 0 R>>\nstartxref\n{xref}\n%%EOF\n");
        return Open(System.Text.Encoding.ASCII.GetBytes(text.ToString()));
    }

    /// <summary>
    /// Adds <paramref name="page"/> at the end; see <see cref="InsertPage"/>.
    /// </summary>
    /// <param name="page">A page of this document or of another one.</param>
    /// <exception cref="ObjectDisposedException">The document was disposed.</exception>
    public void AddPage(PdfPage page)
    {
        ArgumentNullException.ThrowIfNull(page);
        lock (_editsSync)
        {
            InsertPage(PageEditsLocked().Count, page);
        }
    }

    /// <summary>
    /// Inserts <paramref name="page"/> before the page at <paramref name="index"/>. A page of another document is copied
    /// in, with the attributes it inherits, its resources and annotations, and every object they reach, each copied once
    /// however many pages share it; links to pages of that document that are not added are written as null, links to
    /// pages added later follow them. The form fields of its widgets join this document's form, a root field whose name
    /// is taken renamed with <c>_2</c>, <c>_3</c>…; when the document is saved, the bookmarks of that document that point
    /// to pages added here (or hold such bookmarks) are appended after this document's own, named destinations made
    /// explicit. A page of this document that is already in it is copied as a second page.
    /// <see cref="Pages"/> shows the change at once; each page is read from the document it comes from, which must stay
    /// open while its pages are read here.
    /// </summary>
    /// <param name="index">The place of the new page, from 0 to the number of pages.</param>
    /// <param name="page">A page of this document or of another one.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is out of range.</exception>
    /// <exception cref="PdfException">The page tree, or an object of the page, cannot be read.</exception>
    /// <exception cref="ObjectDisposedException">This document, or the page's own, was disposed.</exception>
    public void InsertPage(int index, PdfPage page)
    {
        ArgumentNullException.ThrowIfNull(page);
        page.Document.ThrowIfDisposed();
        lock (_editsSync)
        {
            PageEditsLocked().Insert(index, page);
        }
    }

    /// <summary>
    /// Removes the page at <paramref name="index"/>. When the document is saved, whatever still refers to it, such as a
    /// link or a bookmark, refers to null.
    /// </summary>
    /// <param name="index">The page's place, from 0.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is out of range.</exception>
    /// <exception cref="ObjectDisposedException">The document was disposed.</exception>
    public void RemovePage(int index)
    {
        lock (_editsSync)
        {
            PageEditsLocked().RemoveAt(index);
        }
    }

    /// <summary>Moves the page at <paramref name="from"/> so that it ends up at <paramref name="to"/>.</summary>
    /// <param name="from">The page's place, from 0.</param>
    /// <param name="to">Its new place, from 0.</param>
    /// <exception cref="ArgumentOutOfRangeException">A place is out of range.</exception>
    /// <exception cref="ObjectDisposedException">The document was disposed.</exception>
    public void MovePage(int from, int to)
    {
        lock (_editsSync)
        {
            PageEditsLocked().Move(from, to);
        }
    }

    /// <summary>Sets the clockwise rotation of the page at <paramref name="index"/> (its /Rotate).</summary>
    /// <param name="index">The page's place, from 0.</param>
    /// <param name="rotation">A multiple of 90 degrees, negative ones included: -90 is 270.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is out of range, or <paramref name="rotation"/> is no quarter turn.</exception>
    /// <exception cref="ObjectDisposedException">The document was disposed.</exception>
    public void SetPageRotation(int index, int rotation)
    {
        lock (_editsSync)
        {
            PageEditsLocked().SetRotation(index, rotation);
        }
    }

    /// <summary>
    /// Adds a page with nothing on it at the end, its media box from (0, 0) to (<paramref name="width"/>,
    /// <paramref name="height"/>), to draw on with <see cref="DrawOnPage"/>.
    /// </summary>
    /// <param name="width">The width in points (1/72 inch), from 3 to 14,400: the page sizes readers must take, from the
    /// implementation limits of ISO 32000-1, Annex C.</param>
    /// <param name="height">The height in points, from 3 to 14,400.</param>
    /// <returns>The new page's place, from 0, to pass to <see cref="DrawOnPage"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException">A size is outside 3 to 14,400.</exception>
    /// <exception cref="ObjectDisposedException">The document was disposed.</exception>
    public int AddBlankPage(double width, double height)
    {
        if (width is not (>= 3 and <= 14400))
        {
            throw new ArgumentOutOfRangeException(nameof(width), width, "A page is from 3 to 14,400 points wide.");
        }

        if (height is not (>= 3 and <= 14400))
        {
            throw new ArgumentOutOfRangeException(nameof(height), height, "A page is from 3 to 14,400 points high.");
        }

        lock (_editsSync)
        {
            var pages = PageEditsLocked();
            pages.AddBlank(width, height);
            return pages.Count - 1;
        }
    }

    /// <summary>
    /// A canvas to draw on the page at <paramref name="index"/>, over what it shows; the drawing is added to the page
    /// when the canvas is disposed, the graphics states it needs at once. One canvas for all that is drawn at a time is
    /// meant: each one adds a content stream. See <see cref="PdfCanvas"/>.
    /// </summary>
    /// <param name="index">The page's place, from 0.</param>
    /// <returns>The canvas.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is out of range.</exception>
    /// <exception cref="ObjectDisposedException">The document was disposed.</exception>
    public PdfCanvas DrawOnPage(int index)
    {
        lock (_editsSync)
        {
            return new PdfCanvas(this, PageEditsLocked().NumberAt(index));
        }
    }

    /// <summary>
    /// Redacts the page at <paramref name="index"/>: what lies under <paramref name="areas"/> is removed from the file,
    /// not covered, then the areas are painted black. See <see cref="Redact(int, IReadOnlyList{PdfRectangle}, PdfColor?)"/>.
    /// </summary>
    /// <param name="index">The page's place, from 0.</param>
    /// <param name="areas">The areas, in the page's user space, as <see cref="PdfTextGlyph.Bounds"/> and <see cref="PdfSearchHit.Rectangles"/> give them.</param>
    /// <exception cref="ArgumentException"><paramref name="areas"/> is empty, or holds an area that is not finite or has no width or height.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is out of range.</exception>
    /// <exception cref="PdfException">The page content, or a font it uses, cannot be read: nothing under the areas could be found.</exception>
    /// <exception cref="ObjectDisposedException">The document was disposed.</exception>
    public void Redact(int index, IReadOnlyList<PdfRectangle> areas) => Redact(index, areas, PdfColor.Gray(0));

    /// <summary>
    /// Redacts the page at <paramref name="index"/>: what lies under <paramref name="areas"/> is removed from the file,
    /// not covered. Glyphs whose box (as text extraction gives it) overlaps an area leave their strings, the rest of
    /// each line keeping its place. Images lose the pixels under the areas, their masks too; an image that cannot be
    /// decoded here (JPEG, JPEG 2000, JBIG2, CCITT) and an inline image go whole. Subpaths reaching into an area go,
    /// a filled rectangle being cut around it; clipping paths stay. Form XObjects drawn there are rewritten as copies,
    /// and XObjects no longer drawn leave the page's resources, and those of other pages that list them without
    /// drawing them. Annotations over an area are removed, a widget with its whole form field; the page thumbnail
    /// goes; marked content that held removed content loses its replacement texts (/ActualText, /Alt, /E). Then the
    /// areas are painted with <paramref name="fill"/>.
    /// </summary>
    /// <remarks>
    /// The removal is in the saved file only when it is saved whole: an incremental update is refused from then on,
    /// since the earlier bytes of the file would still hold the content. Pages read from this document keep showing it
    /// as it was opened; open the saved file to check the result. Left in the file: the structure tree (its /Alt and
    /// /ActualText), bookmarks, metadata and embedded font programs, which may hold the glyphs of the removed text.
    /// </remarks>
    /// <param name="index">The page's place, from 0.</param>
    /// <param name="areas">The areas, in the page's user space, as <see cref="PdfTextGlyph.Bounds"/> and <see cref="PdfSearchHit.Rectangles"/> give them.</param>
    /// <param name="fill">The colour painted over the areas; null to paint nothing.</param>
    /// <exception cref="ArgumentException">
    /// <paramref name="areas"/> is empty, or holds an area that is not finite or has no width or height; or the document
    /// is PDF/A-2b and <paramref name="fill"/> is a CMYK colour.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is out of range.</exception>
    /// <exception cref="PdfException">The page content, or a font it uses, cannot be read: nothing under the areas could be found.</exception>
    /// <exception cref="ObjectDisposedException">The document was disposed.</exception>
    public void Redact(int index, IReadOnlyList<PdfRectangle> areas, PdfColor? fill)
    {
        ArgumentNullException.ThrowIfNull(areas);
        if (fill is { } paint)
        {
            RequireColor(paint.Space, nameof(fill));
        }
        if (areas.Count == 0)
        {
            throw new ArgumentException("At least one area is needed.", nameof(areas));
        }

        foreach (var area in areas)
        {
            if (!double.IsFinite(area.Left) || !double.IsFinite(area.Bottom) || !double.IsFinite(area.Right) || !double.IsFinite(area.Top)
                || !(area.Width > 0) || !(area.Height > 0))
            {
                throw new ArgumentException("An area is finite, with a width and a height.", nameof(areas));
            }
        }

        lock (_editsSync)
        {
            var number = PageEditsLocked().NumberAt(index);
            _redacted = true; // Before any change: a redaction stopped half way must not be saved as an update either.
            Redaction.PageRedactor.Redact(this, number, [.. areas], fill);
        }
    }

    /// <summary>
    /// The interactive form (AcroForm, ISO 32000-1, 12.7): its fields, to read, fill and flatten. Without a form, it has
    /// no fields. See <see cref="Forms.PdfForm"/>.
    /// </summary>
    /// <exception cref="ObjectDisposedException">The document was disposed.</exception>
    public Forms.PdfForm Form
    {
        get
        {
            ThrowIfDisposed();
            return new Forms.PdfForm(this);
        }
    }

    /// <summary>
    /// Draws every annotation that is not a link or a form field (free text, stamps, ink, highlights, notes...) on its
    /// page as its normal appearance (<c>/AP /N</c>) shows it, placed in its rectangle, then removes it: what it showed
    /// becomes page content that can no longer be changed. An annotation that is hidden, or has no appearance (a pop-up
    /// window), is removed without being drawn. Links are kept; form fields are left to <see cref="Forms.PdfForm.Flatten"/>.
    /// The drawing goes on the pages as <see cref="DrawOnPage"/> adds it.
    /// </summary>
    /// <exception cref="PdfException">An object of a page cannot be read.</exception>
    /// <exception cref="ObjectDisposedException">The document was disposed.</exception>
    public void FlattenAnnotations()
    {
        ThrowIfDisposed();
        new Forms.PdfForm(this).FlattenAnnotations();
    }

    /// <summary>The object numbers of the pages, in order, edits included.</summary>
    internal int[] PageObjectNumbers()
    {
        lock (_editsSync)
        {
            // Pages as read, while they are distinct objects: making page edits would rewrite the page tree on save,
            // which a later update of a signed file must not do.
            if (_pageEdits is null && _pages.Value.ToArray().Select(page => page.Node.Number).ToArray() is var read
                && read.All(number => number > 0) && read.Distinct().Count() == read.Length)
            {
                return read;
            }

            var pages = PageEditsLocked();
            return [.. Enumerable.Range(0, pages.Count).Select(pages.NumberAt)];
        }
    }

    /// <summary>
    /// Writes the document as a whole new file: the objects reached from its catalog and its document information,
    /// edits included, numbered again, with a classic cross-reference table, or in object streams with a
    /// cross-reference stream when <paramref name="options"/> asks for it, or by default when the opened file had
    /// object streams (<see cref="PdfSaveOptions.ObjectStreams"/>). Earlier versions of an updated file,
    /// objects nothing points to, and the damage of a repaired file are left out; an object that cannot be read is
    /// written as null. An encrypted document stays encrypted, with the same passwords and permissions, unless
    /// <see cref="PdfSaveOptions.Encryption"/> or <see cref="PdfSaveOptions.RemoveEncryption"/> says otherwise. The second part
    /// of /ID is made from the new content (for a document encrypted with AES, whose strings and streams get new random IVs,
    /// it changes on every save). The new file is not linearized, and digital signatures, which cover the
    /// original bytes, no longer verify. With <see cref="PdfSaveOptions.Incremental"/>, the opened file's bytes are written
    /// unchanged instead, followed by an update holding only what changed, under the objects' own numbers.
    /// </summary>
    /// <param name="stream">A writable stream; the file is written from its current position. It is neither flushed
    /// nor closed, and a failed save may leave part of a file in it.</param>
    /// <param name="options">How the file is written; null for <see cref="PdfSaveOptions.Default"/>.</param>
    /// <exception cref="InvalidOperationException">
    /// An edited object that is saved contains itself, is nested deeper than 256 levels, expands to more than four
    /// million objects, or holds a stream other than at its top; or the catalog is no longer a dictionary; or an
    /// incremental update is asked of a file repaired when it was opened or with bytes before its header; or the
    /// encryption is changed or removed without the owner password, or a PDF/A document is encrypted. Nothing is written then.
    /// </exception>
    /// <exception cref="ArgumentException"><paramref name="options"/> asks for an incremental update with object streams
    /// or with a change of encryption, or both to encrypt and to remove the encryption.</exception>
    /// <exception cref="ObjectDisposedException">The document was disposed.</exception>
    public void Save(Stream stream, PdfSaveOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ThrowIfDisposed();
        WriteTo(stream, options ?? PdfSaveOptions.Default);
    }

    /// <summary>
    /// Writes the document to a file, as <see cref="Save(Stream, PdfSaveOptions?)"/> does. The file is written beside the target first,
    /// then moved over it, so a failed save never leaves a damaged file; the opened file itself may be the target.
    /// </summary>
    /// <param name="path">Path of the file to create or replace.</param>
    /// <param name="options">How the file is written; null for <see cref="PdfSaveOptions.Default"/>.</param>
    /// <exception cref="IOException">The file cannot be written.</exception>
    /// <exception cref="InvalidOperationException">An edited object cannot be written; see <see cref="Save(Stream, PdfSaveOptions?)"/>.</exception>
    /// <exception cref="ObjectDisposedException">The document was disposed.</exception>
    public void Save(string path, PdfSaveOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ThrowIfDisposed();
        var full = Path.GetFullPath(path);
        var temporary = Path.Combine(Path.GetDirectoryName(full)!, $".{Path.GetFileName(full)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
            {
                WriteTo(file, options ?? PdfSaveOptions.Default);
                file.Flush(flushToDisk: true);
            }

            File.Move(temporary, full, overwrite: true);
        }
        finally
        {
            try
            {
                File.Delete(temporary);
            }
            catch (IOException)
            {
                // A leftover temporary file must not hide why the save failed.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>Releases the document. Pages can no longer be read afterwards.</summary>
    public void Dispose() => _disposed = true;

    internal void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    /// <summary>The edits, made on first use so that a document only read pays nothing.</summary>
    internal EditedObjects Edits
    {
        get
        {
            ThrowIfDisposed();
            if (Volatile.Read(ref _edits) is { } edits)
            {
                return edits;
            }

            lock (_editsSync)
            {
                return _edits ??= new EditedObjects(Reader);
            }
        }
    }

    /// <summary>The page numbered <paramref name="number"/> from 1, or null; through the page edits once there are some.</summary>
    private PdfPage? FindPage(int number)
    {
        if (Volatile.Read(ref _pageEdits) is null)
        {
            return _pages.Value.Find(number - 1);
        }

        var pages = Pages;
        return number >= 1 && number <= pages.Count ? pages[number - 1] : null;
    }

    /// <summary>The page edits, made on first use from the pages as read; the caller holds the edit lock.</summary>
    private PageEdits PageEditsLocked()
    {
        ThrowIfDisposed();
        if (_pageEdits is null)
        {
            var edits = Edits;
            Volatile.Write(ref _pageEdits, new PageEdits(this, edits, _pages.Value.ToArray()));
        }

        return _pageEdits!;
    }

    /// <summary>Object <paramref name="number"/> as edited here, or as read; null when it cannot be read. Pages copied elsewhere use it.</summary>
    internal Objects.PdfObject ReadForCopy(int number)
    {
        FlushEmbeddedFonts(number);
        try
        {
            return Volatile.Read(ref _edits) is { } edits ? edits.GetInternal(number) : Reader.GetObject(number);
        }
        catch (PdfParseException)
        {
            return Objects.PdfNull.Instance;
        }
    }

    private void WriteTo(Stream stream, PdfSaveOptions options)
    {
        // One lock over the fonts and the writing: text drawn in between would use glyphs missing from the subsets.
        lock (_editsSync)
        {
            var encryption = EncryptionToWrite(options);
            if (options.Linearize && (options.Incremental || encryption is { Encryptor: not null } || (encryption is null && Reader.Decryptor is not null)))
            {
                throw new ArgumentException("A linearized file is written whole and in clear: Linearize cannot be combined with Incremental or with encryption.", nameof(options));
            }

            var objectStreams = !options.Linearize && !options.Incremental && (options.ObjectStreams == PdfObjectStreams.Always || (options.ObjectStreams == PdfObjectStreams.AsOpened && Reader.HasObjectStreams));
            FlushEmbeddedFonts(number: null);
            if (options.Incremental)
            {
                WriteIncremental(stream, options);
            }
            else if (Volatile.Read(ref _edits) is { } edits)
            {
                var dropped = _pageEdits?.Apply() ?? [];
                edits.Write(dropped, edited => Writing.DocumentWriter.Write(Reader, edited, edits.RootNumber, edits.InfoNumber, stream, objectStreams, CompressionLevel, encryption, options.CompressStreams, options.Linearize));
            }
            else
            {
                Writing.DocumentWriter.Write(Reader, edited: null, rootNumber: null, infoNumber: null, stream, objectStreams, CompressionLevel, encryption, options.CompressStreams, options.Linearize);
            }
        }
    }

    /// <summary>
    /// Writes the objects of the embedded fonts from the glyphs drawn so far: all of them when <paramref name="number"/>
    /// is null (saving), else only the font that object <paramref name="number"/> belongs to, so that
    /// reading a font object never shows a placeholder.
    /// </summary>
    private void FlushEmbeddedFonts(int? number)
    {
        lock (_editsSync)
        {
            foreach (var objects in _embeddedFonts.Values)
            {
                if (number is null || objects.Owns(number.Value))
                {
                    objects.Write(this);
                }
            }
        }
    }

    /// <summary>The encryption that <paramref name="options"/> asks to write instead of the one read; null to keep it.</summary>
    private Security.NewEncryption? EncryptionToWrite(PdfSaveOptions options)
    {
        if (options.Encryption is null && !options.RemoveEncryption)
        {
            return null;
        }

        if (options.Encryption is not null && options.RemoveEncryption)
        {
            throw new ArgumentException("A save cannot both encrypt the document and remove its encryption.", nameof(options));
        }

        if (options.Incremental)
        {
            throw new ArgumentException("An incremental update keeps the encryption of the file it extends: save the document whole to change it.", nameof(options));
        }

        if (Reader.IsEncrypted && Permissions != PdfPermissions.All)
        {
            throw new InvalidOperationException("Changing or removing the encryption of this document needs its owner password: open it with PdfOpenOptions.Password set to that password.");
        }

        if (options.Encryption is not null && Conformance != PdfConformance.None)
        {
            throw new InvalidOperationException("A PDF/A document may not be encrypted (ISO 19005-2, 6.1.3).");
        }

        return options.Encryption is null ? Security.NewEncryption.None : Security.StandardEncryption.Create(options.Encryption);
    }

    private void WriteIncremental(Stream stream, PdfSaveOptions options)
    {
        if (options.ObjectStreams == PdfObjectStreams.Always)
        {
            throw new ArgumentException("An incremental update cannot also put objects in object streams.", nameof(options));
        }

        if (Reader.WasRecovered)
        {
            throw new InvalidOperationException("The file was repaired when it was opened: its cross-reference data cannot be extended. Save it whole instead.");
        }

        if (_redacted)
        {
            throw new InvalidOperationException("The document was redacted: an incremental update would keep what was removed in the file's earlier bytes. Save it whole instead.");
        }

        // Taking the edits makes them on first use: a document never edited appends nothing.
        lock (_editsSync)
        {
            var edits = Edits;
            var dropped = _pageEdits?.Apply() ?? [];
            edits.WriteChanges(dropped, (edited, nextNumber) =>
                Writing.IncrementalWriter.Write(Reader, edited, dropped, edits.RootNumber, edits.InfoNumber, nextNumber, stream));
        }
    }

    private SearchQuery Prepare(string query, PdfSearchOptions? options)
    {
        options ??= PdfSearchOptions.Default;
        PdfSearchOptions.Validate(options, Pages.Count);
        return SearchQuery.Create(query, options);
    }

    private IEnumerable<PdfSearchHit> SearchCore(SearchQuery query)
    {
        var count = 0;
        foreach (var page in SelectPages(query))
        {
            if (ReadPage(page, query.Options, CancellationToken.None) is not { } text)
            {
                continue;
            }

            foreach (var hit in PageTextSearcher.Search(text, query))
            {
                yield return hit;
                if (++count == query.Options.MaxHits)
                {
                    yield break;
                }
            }
        }
    }

    private async IAsyncEnumerable<PdfSearchHit> SearchCoreAsync(SearchQuery query, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var count = 0;
        foreach (var page in SelectPages(query))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var text = await Task.Run(() => ReadPage(page, query.Options, cancellationToken), cancellationToken).ConfigureAwait(false);
            if (text is null)
            {
                continue;
            }

            foreach (var hit in PageTextSearcher.Search(text, query))
            {
                yield return hit;
                if (++count == query.Options.MaxHits)
                {
                    yield break;
                }
            }
        }
    }

    // A page number checked against a count the tree later proves wrong is skipped rather than raised mid-search.
    private IEnumerable<PdfPage> SelectPages(SearchQuery query) =>
        query.PageNumbers is null ? Pages : query.PageNumbers.Select(FindPage).OfType<PdfPage>();

    private static PdfPageText? ReadPage(PdfPage page, PdfSearchOptions options, CancellationToken cancellationToken)
    {
        try
        {
            return page.GetText(cancellationToken);
        }
        catch (PdfException ex) when (options.OnPageError is not null)
        {
            options.OnPageError(new PdfPageError(page.Number, ex));
            return null;
        }
    }
}
