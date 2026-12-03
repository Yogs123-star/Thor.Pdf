// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Thor.Pdf.Objects;
using Thor.Pdf.Parsing;

namespace Thor.Pdf.Fonts;

/// <summary>Loads fonts once per document and shares them between pages. Thread-safe.</summary>
internal sealed class FontCache
{
    private readonly PdfFileReader _reader;
    private readonly ConcurrentDictionary<int, Lazy<PdfFont>> _byObjectNumber = new();
    private readonly ConditionalWeakTable<PdfDictionary, PdfFont> _byDirectDictionary = [];

    public FontCache(PdfFileReader reader) => _reader = reader;

    /// <summary>Returns the font for a font dictionary or a reference to one.</summary>
    /// <exception cref="PdfException">The font dictionary cannot be read.</exception>
    /// <remarks>
    /// Pages that draw word by word select their font again before every word: a font already loaded is found
    /// without allocating the closure and delegates that loading it needs.
    /// </remarks>
    public PdfFont Get(PdfObject fontObject)
    {
        if (fontObject is PdfReference reference)
        {
            return _byObjectNumber.TryGetValue(reference.Id.Number, out var loaded) ? loaded.Value : Load(reference);
        }

        if (fontObject is PdfDictionary dictionary)
        {
            return _byDirectDictionary.TryGetValue(dictionary, out var font) ? font : _byDirectDictionary.GetValue(dictionary, Create);
        }

        throw new PdfParseException("The font resource is not a dictionary.");
    }

    private PdfFont Load(PdfReference reference) =>
        _byObjectNumber.GetOrAdd(reference.Id.Number, _ => new Lazy<PdfFont>(() => Create(_reader.Resolve(reference)))).Value;

    private PdfFont Create(PdfObject value)
    {
        if (value is not PdfDictionary font)
        {
            throw new PdfParseException("The font resource is not a dictionary.");
        }

        try
        {
            var toUnicode = font.GetStream("ToUnicode", _reader) is { } stream ? CMapParser.Parse(_reader.DecodeStream(stream)) : null;
            return font.GetName("Subtype", _reader) == "Type0"
                ? CompositeFont.Create(font, _reader, toUnicode)
                : SimpleFont.Create(font, _reader, toUnicode);
        }
        catch (Exception ex) when (ex is not (PdfException or OperationCanceledException or OutOfMemoryException))
        {
            // A malformed font must not escape as a runtime error: callers replace it with a fallback font and a warning.
            throw new PdfParseException($"The font dictionary is malformed: {ex.Message}", ex);
        }
    }
}
