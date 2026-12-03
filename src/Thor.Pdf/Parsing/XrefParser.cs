// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using System.Text;
using Thor.Pdf.Filters;
using Thor.Pdf.Objects;

namespace Thor.Pdf.Parsing;

/// <summary>Where an object lives: at a byte offset, inside an object stream, or nowhere because it was deleted.</summary>
internal enum XrefEntryKind
{
    InUse,
    Compressed,
    Free,
}

/// <summary>One cross-reference entry. For compressed objects, <see cref="Offset"/> is the object stream number.</summary>
internal readonly record struct XrefEntry(XrefEntryKind Kind, long Offset, int Generation, int IndexInStream = 0);

/// <summary>
/// The merged cross-reference data of a file and its incremental updates; <paramref name="StartXref"/> is the last
/// section's offset as the file gives it, and <paramref name="LastIsStream"/> tells whether that section is a
/// cross-reference stream.
/// </summary>
internal sealed record XrefTable(Dictionary<int, XrefEntry> Entries, PdfDictionary Trailer, long StartXref, bool LastIsStream);

/// <summary>Reads classic xref tables and xref streams, following the <c>/Prev</c> chain (ISO 32000-1, 7.5.4 to 7.5.8).</summary>
internal static class XrefParser
{
    private const int MaxSections = 4096;
    private static readonly byte[] StartXrefKeyword = "startxref"u8.ToArray();

    public static XrefTable Read(ReadOnlyMemory<byte> data, int headerOffset, long maxDecodedBytes)
    {
        var offset = FindStartXref(data.Span);
        var entries = new Dictionary<int, XrefEntry>();
        var trailerEntries = new Dictionary<string, PdfObject>(StringComparer.Ordinal);
        var visited = new HashSet<long>();
        var startXref = offset ?? 0;
        var lastIsStream = false;
        while (offset is { } current && visited.Add(current))
        {
            if (visited.Count > MaxSections)
            {
                throw new PdfLimitExceededException("The cross-reference chain is too long.");
            }

            var section = ReadSection(data, current, headerOffset, maxDecodedBytes, entries, overrideFree: false);
            if (visited.Count == 1)
            {
                lastIsStream = section.Get("Type") is PdfName { Value: "XRef" };
            }

            foreach (var (key, value) in section.Entries)
            {
                if (key is "Root" or "Info" or "ID" or "Encrypt" or "Size")
                {
                    trailerEntries.TryAdd(key, value);
                }
            }

            // Hybrid files list compressed objects as free in the table and in use in the stream: the stream wins.
            if (section.Get("XRefStm") is PdfNumber hybrid && visited.Add(hybrid.LongValue))
            {
                ReadSection(data, hybrid.LongValue, headerOffset, maxDecodedBytes, entries, overrideFree: true);
            }

            // Offset 0 is the header, never a section: some producers write /Prev 0 for "no previous section", as qpdf reads it.
            offset = section.Get("Prev") is PdfNumber { LongValue: > 0 } prev ? prev.LongValue : null;
        }

        if (entries.Count == 0 || !trailerEntries.ContainsKey("Root"))
        {
            throw new PdfParseException("The cross-reference data has no entries or no document catalog.");
        }

        return new XrefTable(entries, new PdfDictionary(trailerEntries), startXref, lastIsStream);
    }

    internal static long? FindStartXref(ReadOnlySpan<byte> span)
    {
        var searchStart = Math.Max(0, span.Length - 4096);
        var index = span[searchStart..].LastIndexOf(StartXrefKeyword);
        if (index < 0)
        {
            return null;
        }

        var lexer = new PdfLexer(span[(searchStart + index + StartXrefKeyword.Length)..].ToArray());
        var token = lexer.Next();
        return token.Kind == PdfTokenKind.Integer ? (long)token.Number : null;
    }

    private static PdfDictionary ReadSection(ReadOnlyMemory<byte> data, long offset, int headerOffset, long maxDecodedBytes, Dictionary<int, XrefEntry> entries, bool overrideFree)
    {
        foreach (var candidate in new[] { offset, offset + headerOffset })
        {
            if (candidate < 0 || candidate >= data.Length)
            {
                continue;
            }

            var lexer = new PdfLexer(data) { Position = (int)candidate };
            var first = lexer.Peek();
            if (first.IsKeyword("xref"))
            {
                lexer.Next();
                return ReadClassicSection(lexer, entries);
            }

            if (first.Kind == PdfTokenKind.Integer)
            {
                var parser = new PdfObjectParser(lexer);
                var (_, value) = parser.ReadIndirectObject();
                if (value is PdfStream stream && stream.Dictionary.Get("Type") is PdfName { Value: "XRef" })
                {
                    ReadXrefStream(stream, maxDecodedBytes, entries, overrideFree);
                    return stream.Dictionary;
                }
            }

            if (headerOffset == 0)
            {
                break;
            }
        }

        throw new PdfParseException(string.Create(CultureInfo.InvariantCulture, $"No cross-reference section at offset {offset}."));
    }

