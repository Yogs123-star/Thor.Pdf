// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using System.Text;
using Thor.Pdf.Objects;

namespace Thor.Pdf.Writing;

/// <summary>
/// Writes a linearized file (ISO 32000-1, Annex F): the linearization dictionary, the first-page cross-reference
/// section, the catalog, the primary hint stream (page offset and shared object hint tables), the first page's objects,
/// then the other pages' own objects, the objects several pages (or the document) share, the rest, and the main
/// cross-reference section. Hint table offsets are counted as if the hint stream were not in the file (F.4).
/// </summary>
// shortcut: no outline hint table, no thumbnails, no object streams, and the file is not encrypted (callers check).
internal static class LinearizedWriter
{
    private const int Pad = 10;

    /// <param name="output">Where the file goes, its header already written.</param>
    /// <param name="root">The catalog's reference, as the objects name it.</param>
    /// <param name="info">The information dictionary's reference, or null.</param>
    /// <param name="firstId">The first part of the file identifier to keep, or null for a new one.</param>
    /// <param name="objects">The objects, object n at index n − 1.</param>
    /// <param name="map">The number of an object as its references name it, mapped to its reference among <paramref name="objects"/>.</param>
    public static void Write(PdfOutput output, List<PdfObject> objects, Func<ObjectId, PdfObject> map, PdfObject root, PdfObject info, PdfString? firstId)
    {
        int New(PdfObject? value) => value is PdfReference reference && map(reference.Id) is PdfReference mapped ? mapped.Id.Number : 0;
        PdfObject Get(int number) => number >= 1 && number <= objects.Count ? objects[number - 1] : PdfNull.Instance;
        static PdfDictionary? Dict(PdfObject o) => o switch { PdfDictionary d => d, PdfStream s => s.Dictionary, _ => null };

        var rootNumber = New(root);
        var catalog = Dict(Get(rootNumber)) ?? throw new InvalidOperationException("The catalog cannot be linearized: it is not a dictionary.");

        // The pages, in order, and the page tree nodes.
        var pages = new List<int>();
        var nodes = new HashSet<int>();
        var visited = new HashSet<int>();
        var stack = new Stack<int>();
        stack.Push(New(catalog.Get("Pages")));
        while (stack.TryPop(out var number))
        {
            if (number == 0 || Dict(Get(number)) is not { } node || !visited.Add(number))
            {
                continue;
            }

            if (node.Get("Kids") is PdfArray kids)
            {
                nodes.Add(number);
                for (var i = kids.Count - 1; i >= 0; i--)
                {
                    stack.Push(New(kids[i]));
                }
            }
            else
            {
                pages.Add(number);
            }
        }

        if (pages.Count == 0)
        {
            throw new InvalidOperationException("A document without pages cannot be linearized.");
        }

        var pageSet = pages.ToHashSet();

        // What each page reaches, without its parent nor other pages; what the document reaches outside its page tree.
        List<int> Reach(PdfObject start, bool fromPage)
        {
            var found = new List<int>();
            var seen = new HashSet<int>();
            var pending = new Stack<PdfObject>();
            pending.Push(start);
            while (pending.TryPop(out var value))
            {
                switch (value)
                {
                    case PdfReference reference:
                        var n = New(reference);
                        if (n == 0 || pageSet.Contains(n) || nodes.Contains(n) || !seen.Add(n))
                        {
                            break;
                        }

                        found.Add(n);
                        pending.Push(Get(n));
                        break;
                    case PdfArray array:
                        for (var i = array.Count - 1; i >= 0; i--)
                        {
                            pending.Push(array[i]);
                        }

                        break;
                    case PdfDictionary or PdfStream:
                        var dictionary = Dict(value)!;
                        foreach (var (key, entry) in dictionary.Entries.Reverse())
                        {
                            if (!(key == "Length" && value is PdfStream) && !(fromPage && key is "Parent" or "Thumb"))
                            {
                                pending.Push(entry);
                            }
                        }

                        break;
                }
            }

            return found;
        }

        // Open-document objects (F.3, part 4) go with the catalog; the outline goes in one block, for its hint table.
        var openKeys = new List<string> { "ViewerPreferences", "PageMode", "Threads", "OpenAction", "AcroForm" };
        if (catalog.Get("PageMode") is PdfName { Value: "UseOutlines" })
        {
            openKeys.Add("Outlines");
        }

        var openDocument = openKeys.Where(key => catalog.Get(key) is not null).SelectMany(key => Reach(catalog.Get(key)!, fromPage: false)).Distinct().ToList();
        var openSet = openDocument.ToHashSet();
        var outline = catalog.Get("Outlines") is { } outlines && !openKeys.Contains("Outlines") ? Reach(outlines, fromPage: false) : [];
        var reached = pages.Select(page => Reach(Dict(Get(page))!, fromPage: true).Where(n => !openSet.Contains(n)).ToList()).ToList();
        var users = new Dictionary<int, int>();
        foreach (var set in reached)
        {
            foreach (var n in set)
            {
                users[n] = users.GetValueOrDefault(n) + 1;
            }
        }

        bool Shared(int n) => users.GetValueOrDefault(n) > 1;

        // Parts 6 to 9 (F.3), each object once, in the order found.
        var placed = new HashSet<int> { rootNumber };
        var part4 = new List<int> { rootNumber };
        part4.AddRange(openDocument.Where(placed.Add));
        var part6 = new List<int> { pages[0] };
        placed.Add(pages[0]);
        part6.AddRange(reached[0].Where(placed.Add));
        var part7 = new List<List<int>>();
        for (var i = 1; i < pages.Count; i++)
        {
            var group = new List<int> { pages[i] };
            placed.Add(pages[i]);
            group.AddRange(reached[i].Where(n => !Shared(n) && placed.Add(n)));
            part7.Add(group);
        }

        var part8 = reached.Skip(1).SelectMany(set => set).Where(n => Shared(n) && placed.Add(n)).ToList();
        var outlineGroup = outline.Where(placed.Add).ToList();
        var part9 = outlineGroup.Concat(Enumerable.Range(1, objects.Count).Where(placed.Add)).ToList();

        // Final numbers: the main section (parts 7 to 9) from 1, then the first-page section: linearization
        // dictionary, catalog, hint stream, first page.
        var final = new Dictionary<int, int>();
        var next = 1;
        foreach (var n in part7.SelectMany(g => g).Concat(part8).Concat(part9))
        {
            final[n] = next++;
        }

        var mainCount = next - 1;
        var linearizationNumber = next++;
        foreach (var n in part4)
        {
            final[n] = next++;
        }

        var hintNumber = next++;
        foreach (var n in part6)
        {
            final[n] = next++;
        }

        var size = next;
        PdfObject Final(ObjectId id) => map(id) is PdfReference r && final.TryGetValue(r.Id.Number, out var f) ? new PdfReference(new ObjectId(f, 0)) : PdfNull.Instance;
        byte[] Serialize(int n)
        {
            using var buffer = new MemoryStream();
            var objectOutput = new PdfOutput(buffer);
            objectOutput.Write(string.Create(CultureInfo.InvariantCulture, $"{final[n]} 0 obj\n"));
            PdfObjectWriter.Write(objectOutput, Get(n), Final);
            objectOutput.Write("\nendobj\n"u8);
            objectOutput.Flush();
            return buffer.ToArray();
        }

        var bytes = new Dictionary<int, byte[]>();
        foreach (var n in final.Keys)
        {
            bytes[n] = Serialize(n);
        }

        var secondId = System.Security.Cryptography.RandomNumberGenerator.GetBytes(16);
        var idText = $"<{Convert.ToHexString((firstId?.Bytes ?? secondId).ToArray())}><{Convert.ToHexString(secondId)}>";
        var infoText = New(info) is var infoNumber && infoNumber != 0 && final.TryGetValue(infoNumber, out var infoFinal) ? $" /Info {infoFinal} 0 R" : string.Empty;
        string Padded(long value) => value.ToString(CultureInfo.InvariantCulture).PadLeft(Pad);
        string LinearizationDictionary(long l, long hOffset, long hLength, long e, long t) => string.Create(CultureInfo.InvariantCulture,
            $"{linearizationNumber} 0 obj\n<</Linearized 1 /L {Padded(l)} /H [{Padded(hOffset)} {Padded(hLength)}] /O {final[pages[0]]} /E {Padded(e)} /N {pages.Count} /T {Padded(t)}>>\nendobj\n");
        string FirstTrailer(long prev) => string.Create(CultureInfo.InvariantCulture,
            $"trailer\n<</Size {size} /Root {final[rootNumber]} 0 R{infoText} /ID [{idText}] /Prev {Padded(prev)}>>\nstartxref\n0\n%%EOF\n");
        var firstXrefHead = string.Create(CultureInfo.InvariantCulture, $"xref\n{linearizationNumber} {size - linearizationNumber}\n");
        var firstXrefLength = firstXrefHead.Length + (20 * (size - linearizationNumber)) + FirstTrailer(0).Length;

        // Layout without the hint stream first: hint tables count offsets as if it were absent.
        var start = output.Position;
        var linearizationLength = LinearizationDictionary(0, 0, 0, 0, 0).Length;
        var offsets = new Dictionary<int, long>();
        var at = start + linearizationLength + firstXrefLength;
        foreach (var n in part4)
        {
            offsets[n] = at;
            at += bytes[n].Length;
        }

        var hintAt = at;
        foreach (var n in part6.Concat(part7.SelectMany(g => g)).Concat(part8).Concat(part9))
        {
            offsets[n] = at;
            at += bytes[n].Length;
        }

        var hint = HintStream(hintNumber, pages, part6, part7, part8, outlineGroup, bytes, offsets, final, reached, Shared);
        var beforeHint = part4.ToHashSet();
        foreach (var n in offsets.Keys.Where(n => !beforeHint.Contains(n)).ToList())
        {
            offsets[n] += hint.Length;
        }

        var endOfFirstPage = offsets[part6[^1]] + bytes[part6[^1]].Length;
        var mainXref = at + hint.Length;
        var mainXrefHead = string.Create(CultureInfo.InvariantCulture, $"xref\n0 {mainCount + 1}\n");
        var mainTrailer = string.Create(CultureInfo.InvariantCulture, $"trailer\n<</Size {mainCount + 1}>>\nstartxref\n{start + linearizationLength}\n%%EOF\n");
        var total = mainXref + mainXrefHead.Length + (20 * (mainCount + 1)) + mainTrailer.Length;

        output.Write(LinearizationDictionary(total, hintAt, hint.Length, endOfFirstPage, mainXref + mainXrefHead.Length));
        var byFinal = final.ToDictionary(pair => pair.Value, pair => pair.Key);
        var firstXref = new StringBuilder(firstXrefHead);
        for (var f = linearizationNumber; f < size; f++)
        {
            var offset = f == linearizationNumber ? start : f == hintNumber ? hintAt : offsets[byFinal[f]];
            firstXref.Append(CultureInfo.InvariantCulture, $"{offset:D10} 00000 n \n");
        }

        output.Write(firstXref.ToString());
        output.Write(FirstTrailer(mainXref));
        foreach (var n in part4)
        {
            output.Write(bytes[n]);
        }

        output.Write(hint);
        foreach (var n in part6.Concat(part7.SelectMany(g => g)).Concat(part8).Concat(part9))
        {
            output.Write(bytes[n]);
        }

        var mainXrefText = new StringBuilder(mainXrefHead).Append("0000000000 65535 f \n");
        for (var f = 1; f <= mainCount; f++)
        {
            mainXrefText.Append(CultureInfo.InvariantCulture, $"{offsets[byFinal[f]]:D10} 00000 n \n");
        }

        output.Write(mainXrefText.ToString());
        output.Write(mainTrailer);
    }

