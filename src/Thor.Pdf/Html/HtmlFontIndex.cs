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
/// <c>head</c> tables of each file are read, once, when a name is first looked for; the result is shared by later
/// conversions over the same directories until one of their folders changes.
/// </summary>
internal sealed class HtmlFontIndex(IReadOnlyList<string> directories)
{
    private const int MaxFiles = 20_000;
    private const int MaxTables = 256;
    private const int MaxNameTable = 1 << 20;

    private Dictionary<string, List<HtmlSystemFace>>? _families;
    private Dictionary<string, HtmlSystemFace>? _names;

    /// <summary>Whether there are directories to look in.</summary>
    public bool IsEmpty => directories.Count == 0;

    /// <summary>The faces of the family <paramref name="family"/>, compared without case; empty when none.</summary>
    public IReadOnlyList<HtmlSystemFace> Family(string family)
    {
        Build();
        return _families!.TryGetValue(family, out var faces) ? faces : [];
    }

    /// <summary>The face whose full or PostScript name is <paramref name="name"/>, compared without case.</summary>
    public HtmlSystemFace? Local(string name)
    {
        Build();
        return _names!.GetValueOrDefault(name);
    }

    /// <summary>The indexes already built, by directory list, kept while no directory below them changes.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (long Stamp, Dictionary<string, List<HtmlSystemFace>> Families, Dictionary<string, HtmlSystemFace> Names)> Built = new();

    // Linked files and folders are followed (Linux font folders hold links); the depth and the file count bound loops.
    private static readonly EnumerationOptions Walk = new() { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 8, AttributesToSkip = FileAttributes.None };

    private void Build()
    {
        if (_families is not null)
        {
            return;
        }

        var key = string.Join('\0', directories);
        var stamp = Stamp();
        if (stamp is { } known && Built.TryGetValue(key, out var built) && built.Stamp == known)
        {
            (_families, _names) = (built.Families, built.Names);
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

            Built[key] = (fresh, _families!, _names!);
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

        (_families, _names) = (families, names);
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
        byte[] Table(string tag, int max)
        {
            for (var i = 0; i < count; i++)
            {
                var entry = tables.AsSpan(16 * i);
                if (entry[..4].SequenceEqual(Encoding.ASCII.GetBytes(tag)))
                {
                    var (offset, length) = (BinaryPrimitives.ReadUInt32BigEndian(entry[8..]), BinaryPrimitives.ReadUInt32BigEndian(entry[12..]));
                    return length <= max ? Read(file, offset, (int)length) : [];
                }
            }

            return [];
        }

        var (name, os2, head) = (Table("name", MaxNameTable), Table("OS/2", 4096), Table("head", 4096));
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
