// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Thor.Pdf.Filters;
using Thor.Pdf.Objects;
using Thor.Pdf.Security;

namespace Thor.Pdf.Parsing;

/// <summary>Random access to the objects of a PDF file held in memory. Thread-safe.</summary>
internal sealed class PdfFileReader : IPdfObjectResolver, IStreamEndLocator
{
    private const int MaxReferenceChain = 32;

    /// <summary>Deepest chain of objects loaded while loading another (a /Length pointing to a stream whose /Length points on).</summary>
    private const int MaxLoadDepth = 32;

    private static readonly byte[] ObjectStreamType = "/ObjStm"u8.ToArray();
    private static readonly byte[] CatalogType = "/Catalog"u8.ToArray();
    private static readonly byte[] XrefStreamType = "/XRef"u8.ToArray();

    private readonly ReadOnlyMemory<byte> _data;
    private readonly Dictionary<int, XrefEntry> _entries;
    private readonly Dictionary<int, PdfObject> _cache = [];
    private readonly Dictionary<int, ObjectStreamContent?> _objectStreams = [];
    private readonly HashSet<int> _loading = [];
    private readonly object _sync = new();
    private readonly int _headerOffset;
    private Dictionary<int, XrefEntry>? _scanned;
    private KeywordIndex? _endStreams;
    private KeywordIndex? _endObjs;
    private int _loadDepth;

    /// <summary>Set while opening an encrypted file, before any encrypted object is loaded; null otherwise.</summary>
    private ObjectDecryptor? _decryptor;

    /// <summary>The number of the encryption dictionary, which is never encrypted, or -1.</summary>
    private int _encryptNumber = -1;

    /// <summary>True while some top-level objects of a repaired file have not been checked for being object streams.</summary>
    private bool _objectStreamsUnchecked;

    private PdfFileReader(ReadOnlyMemory<byte> data, int headerOffset, string version, Dictionary<int, XrefEntry> entries, PdfOpenOptions options)
    {
        _data = data;
        _headerOffset = headerOffset;
        _entries = entries;
        Version = version;
        Options = options;
    }

    public PdfDictionary Trailer { get; private set; } = PdfDictionary.Empty;

    public string Version { get; }

    public PdfOpenOptions Options { get; }

    /// <summary>True when the cross-reference data was rebuilt by scanning the file.</summary>
    public bool WasRecovered { get; private set; }

    /// <summary>The file's bytes, as opened.</summary>
    public ReadOnlyMemory<byte> Data => _data;

    /// <summary>The offset of the last cross-reference section, as the file gives it; null when the file was repaired.</summary>
    public long? StartXref { get; private init; }

    /// <summary>True when the last cross-reference section is a cross-reference stream.</summary>
    public bool LastSectionIsStream { get; private init; }

    /// <summary>What an encrypted file allows whoever gave its password; everything for a file in clear.</summary>
    public PdfPermissions Permissions { get; private set; } = PdfPermissions.All;

    /// <summary>True when objects are decrypted as they are loaded.</summary>
    public bool IsEncrypted => _decryptor is not null;

    /// <summary>Decrypts objects as they are loaded, and encrypts them again when they are saved; null in clear.</summary>
    public ObjectDecryptor? Decryptor => _decryptor;

    /// <summary>
    /// The highest object number the file uses or its trailer's /Size allows, so that a new object takes none of them.
    /// In a repaired file, it first finds the objects of every object stream.
    /// </summary>
    public int HighestObjectNumber
    {
        get
        {
            lock (_sync)
            {
                RegisterEveryObjectStream();
                var highest = _entries.Count == 0 ? 0 : _entries.Keys.Max();

                // 8,388,607 is the highest object number a reader must handle (ISO 32000-1, annex C).
                return Trailer.Get("Size") is PdfNumber size ? Math.Clamp(size.IntValue - 1, highest, Math.Max(highest, 8_388_607)) : highest;
            }
        }
    }

    /// <summary>True when some object of the file is in an object stream. In a repaired file, it first finds them all.</summary>
    public bool HasObjectStreams
    {
        get
        {
            lock (_sync)
            {
                RegisterEveryObjectStream();
                return _entries.Values.Any(entry => entry.Kind == XrefEntryKind.Compressed);
            }
        }
    }

    /// <summary>How many objects have been loaded so far; tests use it to check what a read touched.</summary>
    public int LoadedObjectCount
    {
        get
        {
            lock (_sync)
            {
                return _cache.Count;
            }
        }
    }

