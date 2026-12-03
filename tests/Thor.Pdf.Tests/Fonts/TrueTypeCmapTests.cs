// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Buffers.Binary;
using Thor.Pdf.Document;
using Thor.Pdf.Fonts;
using Thor.Pdf.Tests.TestSupport;

namespace Thor.Pdf.Tests.Fonts;

/// <summary>Synthetic fonts holding only the 'cmap' and 'maxp' tables that <see cref="TrueTypeCmap"/> reads.</summary>
public sealed class TrueTypeCmapTests
{
    [Fact]
    public void Format4_MapsGlyphsByDeltaAndByGlyphArray()
    {
        // 'A' to 'C' by delta (glyphs 1 to 3); 'x' and 'y' through the glyph array (glyphs 7 and 0, which is no glyph).
        var cmap = Cmap((3, 1, Format4([(0x41, 0x43, 1 - 0x41, null), (0x78, 0x79, 0, [7, 0])])));
        var glyphs = TrueTypeCmap.ReadGlyphCharacters(Font(cmap, glyphCount: 8));

        Assert.Equal(new string?[] { null, "A", "B", "C", null, null, null, "x" }, glyphs);
    }

    [Fact]
    public void Format12_IsPreferredAndReachesBeyondTheBasicPlane()
    {
        var cmap = Cmap(
            (3, 1, Format4([(0x41, 0x41, 1 - 0x41, null)])),
            (3, 10, Format12([(0x41, 0x42, 1), (0x1F600, 0x1F600, 3)])));
        var glyphs = TrueTypeCmap.ReadGlyphCharacters(Font(cmap, glyphCount: 4));

        Assert.Equal(new string?[] { null, "A", "B", "\U0001F600" }, glyphs);
    }

    /// <summary>The lowest code point wins, but not a control character: fonts often draw U+000D with the space glyph.</summary>
    [Fact]
    public void AGlyphOfSeveralCharacters_TakesTheLowestPrintableOne()
    {
        var cmap = Cmap((3, 1, Format4([(0x0D, 0x0D, 3 - 0x0D, null), (0x20, 0x20, 3 - 0x20, null), (0xA0, 0xA0, 3 - 0xA0, null)])));
        Assert.Equal(" ", TrueTypeCmap.ReadGlyphCharacters(Font(cmap, glyphCount: 4))![3]);
    }

    [Fact]
    public void FontsWithoutUnicodeCmap_GiveNothing()
    {
        Assert.Null(TrueTypeCmap.ReadGlyphCharacters(Font(Cmap((3, 0, Format4([(0xF041, 0xF041, 1, null)]))), glyphCount: 2)));
        Assert.Null(TrueTypeCmap.ReadGlyphCharacters([0, 1, 0, 0, 0, 0]));
        Assert.Null(TrueTypeCmap.ReadGlyphCharacters([]));
    }

    /// <summary>
    /// A cut font gives fewer characters, never other ones: a format 4 table whose arrays are cut is skipped rather
    /// than read with zero starts and deltas. A group spanning all of Unicode stays bounded.
    /// </summary>
    [Fact]
    public void BrokenTables_GiveFewerCharactersButNoWrongOne()
    {
        var font = Font(Cmap((3, 1, Format4([(0x41, 0x5A, 1 - 0x41, null)]))), glyphCount: 30);
        var full = TrueTypeCmap.ReadGlyphCharacters(font)!;
        for (var length = 0; length < font.Length; length++)
        {
            var cut = TrueTypeCmap.ReadGlyphCharacters(font.AsSpan(0, length)) ?? [];
            for (var glyph = 0; glyph < cut.Length; glyph++)
            {
                Assert.True(cut[glyph] is null || (glyph < full.Length && cut[glyph] == full[glyph]), $"length {length}, glyph {glyph}");
            }
        }

        var hostile = Cmap((3, 10, Format12([(0, 0x10FFFF, 0), (0, 0x10FFFF, 0), (0, 0x10FFFF, 0)])));
        Assert.Equal("!", TrueTypeCmap.ReadGlyphCharacters(Font(hostile, glyphCount: 65535))![0x21]);
    }

    /// <summary>
    /// A Type 0 font without ToUnicode whose embedded font maps 'A', 'B' and space to glyphs 1, 2 and 3. A gap of
    /// 0.2 em is no word break once the space advance of 0.6 em is known from the cmap; the default 0.25 em would split.
    /// </summary>
    [Fact]
    public void Type0FontsWithoutToUnicode_ReadTheEmbeddedCmapAndItsSpace()
    {
        using var document = PdfDocument.Open(Type0Document("/Identity", "[<0001> -200 <0002>] TJ"));
        Assert.Equal("AB", document.Pages[0].ExtractText());
    }

