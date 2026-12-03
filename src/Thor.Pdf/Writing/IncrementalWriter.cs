// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Buffers.Binary;
using System.Globalization;
using Thor.Pdf.Objects;
using Thor.Pdf.Parsing;

namespace Thor.Pdf.Writing;

/// <summary>
/// Writes an incremental update (ISO 32000-1, 7.5.6): the original bytes unchanged, then the objects that differ from
/// the file under their own numbers and generations, the objects no longer used as free entries, and a cross-reference
/// section of the same kind as the file's last one, whose /Prev points to it.
/// </summary>
internal static class IncrementalWriter
{
    /// <summary>
    /// Writes the file <paramref name="reader"/> read, updated with <paramref name="edited"/> (by number, in order) where
    /// they differ from it, and <paramref name="freed"/> deleted. Nothing is appended when nothing differs.
    /// <paramref name="nextNumber"/> is the first number no object takes.
    /// </summary>
    /// <exception cref="InvalidOperationException">The file was repaired when it was opened.</exception>
    public static void Write(
        PdfFileReader reader,
        IReadOnlyList<KeyValuePair<int, PdfObject>> edited,
        IReadOnlySet<int> freed,
        int rootNumber,
        int? infoNumber,
        int nextNumber,
        Stream stream)
    {
        if (reader.WasRecovered || reader.StartXref is not { } previous)
        {
            throw new InvalidOperationException("The file was repaired when it was opened: its cross-reference data cannot be extended. Save it whole instead.");
        }

        if (reader.HeaderOffset > 0)
        {
            // Such files disagree on whether offsets count the bytes before %PDF: new ones could not match the old.
            throw new InvalidOperationException("The file has bytes before its %PDF header: its offsets are ambiguous, so it cannot be updated. Save it whole instead.");
        }

        var changed = edited.Where(entry => !SameAsRead(reader, entry.Key, entry.Value)).ToList();
        var written = changed.Select(entry => entry.Key).ToHashSet();
        PdfObject Map(ObjectId id) =>
            written.Contains(id.Number) || freed.Contains(id.Number) ? new PdfReference(new ObjectId(id.Number, reader.GenerationOf(id.Number) ?? 0))
            : reader.GenerationOf(id.Number) is { } generation ? new PdfReference(new ObjectId(id.Number, generation))
            : PdfNull.Instance;

        // Every object is written to memory first: one that cannot be written fails before the stream gets a byte.
        var encryptor = reader.Decryptor;
        var bodies = changed.Select(entry =>
        {
            var generation = reader.GenerationOf(entry.Key) ?? 0;
            var value = encryptor is null ? entry.Value : encryptor.Encrypt(entry.Value, new ObjectId(entry.Key, generation));
            return (Number: entry.Key, Generation: generation, Body: Serialized(value, Map));
        }).ToList();

        var original = reader.Data.Span;
        using var output = new PdfOutput(stream, hashed: true);
        output.Write(original);
        if (changed.Count == 0 && freed.Count == 0)
        {
            output.Flush();
            return;
        }

        if (original.Length > 0 && original[^1] is not ((byte)'\n' or (byte)'\r'))
        {
            output.Write((byte)'\n');
        }

        // Number to (in use, offset or next free number, generation).
        var entries = new SortedDictionary<int, (bool InUse, long Field2, int Generation)>();
        foreach (var (number, generation, body) in bodies)
        {
            entries[number] = (true, output.Position, generation);
            output.Write(string.Create(CultureInfo.InvariantCulture, $"{number} {generation} obj\n"));
            output.Write(body);
            output.Write("\nendobj\n"u8);
        }

        AddFreeList(reader, freed, written, entries);
        var trailer = reader.Trailer;
        var firstId = reader.Resolve(trailer.Get("ID")) is PdfArray { Count: > 0 } ids && reader.Resolve(ids[0]) is PdfString id ? id : null;
        var trailerInfo = trailer.Get("Info") is PdfReference infoReference ? Map(infoReference.Id) : trailer.Get("Info") ?? PdfNull.Instance;
        var trailerEntries = new DocumentWriter.TrailerEntries(
            new PdfReference(new ObjectId(rootNumber, 0)),
            infoNumber is { } info ? new PdfReference(new ObjectId(info, 0)) : trailerInfo,
            encryptor is null ? PdfNull.Instance : trailer.Get("Encrypt") ?? PdfNull.Instance,
            encryptor is null,
            firstId,
            Map);
        var size = Math.Max(reader.HighestObjectNumber + 1, Math.Max(nextNumber, entries.Keys.Max() + 1));
        if (reader.LastSectionIsStream)
        {
            WriteXrefStream(output, entries, size, previous, trailerEntries);
        }
        else
        {
            WriteXrefTable(output, entries, size, previous, trailerEntries);
        }

        output.Flush();
    }

    /// <summary>
    /// True when <paramref name="value"/> is written as object <paramref name="number"/> of the file is (an edited
    /// object only read, or set back): it needs no new version.
    /// </summary>
    private static bool SameAsRead(PdfFileReader reader, int number, PdfObject value)
    {
        if (reader.GenerationOf(number) is null)
        {
            return false;
        }

        try
        {
            return Serialized(value, Same).AsSpan().SequenceEqual(Serialized(reader.GetObject(number), Same));
        }
        catch (PdfException)
        {
            return false;
        }
    }

    private static PdfObject Same(ObjectId id) => new PdfReference(id);