    /// <summary>
    /// The generation of object <paramref name="number"/> as the cross-reference data lists it (0 in an object stream);
    /// null when the file has no such object in use. In a repaired file, it first finds the objects of every object stream.
    /// </summary>
    public int? GenerationOf(int number)
    {
        lock (_sync)
        {
            RegisterEveryObjectStream();
            return _entries.TryGetValue(number, out var entry) && entry.Kind != XrefEntryKind.Free
                ? (entry.Kind == XrefEntryKind.Compressed ? 0 : entry.Generation)
                : null;
        }
    }

    /// <summary>The bytes before <c>%PDF</c>, which some files count in their offsets and others do not.</summary>
    public int HeaderOffset => _headerOffset;

    /// <summary>The objects the cross-reference data lists as free, but 0, with their next generation.</summary>
    public Dictionary<int, int> FreeGenerations()
    {
        lock (_sync)
        {
            return _entries.Where(entry => entry.Key > 0 && entry.Value.Kind == XrefEntryKind.Free)
                .ToDictionary(entry => entry.Key, entry => entry.Value.Generation);
        }
    }

    public static PdfFileReader Open(ReadOnlyMemory<byte> data, PdfOpenOptions options)
    {
        var (headerOffset, version) = XrefParser.FindHeader(data.Span);
        PdfFileReader reader;
        try
        {
            var table = XrefParser.Read(data, headerOffset, options.MaxDecodedStreamBytes);
            reader = new PdfFileReader(data, headerOffset, version, table.Entries, options)
            {
                Trailer = table.Trailer,
                StartXref = table.StartXref,
                LastSectionIsStream = table.LastIsStream,
            };
            reader.SetUpDecryption(table.Trailer);
            if (reader.Resolve(table.Trailer.Get("Root")) is not PdfDictionary)
            {
                throw new PdfParseException("The trailer does not point to a catalog dictionary.");
            }
        }
        catch (Exception ex) when (ex is PdfParseException or OverflowException or ArgumentOutOfRangeException or InvalidOperationException)
        {
            reader = Recover(data, headerOffset, version, options);
        }

        return reader;
    }

    /// <summary>
    /// Reads the encryption dictionary that <paramref name="trailer"/> names, if any. It must run before any encrypted
    /// object is loaded, since objects are decrypted once, when they are loaded.
    /// </summary>
    /// <exception cref="PdfEncryptedDocumentException">The password is wrong, or the encryption cannot be read.</exception>
    private void SetUpDecryption(PdfDictionary? trailer)
    {
        if (trailer?.Get("Encrypt") is not { } encrypt || encrypt is PdfNull)
        {
            return;
        }

        var dictionary = Resolve(encrypt) as PdfDictionary
            ?? throw new PdfEncryptedDocumentException("The document is encrypted, but its encryption dictionary cannot be read.");
        var firstId = Resolve(trailer.Get("ID")) is PdfArray { Count: > 0 } ids && Resolve(ids[0]) is PdfString id ? id.Bytes : [];
        (_decryptor, Permissions) = StandardSecurityHandler.Open(dictionary, this, firstId, Options.Password);
        _encryptNumber = encrypt is PdfReference reference ? reference.Id.Number : -1;
    }

    public int FindEndStream(int position)
    {
        lock (_sync)
        {
            _endStreams ??= new KeywordIndex(_data.Span, "endstream"u8);
            return _endStreams.NextAtOrAfter(position);
        }
    }

    public int FindEndObj(int position)
    {
        lock (_sync)
        {
            _endObjs ??= new KeywordIndex(_data.Span, "endobj"u8);
            return _endObjs.NextAtOrAfter(position);
        }
    }

    public PdfObject Resolve(PdfObject? value)
    {
        for (var i = 0; i < MaxReferenceChain && value is PdfReference reference; i++)
        {
            value = GetObject(reference.Id.Number);
        }

        return value is null or PdfReference ? PdfNull.Instance : value;
    }

    public byte[] DecodeStream(PdfStream stream, long prefixLength = long.MaxValue) =>
        StreamDecoder.Decode(stream, this, Options.MaxDecodedStreamBytes, prefixLength);