    /// <summary>A space the widths do not list would take /DW, 1 em: the default 0.25 em is kept, so the gap splits.</summary>
    [Fact]
    public void Type0FontsWithoutToUnicode_KeepTheDefaultSpaceWhenTheWidthsOmitIt()
    {
        using var document = PdfDocument.Open(Type0Document("/Identity", "[<0001> -200 <0002>] TJ", widths: "[1 [500 500]]"));
        Assert.Equal("A B", document.Pages[0].ExtractText());
    }

    /// <summary>A predefined CMap gives the CIDs the cmap is read through: 90pv-RKSJ-H takes the one-byte codes 0x20 and 0x21 to CIDs 1 and 2.</summary>
    [Fact]
    public void Type0FontsWithoutToUnicode_ReadTheCmapThroughTheCidsOfAPredefinedEncoding()
    {
        using var document = PdfDocument.Open(Type0Document("/Identity", "<2021> Tj", encoding: "/90pv-RKSJ-H"));
        Assert.Equal("AB", document.Pages[0].ExtractText());
    }

    /// <summary>The cmap tells what the glyph is: Japan1 would make CID 1 a space, the font draws an A.</summary>
    [Fact]
    public void Type0FontsWithoutToUnicode_PreferTheCmapToTheDeclaredOrdering()
    {
        using var document = PdfDocument.Open(Type0Document("/Identity", "<0001> Tj", ordering: "Japan1"));
        Assert.Equal("A", document.Pages[0].ExtractText());
    }

    /// <summary>
    /// Without a CIDToGIDMap stream an embedded TrueType font draws glyph = CID, whatever ordering it declares: glyph 4,
    /// past the cmap, must stay unknown rather than become CID 4 of Japan1, a '#'.
    /// </summary>
    [Fact]
    public void Type0FontsWithoutToUnicode_DoNotReadGlyphIdsThroughTheDeclaredOrdering()
    {
        using var document = PdfDocument.Open(Type0Document("/Identity", "<0004> Tj", ordering: "Japan1"));
        Assert.Equal("�", document.Pages[0].ExtractText());
    }

    /// <summary>With a CIDToGIDMap stream the CIDs are the ordering's: CID 4 draws glyph 0, unknown to the cmap, and is Japan1's '#'.</summary>
    [Fact]
    public void Type0FontsWithoutToUnicode_ReadTheOrderingWhenACidToGlyphStreamMapsTheCids()
    {
        using var document = PdfDocument.Open(Type0Document("8 0 R", "<0004> Tj", [0, 0, 0, 0, 0, 0, 0, 0, 0, 0], ordering: "Japan1"));
        Assert.Equal("#", document.Pages[0].ExtractText());
    }

    [Fact]
    public void Type0FontsWithoutToUnicode_FollowACidToGlyphStream()
    {
        // CIDs 1 and 2 draw glyphs 2 and 1; CID 3 is past the map.
        using var document = PdfDocument.Open(Type0Document("8 0 R", "<000100020003> Tj", [0, 0, 0, 2, 0, 1]));
        Assert.Equal("BA�", document.Pages[0].ExtractText());
    }

