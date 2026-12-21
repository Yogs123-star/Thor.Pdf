// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Buffers.Binary;
using System.Text;

namespace Thor.Pdf.Html;

/// <summary>
/// A font of a font directory: its file, its number in that file when it is a collection, the weight and the style it draws.
/// </summary>
internal sealed record HtmlSystemFace(string Path, int Weight, string Style, int Width = 5, int Index = 0);

/// <summary>
/// The TrueType and OpenType files and collections of font directories, by family name (typographic and legacy, every language) and by
/// full and PostScript name for <c>local()</c>. Only the table directory and the <c>name</c>, <c>OS/2</c> and
/// <c>head</c> tables of each file are read, once, when a name is first looked for, and their <c>cmap</c> tables when
/// a character is first looked for; the result is shared by later conversions over the same directories until one of
/// their folders changes.
/// </summary>
internal sealed class HtmlFontIndex(IReadOnlyList<string> directories)
{
    private const int MaxFiles = 20_000;
    private const int MaxTables = 256;
    private const int MaxNameTable = 1 << 20;
    private const int MaxCmapTable = 1 << 22;

    private Index? _index;

    /// <summary>Whether there are directories to look in.</summary>
    public bool IsEmpty => directories.Count == 0;

    /// <summary>The faces of the family <paramref name="family"/>, compared without case; empty when none.</summary>
    public IReadOnlyList<HtmlSystemFace> Family(string family)
    {
        Build();
        return _index!.Families.TryGetValue(family, out var faces) ? faces : [];
    }

    /// <summary>The face whose full or PostScript name is <paramref name="name"/>, compared without case.</summary>
    public HtmlSystemFace? Local(string name)
    {
        Build();
        return _index!.Names.GetValueOrDefault(name);
    }