    public PdfObject GetObject(int number)
    {
        lock (_sync)
        {
            if (_cache.TryGetValue(number, out var cached))
            {
                return cached;
            }

            // A reference cycle (a stream whose /Length points back to itself) or a long chain of such loads
            // resolves to null; the stream parser then finds the data end by looking for "endstream".
            if (_loadDepth >= MaxLoadDepth || !_loading.Add(number))
            {
                return PdfNull.Instance;
            }

            _loadDepth++;
            try
            {
                var value = Load(number);
                _cache[number] = value;
                return value;
            }
            finally
            {
                _loadDepth--;
                _loading.Remove(number);
            }
        }
    }

    private static PdfFileReader Recover(ReadOnlyMemory<byte> data, int headerOffset, string version, PdfOpenOptions options)
    {
        var entries = XrefRecovery.ScanObjects(data.Span);
        if (entries.Count == 0)
        {
            throw new PdfParseException("The file contains no readable PDF objects.");
        }

        var reader = new PdfFileReader(data, headerOffset, version, entries, options) { WasRecovered = true };
        reader._scanned = new Dictionary<int, XrefEntry>(entries);
        var topLevel = new ObjectStarts([.. entries.Values.Select(entry => entry.Offset)], [.. entries.Keys]);

        // Decryption comes first, from the trailer or else from an xref stream, neither of which is encrypted:
        // registering object streams loads and decodes them. A stray trailer without /Encrypt must not hide one.
        var foundTrailer = XrefRecovery.FindTrailer(data);
        reader.SetUpDecryption(foundTrailer is { } withEncrypt && withEncrypt.ContainsKey("Encrypt")
            ? withEncrypt
            : reader.FindEncryptedXrefStream(topLevel));

        var objectStreams = topLevel.Holding(data.Span, ObjectStreamType);
        reader.RegisterObjectStreams(reader._scanned.Keys.Where(objectStreams.Contains));
        var trailer = foundTrailer ?? reader.BuildTrailerFromObjects(reader.CatalogCandidates(topLevel));
        if (trailer is null)
        {
            // A catalog or object stream whose type is written with # escapes holds no plain name: check every object.
            reader.RegisterObjectStreams(reader._scanned.Keys);
            trailer = reader.BuildTrailerFromObjects(candidates: null) ?? throw new PdfParseException("No document catalog could be found.");
        }
        else
        {
            // Set only now: the catalog search above walks _entries, which the late check adds to.
            reader._objectStreamsUnchecked = true;
        }

        reader.Trailer = trailer;
        return reader;
    }

    /// <summary>
    /// Checks every top-level object of a repaired file for an object stream, once, when an object cannot be found:
    /// an object stream whose type is written with # escapes holds no plain /ObjStm, so recovery skipped it.
    /// </summary>
    /// <returns>True when the check ran, so that the object is worth looking up again.</returns>
    private bool RegisterEveryObjectStream()
    {
        if (!_objectStreamsUnchecked || _scanned is null)
        {
            return false;
        }

        _objectStreamsUnchecked = false;
        var depth = _loadDepth;
        _loadDepth = 0; // The check runs once at most, so its own loads may use the whole depth again.
        try
        {
            foreach (var number in _scanned.Keys)
            {
                try
                {
                    RegisterObjectStream(number);
                }
                catch (PdfException)
                {
                    // The check runs for another object: one it cannot read fails where it is used, not here.
                }
            }
        }
        finally
        {
            _loadDepth = depth;
        }

        return true;
    }

    /// <param name="numbers">The top-level objects to check, in the order of the file scan.</param>
    private void RegisterObjectStreams(IEnumerable<int> numbers)
    {
        foreach (var number in numbers)
        {
            RegisterObjectStream(number);
        }
    }

    private void RegisterObjectStream(int number)
    {
        if (GetObject(number) is PdfStream { Dictionary: var dictionary } && dictionary.Get("Type") is PdfName { Value: "ObjStm" }
            && GetObjectStream(number) is { } content)
        {
            for (var i = 0; i < content.Index.Length; i++)
            {
                _entries.TryAdd(content.Index[i].Number, new XrefEntry(XrefEntryKind.Compressed, number, 0, i));
            }
        }
    }

    /// <summary>The objects that can be the catalog or an xref stream naming it: those whose bytes hold either type name.</summary>
    private HashSet<int> CatalogCandidates(ObjectStarts topLevel)
    {
        var candidates = topLevel.Holding(_data.Span, CatalogType, XrefStreamType);
        foreach (var content in _objectStreams.Values)
        {
            if (content is not null)
            {
                candidates.UnionWith(content.ObjectsHolding(CatalogType));
            }
        }

        return candidates;
    }