    /// <summary>CIDs stop at 65535: a 16 MiB map must not size a table of 8 million characters (64 MiB of references).</summary>
    [Fact]
    public void Type0FontsWithoutToUnicode_BoundAHugeCidToGlyphStream()
    {
        var map = new byte[16 << 20];
        map[3] = 1;
        var before = GC.GetAllocatedBytesForCurrentThread();
        using (var document = PdfDocument.Open(Type0Document("8 0 R", "<0001> Tj", map)))
        {
            Assert.Equal("A", document.Pages[0].ExtractText());
        }

        // Decoding the map itself takes about 60 MiB with its growing buffers; an unbounded table would add 64 MiB.
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 96L << 20);
    }

    private static byte[] Type0Document(string cidToGid, string show, byte[]? map = null, string widths = "[1 [500 500 600]]", string encoding = "/Identity-H", string ordering = "Identity")
    {
        var cmap = Cmap((3, 1, Format4([(0x20, 0x20, 3 - 0x20, null), (0x41, 0x42, 1 - 0x41, null)])));
        var builder = new TestPdfBuilder();
        var fontFile = builder.AddStream(Font(cmap, glyphCount: 4));
        var descriptor = builder.Add($"<< /Type /FontDescriptor /FontName /Test /Flags 4 /FontBBox [0 -200 1000 800] /ItalicAngle 0 /Ascent 800 /Descent -200 /CapHeight 700 /StemV 80 /FontFile2 {fontFile} 0 R >>");
        var cidFont = builder.Add($"<< /Type /Font /Subtype /CIDFontType2 /BaseFont /Test /CIDSystemInfo << /Registry (Adobe) /Ordering ({ordering}) /Supplement 0 >> /FontDescriptor {descriptor} 0 R /W {widths} /CIDToGIDMap {cidToGid} >>");
        var font = builder.Add($"<< /Type /Font /Subtype /Type0 /BaseFont /Test /Encoding {encoding} /DescendantFonts [{cidFont} 0 R] >>");
        var content = builder.AddStream($"BT /F1 10 Tf 72 700 Td {show} ET");
        var pages = builder.Reserve();
        var page = builder.Add($"<< /Type /Page /Parent {pages} 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 {font} 0 R >> >> /Contents {content} 0 R >>");
        builder.Set(pages, $"<< /Type /Pages /Kids [{page} 0 R] /Count 1 >>");
        if (map is not null)
        {
            Assert.Equal(8, builder.AddStream(map, compress: true));
        }

        return builder.Build(builder.Add($"<< /Type /Catalog /Pages {pages} 0 R >>"));
    }

    private static byte[] Font(byte[] cmap, int glyphCount)
    {
        byte[] maxp = [0, 0, 0x50, 0, (byte)(glyphCount >> 8), (byte)glyphCount];
        var tables = new (string Tag, byte[] Data)[] { ("cmap", cmap), ("maxp", maxp) };
        var font = new List<byte>();
        Append(font, 0x00010000u, 4);
        Append(font, (uint)tables.Length, 2);
        Append(font, 0, 6);
        var offset = 12 + (16 * tables.Length);
        foreach (var (tag, data) in tables)
        {
            font.AddRange(System.Text.Encoding.ASCII.GetBytes(tag));
            Append(font, 0, 4);
            Append(font, (uint)offset, 4);
            Append(font, (uint)data.Length, 4);
            offset += data.Length;
        }

        foreach (var (_, data) in tables)
        {
            font.AddRange(data);
        }

        return [.. font];
    }

    private static byte[] Cmap(params (int Platform, int Encoding, byte[] Subtable)[] subtables)
    {
        var cmap = new List<byte>();
        Append(cmap, 0, 2);
        Append(cmap, (uint)subtables.Length, 2);
        var offset = 4 + (8 * subtables.Length);
        foreach (var (platform, encoding, subtable) in subtables)
        {
            Append(cmap, (uint)platform, 2);
            Append(cmap, (uint)encoding, 2);
            Append(cmap, (uint)offset, 4);
            offset += subtable.Length;
        }

        foreach (var (_, _, subtable) in subtables)
        {
            cmap.AddRange(subtable);
        }

        return [.. cmap];
    }

    /// <summary>A format 4 subtable; a segment with glyphs reads them from the glyph array, else adds its delta.</summary>
    private static byte[] Format4((int Start, int End, int Delta, int[]? Glyphs)[] segments)
    {
        (int Start, int End, int Delta, int[]? Glyphs)[] all = [.. segments, (0xFFFF, 0xFFFF, 1, null)];
        var segX2 = 2 * all.Length;
        var glyphArray = new List<int>();
        var rangeOffsets = new int[all.Length];
        for (var i = 0; i < all.Length; i++)
        {
            if (all[i].Glyphs is { } glyphs)
            {
                // From the idRangeOffset slot of segment i to its first glyph in the array that follows the offsets.
                rangeOffsets[i] = (2 * (all.Length - i)) + (2 * glyphArray.Count);
                glyphArray.AddRange(glyphs);
            }
        }

        var table = new List<byte>();
        Append(table, 4, 2);
        Append(table, (uint)(16 + (8 * all.Length) + (2 * glyphArray.Count)), 2);
        Append(table, 0, 2);
        Append(table, (uint)segX2, 2);
        Append(table, 0, 6);
        foreach (var segment in all)
        {
            Append(table, (uint)segment.End, 2);
        }

        Append(table, 0, 2);
        foreach (var segment in all)
        {
            Append(table, (uint)segment.Start, 2);
        }

        foreach (var segment in all)
        {
            Append(table, (uint)(segment.Delta & 0xFFFF), 2);
        }

        foreach (var offset in rangeOffsets)
        {
            Append(table, (uint)offset, 2);
        }

        foreach (var glyph in glyphArray)
        {
            Append(table, (uint)glyph, 2);
        }

        return [.. table];
    }

    private static byte[] Format12((int Start, int End, int Glyph)[] groups)
    {
        var table = new List<byte>();
        Append(table, 12, 2);
        Append(table, 0, 2);
        Append(table, (uint)(16 + (12 * groups.Length)), 4);
        Append(table, 0, 4);
        Append(table, (uint)groups.Length, 4);
        foreach (var (start, end, glyph) in groups)
        {
            Append(table, (uint)start, 4);
            Append(table, (uint)end, 4);
            Append(table, (uint)glyph, 4);
        }

        return [.. table];
    }

    private static void Append(List<byte> target, uint value, int size)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        if (size == 6)
        {
            target.AddRange(new byte[6]);
            return;
        }

        target.AddRange(bytes[(4 - size)..].ToArray());
    }
}