    /// <summary>The primary hint stream object: the page offset hint table (F.4.1), then the shared object hint table (F.4.2).</summary>
    private static byte[] HintStream(int number, List<int> pages, List<int> part6, List<List<int>> part7, List<int> part8, List<int> outline,
        Dictionary<int, byte[]> bytes, Dictionary<int, long> offsets, Dictionary<int, int> final, List<List<int>> reached, Func<int, bool> shared)
    {
        // Shared object identifiers: each first-page object, then each object of the shared section.
        var identifiers = new Dictionary<int, int>();
        foreach (var n in part6.Concat(part8))
        {
            identifiers[n] = identifiers.Count;
        }

        var groups = new List<List<int>> { part6 };
        groups.AddRange(part7);
        var counts = groups.Select(g => g.Count).ToArray();
        var lengths = groups.Select(g => g.Sum(n => (long)bytes[n].Length)).ToArray();
        var references = new List<int>[pages.Count];
        references[0] = [];
        for (var i = 1; i < pages.Count; i++)
        {
            references[i] = [.. reached[i].Where(shared).Select(n => identifiers[n])];
        }

        var bits = new BitWriter();
        int minCount = counts.Min(), maxCount = counts.Max();
        long minLength = lengths.Min(), maxLength = lengths.Max();
        var maxReferences = references.Max(r => r.Count);
        var countBits = Bits(maxCount - minCount);
        var lengthBits = Bits(maxLength - minLength);
        var referenceBits = Bits(maxReferences);
        var identifierBits = Bits(Math.Max(0, identifiers.Count - 1));
        bits.Write(minCount, 32);
        bits.Write(offsets[pages[0]], 32);
        bits.Write(countBits, 16);
        bits.Write(minLength, 32);
        bits.Write(lengthBits, 16);
        bits.Write(0, 32); // Least offset to the content stream.
        bits.Write(0, 16);
        bits.Write(minLength, 32); // Least content stream length: the page's.
        bits.Write(lengthBits, 16);
        bits.Write(referenceBits, 16);
        bits.Write(identifierBits, 16);
        bits.Write(0, 16); // Numerators of fractional positions: none.
        bits.Write(1, 16);
        foreach (var count in counts)
        {
            bits.Write(count - minCount, countBits);
        }

        bits.Align();
        foreach (var length in lengths)
        {
            bits.Write(length - minLength, lengthBits);
        }

        bits.Align();
        foreach (var list in references)
        {
            bits.Write(list.Count, referenceBits);
        }

        bits.Align();
        foreach (var identifier in references.SelectMany(list => list))
        {
            bits.Write(identifier, identifierBits);
        }

        bits.Align();
        foreach (var length in lengths)
        {
            bits.Write(0, 0); // Content stream offsets, 0 bits each.
            bits.Write(length - minLength, lengthBits);
        }

        bits.Align();
        var sharedStart = bits.Length;

        var groupLengths = part6.Concat(part8).Select(n => (long)bytes[n].Length).ToArray();
        long minGroup = groupLengths.Min(), maxGroup = groupLengths.Max();
        var groupBits = Bits(maxGroup - minGroup);
        bits.Write(part8.Count > 0 ? final[part8[0]] : 0, 32);
        bits.Write(part8.Count > 0 ? offsets[part8[0]] : 0, 32);
        bits.Write(part6.Count, 32);
        bits.Write(part6.Count + part8.Count, 32);
        bits.Write(0, 16); // Every group is one object.
        bits.Write(minGroup, 32);
        bits.Write(groupBits, 16);
        foreach (var length in groupLengths)
        {
            bits.Write(length - minGroup, groupBits);
        }

        bits.Align();
        foreach (var _ in groupLengths)
        {
            bits.Write(0, 1); // No MD5 signatures.
        }

        bits.Align();
        var outlineEntry = string.Empty;
        if (outline.Count > 0)
        {
            // The outline hint table (F.4.3, a generic hint table): first object, its offset, objects, their length.
            outlineEntry = string.Create(CultureInfo.InvariantCulture, $" /O {bits.Length}");
            bits.Write(final[outline[0]], 32);
            bits.Write(offsets[outline[0]], 32);
            bits.Write(outline.Count, 32);
            bits.Write(outline.Sum(n => (long)bytes[n].Length), 32);
        }

        var data = bits.ToArray();
        var head = Encoding.ASCII.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{number} 0 obj\n<</S {sharedStart}{outlineEntry} /Length {data.Length}>>\nstream\n"));
        return [.. head, .. data, .. "\nendstream\nendobj\n"u8];
    }

    private static int Bits(long value)
    {
        var bits = 0;
        while (value > 0)
        {
            bits++;
            value >>= 1;
        }

        return bits;
    }

    /// <summary>Writes numbers most significant bit first, as the hint tables are packed.</summary>
    private sealed class BitWriter
    {
        private readonly List<byte> _bytes = [];
        private int _used;

        public int Length => _bytes.Count;

        public void Write(long value, int count)
        {
            for (var i = count - 1; i >= 0; i--)
            {
                if (_used == 0)
                {
                    _bytes.Add(0);
                }

                if (((value >> i) & 1) != 0)
                {
                    _bytes[^1] |= (byte)(0x80 >> _used);
                }

                _used = (_used + 1) % 8;
            }
        }

        public void Align() => _used = 0;

        public byte[] ToArray() => [.. _bytes];
    }
}