    /// <summary>
    /// The families with a face whose <c>cmap</c> maps <paramref name="codePoint"/>, in the order of the faces' paths so
    /// that every machine with the same fonts finds the same.
    /// </summary>
    public IEnumerable<string> FamiliesShowing(int codePoint)
    {
        Build();
        var coverage = _index!.Coverage ??= Cover(_index.Families); // Two threads may both read it: the same result.
        return coverage.Where(item => Contains(item.Ranges, codePoint)).Select(item => item.Family).Distinct(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The faces of an index by family and by name, and the characters each draws once they are looked for.</summary>
    private sealed class Index(Dictionary<string, List<HtmlSystemFace>> families, Dictionary<string, HtmlSystemFace> names)
    {
        public Dictionary<string, List<HtmlSystemFace>> Families { get; } = families;

        public Dictionary<string, HtmlSystemFace> Names { get; } = names;

        public (string Family, int[] Ranges)[]? Coverage { get; set; }
    }

    /// <summary>The indexes already built, by directory list, kept while no directory below them changes.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (long Stamp, Index Index)> Built = new();

    // Linked files and folders are followed (Linux font folders hold links); the depth and the file count bound loops.
    private static readonly EnumerationOptions Walk = new() { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 8, AttributesToSkip = FileAttributes.None };

    private void Build()
    {
        if (_index is not null)
        {
            return;
        }

        var key = string.Join('\0', directories);
        var stamp = Stamp();
        if (stamp is { } known && Built.TryGetValue(key, out var built) && built.Stamp == known)
        {
            _index = built.Index;
            return;
        }

        Scan();
        if (stamp is { } fresh)
        {
            // shortcut: the cache is emptied rather than trimmed; enough for the few directory lists a program uses.
            if (Built.Count >= 16)
            {
                Built.Clear();
            }

            Built[key] = (fresh, _index!);
        }
    }

    /// <summary>
    /// The write times of the directories and of every folder below them, combined: adding, removing or renaming a font
    /// changes the time of its folder. Null when a folder cannot be read, and the index is then not kept.
    /// </summary>
    private long? Stamp()
    {
        try
        {
            var stamp = new HashCode();
            foreach (var directory in directories.Where(Directory.Exists))
            {
                stamp.Add(directory);
                stamp.Add(Directory.GetLastWriteTimeUtc(directory).Ticks);
                foreach (var folder in Directory.EnumerateDirectories(directory, "*", Walk))
                {
                    stamp.Add(folder);
                    stamp.Add(Directory.GetLastWriteTimeUtc(folder).Ticks);
                }
            }

            return stamp.ToHashCode();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void Scan()
    {
        var (families, names) = (new Dictionary<string, List<HtmlSystemFace>>(StringComparer.OrdinalIgnoreCase), new Dictionary<string, HtmlSystemFace>(StringComparer.OrdinalIgnoreCase));

        var files = directories.Where(Directory.Exists)
            .SelectMany(directory => Directory.EnumerateFiles(directory, "*", Walk))
            .Where(path => System.IO.Path.GetExtension(path).ToUpperInvariant() is ".TTF" or ".OTF" or ".TTC")
            .Take(MaxFiles);
        try
        {
            foreach (var path in files)
            {
                try
                {
                    Add(path, families, names);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // A file that cannot be read is not a font of the directory.
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // A folder that goes away while it is read: the fonts found so far are kept.
        }

        _index = new(families, names);
    }

    private static void Add(string path, Dictionary<string, List<HtmlSystemFace>> families, Dictionary<string, HtmlSystemFace> names)
    {
        using var file = File.OpenRead(path);
        var header = Read(file, 0, (int)Math.Min(file.Length, 12 + (4 * FontCollection.MaxFonts)));
        if (!FontCollection.IsCollection(header))
        {
            AddFont(file, path, 0, 0, families, names);
            return;
        }

        var offsets = FontCollection.Offsets(header);
        for (var i = 0; i < offsets.Length; i++)
        {
            AddFont(file, path, offsets[i], i, families, names);
        }
    }

    private static void AddFont(FileStream file, string path, long start, int index, Dictionary<string, List<HtmlSystemFace>> families,
        Dictionary<string, HtmlSystemFace> names)
    {
        if (start > file.Length - 12)
        {
            return;
        }

        var header = Read(file, start, 12);
        var version = BinaryPrimitives.ReadUInt32BigEndian(header);
        var count = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(4));
        if (version is not (0x00010000 or 0x4F54544F or 0x74727565) || count is 0 or > MaxTables)
        {
            return; // Not TrueType, OpenType or Apple TrueType.
        }

        var tables = Read(file, start + 12, 16 * count);
        var (name, os2, head) = (Table(file, tables, "name", MaxNameTable), Table(file, tables, "OS/2", 4096), Table(file, tables, "head", 4096));
        var weight = os2.Length >= 6 ? BinaryPrimitives.ReadUInt16BigEndian(os2.AsSpan(4)) : 400;
        weight = weight is >= 1 and <= 9 ? weight * 100 : Math.Clamp((int)weight, 1, 1000); // Some fonts write 1 to 9.
        var selection = os2.Length >= 64 ? BinaryPrimitives.ReadUInt16BigEndian(os2.AsSpan(62)) : 0;
        var macStyle = head.Length >= 46 ? BinaryPrimitives.ReadUInt16BigEndian(head.AsSpan(44)) : 0;
        var style = (selection & 0x200) != 0 ? "oblique" : (selection & 1) != 0 || (os2.Length < 64 && (macStyle & 2) != 0) ? "italic" : "normal";
        var width = os2.Length >= 8 ? BinaryPrimitives.ReadUInt16BigEndian(os2.AsSpan(6)) : 5;
        var face = new HtmlSystemFace(path, weight, style, width, index);
        foreach (var (id, text) in Names(name))
        {
            if (id is 1 or 16 or 21)
            {
                var faces = families.TryGetValue(text, out var list) ? list : families[text] = [];
                if (!faces.Contains(face))
                {
                    faces.Add(face);
                }
            }
            else
            {
                names.TryAdd(text, face);
            }
        }
    }

    /// <summary>The table <paramref name="tag"/> of a font whose table directory entries are <paramref name="tables"/>; empty when it is missing or longer than <paramref name="max"/>.</summary>
    private static byte[] Table(FileStream file, byte[] tables, string tag, int max)
    {
        for (var i = 0; i + 16 <= tables.Length; i += 16)
        {
            var entry = tables.AsSpan(i);
            if (entry[..4].SequenceEqual(Encoding.ASCII.GetBytes(tag)))
            {
                var (offset, length) = (BinaryPrimitives.ReadUInt32BigEndian(entry[8..]), BinaryPrimitives.ReadUInt32BigEndian(entry[12..]));
                return length <= max ? Read(file, offset, (int)length) : [];
            }
        }

        return [];
    }

    /// <summary>The characters each face of <paramref name="families"/> draws, faces in the order of their paths; faces that draw none are left out.</summary>
    private static (string Family, int[] Ranges)[] Cover(Dictionary<string, List<HtmlSystemFace>> families) =>
        [.. families.SelectMany(pair => pair.Value.Select(face => (Family: pair.Key, Face: face)))
            .DistinctBy(item => (item.Face.Path, item.Face.Index))
            .OrderBy(item => item.Face.Path, StringComparer.Ordinal).ThenBy(item => item.Face.Index)
            .Select(item => (item.Family, Ranges: Ranges(item.Face)))
            .Where(item => item.Ranges.Length > 0)];

    /// <summary>The code points the <c>cmap</c> of <paramref name="face"/> maps, as <see cref="Fonts.TrueTypeCmap.ReadRanges"/> gives them; none when it cannot be read.</summary>
    private static int[] Ranges(HtmlSystemFace face)
    {
        try
        {
            using var file = File.OpenRead(face.Path);
            var header = Read(file, 0, (int)Math.Min(file.Length, 12 + (4 * FontCollection.MaxFonts)));
            var offsets = FontCollection.IsCollection(header) ? FontCollection.Offsets(header) : [0];
            if (face.Index >= offsets.Length || offsets[face.Index] > file.Length - 12)
            {
                return [];
            }

            var start = offsets[face.Index];
            var count = BinaryPrimitives.ReadUInt16BigEndian(Read(file, start + 4, 2));
            return count > MaxTables ? [] : Fonts.TrueTypeCmap.ReadRanges(Table(file, Read(file, start + 12, 16 * count), "cmap", MaxCmapTable));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return []; // A file changed or gone since it was indexed draws nothing.
        }
    }

    /// <summary>Whether the ascending ranges <paramref name="ranges"/>, first and last laid end to end, hold <paramref name="codePoint"/>.</summary>
    private static bool Contains(int[] ranges, int codePoint)
    {
        var (low, high) = (0, (ranges.Length / 2) - 1);
        while (low <= high)
        {
            var middle = (low + high) / 2;
            if (codePoint < ranges[2 * middle])
            {
                high = middle - 1;
            }
            else if (codePoint > ranges[(2 * middle) + 1])
            {
                low = middle + 1;
            }
            else
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The family (1, 16, 21), full (4) and PostScript (6) names of a <c>name</c> table, of the Windows and Macintosh platforms.</summary>
    private static IEnumerable<(int Id, string Text)> Names(byte[] table)
    {
        if (table.Length < 6)
        {
            yield break;
        }

        var (count, strings) = (BinaryPrimitives.ReadUInt16BigEndian(table.AsSpan(2)), BinaryPrimitives.ReadUInt16BigEndian(table.AsSpan(4)));
        for (var i = 0; i < count && 6 + (12 * (i + 1)) <= table.Length; i++)
        {
            var record = table.AsSpan(6 + (12 * i), 12);
            var (platform, encoding, id) = (BinaryPrimitives.ReadUInt16BigEndian(record), BinaryPrimitives.ReadUInt16BigEndian(record[2..]),
                BinaryPrimitives.ReadUInt16BigEndian(record[6..]));
            var (length, offset) = (BinaryPrimitives.ReadUInt16BigEndian(record[8..]), strings + BinaryPrimitives.ReadUInt16BigEndian(record[10..]));
            if (id is not (1 or 4 or 6 or 16 or 21) || offset + length > table.Length || !(platform == 3 && encoding is 0 or 1 or 10 || platform == 1 && encoding == 0))
            {
                continue;
            }

            var bytes = table.AsSpan(offset, length);
            var text = (platform == 3 ? Encoding.BigEndianUnicode.GetString(bytes) : Encoding.Latin1.GetString(bytes)).Trim();
            if (text.Length > 0)
            {
                yield return (id, text);
            }
        }
    }

    private static byte[] Read(FileStream file, long offset, int length)
    {
        var data = new byte[length];
        file.Position = offset;
        file.ReadExactly(data);
        return data;
    }
}