    private static byte[] Serialized(PdfObject value, Func<ObjectId, PdfObject> map)
    {
        using var bytes = new MemoryStream();
        using (var output = new PdfOutput(bytes))
        {
            PdfObjectWriter.Write(output, value, map);
            output.Flush();
        }

        return bytes.ToArray();
    }

    /// <summary>
    /// Lists the objects of <paramref name="freed"/> as free, each in use until now with its next generation, so that a
    /// reference to the old object reads as null; and chains them from entry 0 in increasing order (7.5.4) with the
    /// objects the file already lists as free and this update does not write, so that none leaves the list.
    /// </summary>
    private static void AddFreeList(PdfFileReader reader, IReadOnlySet<int> freed, HashSet<int> written, SortedDictionary<int, (bool InUse, long Field2, int Generation)> entries)
    {
        if (freed.Count == 0)
        {
            return;
        }

        var generations = reader.FreeGenerations();
        foreach (var number in written)
        {
            generations.Remove(number);
        }

        foreach (var number in freed.Where(number => number > 0))
        {
            generations[number] = reader.GenerationOf(number) is { } inUse ? Math.Min(inUse + 1, 65535)
                : generations.GetValueOrDefault(number, 1);
        }

        var numbers = generations.Keys.Order().ToArray();
        entries[0] = (false, numbers.Length > 0 ? numbers[0] : 0, 65535);
        for (var i = 0; i < numbers.Length; i++)
        {
            entries[numbers[i]] = (false, i + 1 < numbers.Length ? numbers[i + 1] : 0, generations[numbers[i]]);
        }
    }

    /// <summary>The runs of consecutive numbers in <paramref name="numbers"/>, which are in increasing order.</summary>
    private static List<(int First, int Count)> Runs(IEnumerable<int> numbers)
    {
        var runs = new List<(int First, int Count)>();
        foreach (var number in numbers)
        {
            if (runs.Count > 0 && runs[^1].First + runs[^1].Count == number)
            {
                runs[^1] = (runs[^1].First, runs[^1].Count + 1);
            }
            else
            {
                runs.Add((number, 1));
            }
        }

        return runs;
    }

    private static void WriteXrefTable(PdfOutput output, SortedDictionary<int, (bool InUse, long Field2, int Generation)> entries, int size, long previous, DocumentWriter.TrailerEntries trailer)
    {
        var xref = output.Position;
        output.Write("xref\n"u8);
        foreach (var (first, count) in Runs(entries.Keys))
        {
            output.Write(string.Create(CultureInfo.InvariantCulture, $"{first} {count}\n"));
            for (var number = first; number < first + count; number++)
            {
                var (inUse, field2, generation) = entries[number];
                output.Write(string.Create(CultureInfo.InvariantCulture, $"{field2:D10} {generation:D5} {(inUse ? 'n' : 'f')} \n"));
            }
        }

        var secondId = new PdfString(output.Hash()[..16], isHex: true);
        output.Write(string.Create(CultureInfo.InvariantCulture, $"trailer\n<</Size {size} /Prev {previous}"));
        trailer.Write(output, secondId);
        output.Write(string.Create(CultureInfo.InvariantCulture, $">>\nstartxref\n{xref}\n%%EOF\n"));
    }

    /// <summary>A cross-reference stream (7.5.8) numbered <paramref name="size"/>, listing itself too; never encrypted.</summary>
    private static void WriteXrefStream(PdfOutput output, SortedDictionary<int, (bool InUse, long Field2, int Generation)> entries, int size, long previous, DocumentWriter.TrailerEntries trailer)
    {
        var xref = output.Position;
        var xrefNumber = size;
        entries[xrefNumber] = (true, xref, 0);
        var secondId = new PdfString(output.Hash()[..16], isHex: true);

        // Field 2 holds an offset or a free object's number: as many bytes as the largest needs.
        var largest = Math.Max(xref, xrefNumber);
        var width = 1;
        while (width < 8 && (largest >> (8 * width)) > 0)
        {
            width++;
        }

        var entrySize = 1 + width + 2;
        var table = new byte[entries.Count * entrySize];
        Span<byte> field2 = stackalloc byte[8];
        var n = 0;
        foreach (var (inUse, value, generation) in entries.Values)
        {
            var entry = table.AsSpan(n++ * entrySize, entrySize);
            entry[0] = inUse ? (byte)1 : (byte)0;
            BinaryPrimitives.WriteInt64BigEndian(field2, value);
            field2[(8 - width)..].CopyTo(entry[1..]);
            BinaryPrimitives.WriteUInt16BigEndian(entry[(1 + width)..], (ushort)generation);
        }

        var index = string.Join(' ', Runs(entries.Keys).Select(run => string.Create(CultureInfo.InvariantCulture, $"{run.First} {run.Count}")));
        var data = DocumentWriter.Deflate(table);
        output.Write(string.Create(CultureInfo.InvariantCulture,
            $"{xrefNumber} 0 obj\n<</Type /XRef /Size {xrefNumber + 1} /Index [{index}] /W [1 {width} 2] /Prev {previous} /Filter /FlateDecode /Length {data.Length}"));
        trailer.Write(output, secondId);
        output.Write(">>\nstream\n"u8);
        output.Write(data);
        output.Write(string.Create(CultureInfo.InvariantCulture, $"\nendstream\nendobj\nstartxref\n{xref}\n%%EOF\n"));
    }
}