    private static PdfDictionary ReadClassicSection(PdfLexer lexer, Dictionary<int, XrefEntry> entries)
    {
        var parser = new PdfObjectParser(lexer);
        while (true)
        {
            var token = lexer.Next();
            if (token.IsKeyword("trailer"))
            {
                return parser.ReadObject() as PdfDictionary ?? throw new PdfParseException("The trailer is not a dictionary.");
            }

            var countToken = lexer.Next();
            if (token.Kind != PdfTokenKind.Integer || countToken.Kind != PdfTokenKind.Integer)
            {
                throw new PdfParseException("Malformed cross-reference subsection header.");
            }

            var start = (int)token.Number;
            var count = (int)countToken.Number;
            for (var i = 0; i < count; i++)
            {
                var entryOffset = lexer.Next();
                var generation = lexer.Next();
                var type = lexer.Next();
                if (entryOffset.Kind != PdfTokenKind.Integer || generation.Kind != PdfTokenKind.Integer || type.Kind != PdfTokenKind.Keyword)
                {
                    throw new PdfParseException("Malformed cross-reference entry.");
                }

                if (type.Text == "n" && entryOffset.Number > 0)
                {
                    entries.TryAdd(start + i, new XrefEntry(XrefEntryKind.InUse, (long)entryOffset.Number, (int)generation.Number));
                }
                else if (type.Text == "f" && start + i > 0)
                {
                    // A deleted object: older sections must not bring it back.
                    entries.TryAdd(start + i, new XrefEntry(XrefEntryKind.Free, 0, (int)generation.Number));
                }
            }
        }
    }

    private static void ReadXrefStream(PdfStream stream, long maxDecodedBytes, Dictionary<int, XrefEntry> entries, bool overrideFree)
    {
        var resolver = DirectObjectResolver.Instance;
        var widths = stream.Dictionary.GetArray("W", resolver).ToNumbers(resolver);
        if (widths is not { Length: 3 } || widths.Any(w => w is < 0 or > 8))
        {
            throw new PdfParseException("The cross-reference stream has an invalid /W entry.");
        }

        var size = stream.Dictionary.GetInt("Size", resolver, 0);
        var index = stream.Dictionary.GetArray("Index", resolver).ToNumbers(resolver) ?? [0, size];
        var data = StreamDecoder.Decode(stream, resolver, maxDecodedBytes);
        var w0 = (int)widths[0];
        var w1 = (int)widths[1];
        var w2 = (int)widths[2];
        var rowLength = w0 + w1 + w2;
        if (rowLength == 0)
        {
            throw new PdfParseException("The cross-reference stream has empty rows (/W [0 0 0]).");
        }

        var position = 0;
        for (var pair = 0; pair + 1 < index.Length; pair += 2)
        {
            var start = (int)index[pair];
            var count = (int)Math.Min(index[pair + 1], (data.Length - position) / rowLength);
            for (var i = 0; i < count; i++)
            {
                var type = w0 == 0 ? 1 : ReadField(data, ref position, w0);
                var field2 = ReadField(data, ref position, w1);
                var field3 = ReadField(data, ref position, w2);
                var entry = type switch
                {
                    1 when field2 > 0 => new XrefEntry(XrefEntryKind.InUse, field2, (int)field3),
                    2 => new XrefEntry(XrefEntryKind.Compressed, field2, 0, (int)field3),
                    0 when start + i > 0 => new XrefEntry(XrefEntryKind.Free, 0, (int)field3),
                    _ => (XrefEntry?)null,
                };
                if (entry is { } value)
                {
                    AddEntry(entries, start + i, value, overrideFree);
                }
            }
        }
    }

    private static void AddEntry(Dictionary<int, XrefEntry> entries, int number, XrefEntry entry, bool overrideFree)
    {
        if (!entries.TryAdd(number, entry) && overrideFree && entries[number].Kind == XrefEntryKind.Free && entry.Kind != XrefEntryKind.Free)
        {
            entries[number] = entry;
        }
    }

    private static long ReadField(byte[] data, ref int position, int width)
    {
        long value = 0;
        for (var i = 0; i < width; i++)
        {
            value = (value << 8) | data[position++];
        }

        return value;
    }

    /// <summary>Finds the <c>%PDF-x.y</c> header within the first kilobyte.</summary>
    public static (int Offset, string Version) FindHeader(ReadOnlySpan<byte> span)
    {
        var window = span[..Math.Min(span.Length, 1024)];
        var index = window.IndexOf("%PDF-"u8);
        if (index < 0)
        {
            throw new PdfParseException("The data does not start with a %PDF- header.");
        }

        var versionStart = index + 5;
        var versionEnd = versionStart;
        while (versionEnd < span.Length && versionEnd - versionStart < 8 && (span[versionEnd] == '.' || char.IsAsciiDigit((char)span[versionEnd])))
        {
            versionEnd++;
        }

        return (index, Encoding.ASCII.GetString(span[versionStart..versionEnd]));
    }
}