    /// <summary>
    /// The dictionary of the first xref stream, in the order of the objects, that names an encryption dictionary.
    /// The candidates are parsed without being cached, since decryption is not set up yet.
    /// </summary>
    private PdfDictionary? FindEncryptedXrefStream(ObjectStarts topLevel)
    {
        var candidates = topLevel.Holding(_data.Span, XrefStreamType);
        foreach (var (number, entry) in _entries)
        {
            if (candidates.Contains(number) && TryLoadAt(entry.Offset, number) is PdfStream { Dictionary: var dictionary }
                && dictionary.Get("Type") is PdfName { Value: "XRef" } && dictionary.ContainsKey("Encrypt"))
            {
                return dictionary;
            }
        }

        return null;
    }

    /// <summary>Takes the first catalog, or xref stream naming one, in the order of the objects.</summary>
    /// <param name="candidates">The only objects to parse, or null to parse every object.</param>
    private PdfDictionary? BuildTrailerFromObjects(HashSet<int>? candidates)
    {
        foreach (var (number, entry) in _entries)
        {
            if (candidates is not null && !candidates.Contains(number))
            {
                continue;
            }

            var value = GetObject(number);
            if (value is PdfStream stream && stream.Dictionary.Get("Type") is PdfName { Value: "XRef" } && stream.Dictionary.ContainsKey("Root"))
            {
                return stream.Dictionary;
            }

            if (value is PdfDictionary dictionary && dictionary.Get("Type") is PdfName { Value: "Catalog" })
            {
                var root = new PdfReference(new ObjectId(number, entry.Generation));
                return new PdfDictionary(new Dictionary<string, PdfObject>(StringComparer.Ordinal) { ["Root"] = root });
            }
        }

        return null;
    }

    private PdfObject Load(int number)
    {
        var found = _entries.TryGetValue(number, out var entry);
        if (found && entry.Kind == XrefEntryKind.Free)
        {
            return PdfNull.Instance;
        }

        if (found)
        {
            var value = entry.Kind == XrefEntryKind.Compressed
                ? LoadCompressed(number, entry)
                : TryLoadAt(entry.Offset, number) ?? (_headerOffset > 0 ? TryLoadAt(entry.Offset + _headerOffset, number) : null);
            if (value is not null)
            {
                return value;
            }
        }

        // The xref entry is missing or wrong: look the object up in a scan of the whole file.
        _scanned ??= XrefRecovery.ScanObjects(_data.Span);
        if (_scanned.TryGetValue(number, out var scannedEntry) && (!found || scannedEntry.Offset != entry.Offset))
        {
            return TryLoadAt(scannedEntry.Offset, number) ?? PdfNull.Instance;
        }

        return !found && !_scanned.ContainsKey(number) && RegisterEveryObjectStream() ? Load(number) : PdfNull.Instance;
    }

    private PdfObject? TryLoadAt(long offset, int expectedNumber)
    {
        if (offset < 0 || offset >= _data.Length)
        {
            return null;
        }

        try
        {
            var lexer = new PdfLexer(_data) { Position = (int)offset };
            var parser = new PdfObjectParser(lexer, true, reference => GetObject(reference.Id.Number), this);
            var (id, value) = parser.ReadIndirectObject();
            if (id.Number != expectedNumber)
            {
                return null;
            }

            // Objects inside object streams are not decrypted one by one: the object stream itself was.
            return _decryptor is null || id.Number == _encryptNumber ? value : _decryptor.Decrypt(value, id);
        }
        catch (Exception ex) when (ex is PdfParseException or OverflowException)
        {
            return null;
        }
    }

    private PdfObject? LoadCompressed(int number, XrefEntry entry)
    {
        var content = GetObjectStream((int)entry.Offset);
        return content?.Read(number, entry.IndexInStream);
    }

    private ObjectStreamContent? GetObjectStream(int streamNumber)
    {
        if (_objectStreams.TryGetValue(streamNumber, out var cached))
        {
            return cached;
        }

        _objectStreams[streamNumber] = null;
        ObjectStreamContent? content = null;
        if (GetObject(streamNumber) is PdfStream stream)
        {
            content = ObjectStreamContent.Parse(stream, DecodeStream(stream), this);
        }

        _objectStreams[streamNumber] = content;
        return content;
    }
}
