// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Thor.Pdf.Document;
using Thor.Pdf.Html;

namespace Thor.Pdf.Tests.Html;

/// <summary>Fonts of HTML conversion found in font directories, by family or <c>local()</c>, WOFF files, and PDF/A-2b output.</summary>
public sealed class HtmlFontTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("thorpdf-fonts-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static string Fixture(string folder, string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", folder, name);

    private string Fonts => Path.Combine(_directory, "fonts");

    private void CopyFont(string fixture, string name)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(Fonts, name))!);
        File.Copy(Fixture("Fonts", fixture), Path.Combine(Fonts, name), overwrite: true);
    }

    private static PdfDocument Reread(PdfDocument document, string? name = null)
    {
        using (document)
        {
            using var output = new MemoryStream();
            document.Save(output);
            if (name is not null && Environment.GetEnvironmentVariable("THORPDF_PDFA_DIR") is { Length: > 0 } folder)
            {
                File.WriteAllBytes(Path.Combine(folder, name + ".pdf"), output.ToArray());
            }

            return PdfDocument.Open(output.ToArray());
        }
    }

    private static string[] FontNames(PdfDocument document) =>
        [.. document.Pages[0].GetText().Glyphs.Where(glyph => !glyph.IsWhitespace).Select(glyph => glyph.FontName.Split('+')[^1])];

    [Fact]
    public void AFamily_IsFoundInTheFontDirectories_InSubdirectories_ByEitherName()
    {
        CopyFont("test-glyf.ttf", "a.ttf");
        CopyFont("test-cff.otf", Path.Combine("sub", "b.otf"));
        File.WriteAllText(Path.Combine(Fonts, "broken.ttf"), "not a font");
        var html = "<p style='font-family: Missing, thortestglyf'>a</p><p style='font-family: \"ThorTestCff\"'>b</p><p>c</p>";

        using var document = Reread(HtmlConverter.Convert(html, new HtmlConversionOptions { FontDirectories = [Fonts] }));

        Assert.Equal(["ThorTestGlyf-Regular", "ThorTestCff-Regular", "Times-Roman"], FontNames(document));
    }

    [Fact]
    public void TheIndexKeptBetweenConversions_SeesFontsAddedOrRemovedInASubdirectory()
    {
        CopyFont("test-glyf.ttf", Path.Combine("sub", "a.ttf"));
        var html = "<p style='font-family: ThorTestGlyf'>a</p><p style='font-family: ThorTestCff'>b</p>";
        var options = new HtmlConversionOptions { FontDirectories = [Fonts] };

        using var first = Reread(HtmlConverter.Convert(html, options));
        CopyFont("test-cff.otf", Path.Combine("sub", "b.otf"));
        using var added = Reread(HtmlConverter.Convert(html, options));
        File.Delete(Path.Combine(Fonts, "sub", "a.ttf"));
        using var removed = Reread(HtmlConverter.Convert(html, options));

        Assert.Equal(["ThorTestGlyf-Regular", "Times-Roman"], FontNames(first));
        Assert.Equal(["ThorTestGlyf-Regular", "ThorTestCff-Regular"], FontNames(added));
        Assert.Equal(["Times-Roman", "ThorTestCff-Regular"], FontNames(removed));
    }

    [Fact]
    public void WithoutFontDirectories_AFamilyIsNotLookedFor()
    {
        CopyFont("test-glyf.ttf", "a.ttf");

        using var document = Reread(HtmlConverter.Convert("<p style='font-family: ThorTestGlyf'>a</p>"));

        Assert.Equal(["Times-Roman"], FontNames(document));
    }

    [Fact]
    public void LocalSources_AreFoundByFullOrPostScriptName()
    {
        CopyFont("test-cff.otf", "b.otf");
        var html = "<style>@font-face { font-family: F; src: local('Nothing'), local(ThorTestCff-Regular), url(none.ttf) }</style><p style='font-family: F'>b</p>";

        using var document = Reread(HtmlConverter.Convert(html, new HtmlConversionOptions { FontDirectories = [Fonts] }));
        using var without = Reread(HtmlConverter.Convert(html));

        Assert.Equal(["ThorTestCff-Regular"], FontNames(document));
        Assert.Equal(["Times-Roman"], FontNames(without));
    }

    [Fact]
    public void WoffFiles_AreRead()
    {
        Directory.CreateDirectory(Fonts);
        File.WriteAllBytes(Path.Combine(Fonts, "f.woff"), Woff(File.ReadAllBytes(Fixture("Fonts", "test-glyf.ttf"))));
        File.WriteAllBytes(Path.Combine(Fonts, "cut.woff"), Woff(File.ReadAllBytes(Fixture("Fonts", "test-cff.otf")))[..60]);
        var html = "<style>@font-face { font-family: F; src: url(fonts/cut.woff) format('woff'), url(fonts/f.woff) format('woff') }</style><p style='font-family: F'>Hello</p>";

        using var document = Reread(HtmlConverter.Convert(html, new HtmlConversionOptions { BaseDirectory = _directory }));

        Assert.All(FontNames(document), name => Assert.Equal("ThorTestGlyf-Regular", name));
        Assert.Equal("Hello", document.ExtractText().Trim());
    }

    [Fact]
    public void WithoutFontDirectories_AFaceWithOnlyLocalSources_DoesNotHideTheOthers()
    {
        CopyFont("test-glyf.ttf", "f.ttf");
        var html = "<style>@font-face { font-family: F; font-weight: bold; src: local('F Bold') } @font-face { font-family: F; src: url(fonts/f.ttf) }</style>" +
            "<p style='font-family: F'><b>x</b></p>";

        using var document = Reread(HtmlConverter.Convert(html, new HtmlConversionOptions { BaseDirectory = _directory }));

        Assert.Equal(["ThorTestGlyf-Regular"], FontNames(document));
    }

    [Fact]
    public void BrokenWoffFiles_AreNotUnpacked()
    {
        var woff = Woff(File.ReadAllBytes(Fixture("Fonts", "test-glyf.ttf")));
        Assert.NotNull(WoffFont.Unpack(woff, 1 << 20));
        Assert.Null(WoffFont.Unpack(woff, 100)); // Larger than allowed.

        var empty = (byte[])woff.Clone();
        BinaryPrimitives.WriteUInt16BigEndian(empty.AsSpan(12), 0);
        Assert.Null(WoffFont.Unpack(empty, 1 << 20));

        var inHeader = (byte[])woff.Clone();
        BinaryPrimitives.WriteInt32BigEndian(inHeader.AsSpan(44 + 4), 10); // A table offset inside the header.
        Assert.Null(WoffFont.Unpack(inHeader, 1 << 20));

        var compressedAt = Enumerable.Range(0, BinaryPrimitives.ReadUInt16BigEndian(woff.AsSpan(12))).Select(i => 44 + (20 * i))
            .First(entry => BinaryPrimitives.ReadInt32BigEndian(woff.AsSpan(entry + 8)) < BinaryPrimitives.ReadInt32BigEndian(woff.AsSpan(entry + 12)));
        var badZlib = (byte[])woff.Clone();
        badZlib.AsSpan(BinaryPrimitives.ReadInt32BigEndian(woff.AsSpan(compressedAt + 4)), 4).Fill(0xFF);
        Assert.Null(WoffFont.Unpack(badZlib, 1 << 20));
    }

    [Theory]
    [InlineData(PdfConformance.PdfA2b, "2")]
    [InlineData(PdfConformance.PdfA3b, "3")]
    public void PdfA_EmbedsEveryFont_DrawsUnknownCharactersInIt_AndShowsTheAltOfCmykImages(PdfConformance conformance, string part)
    {
        CopyFont("test-glyf.ttf", "a.ttf");
        File.Copy(Fixture("Images", "pil-cmyk.jpg"), Path.Combine(_directory, "cmyk.jpg"));
        File.Copy(Fixture("Images", "pil-rgba8.png"), Path.Combine(_directory, "rgba.png"));
        var html = "<title>Report</title><style>body { font-family: ThorTestGlyf, sans-serif }</style>" +
            "<h1>Hello</h1><p><a href='https://example.com/'>link</a> ア <img src=cmyk.jpg alt=CMYK> <img src=rgba.png alt=RGBA></p>";
        var options = new HtmlConversionOptions { BaseDirectory = _directory, FontDirectories = [Fonts], Conformance = conformance };

        using var document = Reread(HtmlConverter.Convert(html, options), "html-pdfa" + part);

        Assert.All(FontNames(document), name => Assert.Equal("ThorTestGlyf-Regular", name));
        Assert.Equal("Hello\nlink ? CMYK", document.ExtractText().Trim().Replace("\r", string.Empty, StringComparison.Ordinal));
        var xmp = Encoding.UTF8.GetString(document.GetXmpMetadata()!);
        Assert.Contains($"<pdfaid:part>{part}</pdfaid:part>", xmp, StringComparison.Ordinal);
        Assert.Contains("Report", xmp, StringComparison.Ordinal);
        Assert.NotNull(document.Catalog["OutputIntents"]);
    }

    [Fact]
    public void PdfA2b_WithoutAnEmbeddableFontForTheText_Fails()
    {
        var options = new HtmlConversionOptions { Conformance = PdfConformance.PdfA2b };

        var error = Assert.Throws<InvalidOperationException>(() => HtmlConverter.Convert("<p>text</p>", options).Dispose());

        Assert.Contains("FontDirectories", error.Message, StringComparison.Ordinal);
        HtmlConverter.Convert("<div style='height: 10px; background: red'></div>", options).Dispose();
    }

    [Fact]
    public void SystemFontDirectories_AreThoseThatExist()
    {
        Assert.All(HtmlConversionOptions.SystemFontDirectories, directory => Assert.True(Directory.Exists(directory)));
        if (OperatingSystem.IsWindows())
        {
            Assert.Contains(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), HtmlConversionOptions.SystemFontDirectories);
        }
    }

    [Fact]
    public void WithSystemFonts_TheStandardFontsAreReplaced_WhenTheSystemHasArialTimesAndCourier()
    {
        var fonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        if (!OperatingSystem.IsWindows() || !new[] { "arial.ttf", "arialbd.ttf", "times.ttf", "cour.ttf" }.All(name => File.Exists(Path.Combine(fonts, name))))
        {
            return;
        }

        var html = "<p style='font-family: sans-serif'>a<b>b</b></p><p>c</p><p style='font-family: monospace'>d</p><p style='font-family: Verdana, Helvetica'>e</p>";
        var options = new HtmlConversionOptions { FontDirectories = HtmlConversionOptions.SystemFontDirectories, Conformance = PdfConformance.PdfA2b };

        using var document = Reread(HtmlConverter.Convert(html, options), "html-pdfa-system");

        Assert.Equal(["ArialMT", "Arial-BoldMT", "TimesNewRomanPSMT", "CourierNewPSMT", "Verdana"], FontNames(document));
    }

    /// <summary>A WOFF 1.0 file of the font <paramref name="sfnt"/>, its tables compressed.</summary>
    [Fact]
    public void AQuestionMark_StandingForAMissingCharacter_IsDrawnInTheTextsFont()
    {
        CopyFont("test-glyf.ttf", "a.ttf");

        using var document = Reread(HtmlConverter.Convert("<p style='font-family: ThorTestGlyf'>a☺b</p>", new HtmlConversionOptions { FontDirectories = [Fonts] }));

        Assert.Equal("a?b", document.ExtractText().Trim());
        Assert.All(FontNames(document), name => Assert.Equal("ThorTestGlyf-Regular", name));
    }

    [Fact]
    public void ACharacterNoFontOfTheListShows_IsTakenFromAnotherFontOfTheDirectories()
    {
        CopyFont("test-glyf.ttf", "a.ttf");
        CopyFont("test-cff.otf", "b.otf");

        using var document = Reread(HtmlConverter.Convert("<p>a中𝐀</p>", new HtmlConversionOptions { FontDirectories = [Fonts] }));

        Assert.Equal("a中𝐀", document.ExtractText().Trim());
        Assert.Equal(["Times-Roman", "ThorTestGlyf-Regular", "ThorTestGlyf-Regular"], FontNames(document)); // The first file by path.
    }

    [Fact]
    public void ACharacterIsTakenFromAFontOfACollection_ThatIsNotItsFirst()
    {
        Directory.CreateDirectory(Fonts);
        File.WriteAllBytes(Path.Combine(Fonts, "both.ttc"), Collection(File.ReadAllBytes(Fixture("Fonts", "test-cid.otf")), File.ReadAllBytes(Fixture("Fonts", "test-cff.otf"))));

        using var document = Reread(HtmlConverter.Convert("<p>Ω</p>", new HtmlConversionOptions { FontDirectories = [Fonts], Conformance = PdfConformance.PdfA2b }));

        Assert.Equal("Ω", document.ExtractText().Trim());
        Assert.Equal(["ThorTestCff-Regular"], FontNames(document));
    }

    [Fact]
    public void Collections_AreIndexedFontByFont_AndTheirFirstFontIsReadFromAUrl()
    {
        Directory.CreateDirectory(Fonts);
        File.WriteAllBytes(Path.Combine(Fonts, "both.ttc"), Collection(File.ReadAllBytes(Fixture("Fonts", "test-glyf.ttf")), File.ReadAllBytes(Fixture("Fonts", "test-cff.otf"))));
        var html = "<style>@font-face { font-family: F; src: url(fonts/both.ttc) }</style>"
            + "<p style='font-family: ThorTestCff'>b</p><p style='font-family: ThorTestGlyf'>a</p><p style='font-family: F'>c</p>";

        using var document = Reread(HtmlConverter.Convert(html, new HtmlConversionOptions { FontDirectories = [Fonts], BaseDirectory = _directory }));

        Assert.Equal(["ThorTestCff-Regular", "ThorTestGlyf-Regular", "ThorTestGlyf-Regular"], FontNames(document));
        Assert.Equal(["b", "a", "c"], Lines(document));
    }

    [Fact]
    public void CutCollections_GiveNoFont()
    {
        var collection = Collection(File.ReadAllBytes(Fixture("Fonts", "test-glyf.ttf")));

        Assert.NotNull(FontCollection.Extract(collection, 0));
        Assert.Null(FontCollection.Extract(collection, 1));
        Assert.Null(FontCollection.Extract(collection.AsSpan(0, 200), 0));
        Assert.Null(FontCollection.Extract(collection.AsSpan(0, 14), 0));
        Assert.Empty(FontCollection.Offsets("ttcf"u8));
    }

    [Fact]
    public void AFaceLighterOrMoreUprightThanTheText_IsDrawnBoldOrSlanted()
    {
        CopyFont("test-glyf.ttf", "a.ttf");
        var html = "<div style='font-family: ThorTestGlyf; color: red'><p>a</p><p style='font-weight: 600'>a</p><p><b>a</b></p><p><i>a</i></p></div>";

        using var document = Reread(HtmlConverter.Convert(html, new HtmlConversionOptions { FontDirectories = [Fonts] }));
        var content = Content(document);

        Assert.Equal(1, Count(content, "2 Tr"));
        Assert.Equal(1, Count(content, "1 0 0.25 1 "));
        Assert.Equal(3, Count(content, "1 0 0 1 ")); // Normal, 600 (not 200 heavier than the face) and bold.
        Assert.Contains("1 0 0 RG", content, StringComparison.Ordinal); // The outline has the text's colour.
        Assert.All(FontNames(document), name => Assert.Equal("ThorTestGlyf-Regular", name));
        Assert.Equal(["a", "a", "a", "a"], Lines(document));
    }

    [Fact]
    public void StandardFonts_AreNeverImitated()
    {
        using var document = Reread(HtmlConverter.Convert("<p><b><i>a</i></b></p>"));
        var content = Content(document);

        Assert.DoesNotContain("2 Tr", content, StringComparison.Ordinal);
        Assert.DoesNotContain("0.25 1 ", content, StringComparison.Ordinal);
        Assert.Equal(["Times-BoldItalic"], FontNames(document));
    }

    [Fact]
    public void Woff2Files_AreRead_TransformedOrNot_AndCutOnesAreSkipped()
    {
        Directory.CreateDirectory(Fonts);
        File.Copy(Fixture("Fonts", "test-glyf.woff2"), Path.Combine(Fonts, "glyf.woff2"));
        File.Copy(Fixture("Fonts", "test-cff.woff2"), Path.Combine(Fonts, "cff.woff2"));
        File.WriteAllBytes(Path.Combine(Fonts, "cut.woff2"), File.ReadAllBytes(Fixture("Fonts", "test-glyf.woff2"))[..300]);
        var html = "<style>@font-face { font-family: G; src: url(fonts/cut.woff2), url(fonts/glyf.woff2) format('woff2') }"
            + "@font-face { font-family: C; src: url(fonts/cff.woff2) }</style><p style='font-family: G'>Hé</p><p style='font-family: C'>b</p>";

        using var document = Reread(HtmlConverter.Convert(html, new HtmlConversionOptions { BaseDirectory = _directory }));

        Assert.Equal(["ThorTestGlyf-Regular", "ThorTestGlyf-Regular", "ThorTestCff-Regular"], FontNames(document));
        Assert.Equal(["Hé", "b"], Lines(document));
    }

    [Theory]
    [InlineData("test-glyf")]
    [InlineData("test-cff")]
    public void Woff2Files_UnpackToTheTablesOfTheFontTheyWereMadeFrom(string name)
    {
        var original = Tables(File.ReadAllBytes(Fixture("Fonts", name + (name == "test-cff" ? ".otf" : ".ttf"))));
        var unpacked = Tables(Woff2Font.Unpack(File.ReadAllBytes(Fixture("Fonts", name + ".woff2")), 1 << 20)!);

        Assert.Equal(original.Keys.Order(), unpacked.Keys.Order());
        foreach (var tag in original.Keys.Where(tag => tag is not ("glyf" or "loca" or "head")))
        {
            Assert.True(original[tag].SequenceEqual(unpacked[tag]), tag);
        }

        Assert.True(original["head"].AsSpan(18, 32).SequenceEqual(unpacked["head"].AsSpan(18, 32))); // But the checksum adjustment, flags (WOFF2 sets bit 11) and loca format.
        Assert.Null(Woff2Font.Unpack(File.ReadAllBytes(Fixture("Fonts", name + ".woff2")), 1000)); // Larger than allowed.
    }

    [Fact]
    public void Woff2Glyphs_HaveTheOutlinesOfTheOriginalGlyphs()
    {
        var original = Tables(File.ReadAllBytes(Fixture("Fonts", "test-glyf.ttf")));
        var unpacked = Tables(Woff2Font.Unpack(File.ReadAllBytes(Fixture("Fonts", "test-glyf.woff2")), 1 << 20)!);
        var glyphs = BinaryPrimitives.ReadUInt16BigEndian(original["maxp"].AsSpan(4));
        var longOffsets = BinaryPrimitives.ReadInt16BigEndian(original["head"].AsSpan(50)) == 1;

        for (var g = 0; g < glyphs; g++)
        {
            Assert.Equal(Outline(original["glyf"], original["loca"], longOffsets, g), Outline(unpacked["glyf"], unpacked["loca"], true, g));
        }
    }

    // A glyph's contour ends, on-curve flags and absolute points, or its components' bytes for a composite glyph.
    private static string Outline(byte[] glyf, byte[] loca, bool longOffsets, int glyph)
    {
        int Offset(int g) => longOffsets ? BinaryPrimitives.ReadInt32BigEndian(loca.AsSpan(4 * g)) : 2 * BinaryPrimitives.ReadUInt16BigEndian(loca.AsSpan(2 * g));
        var (start, end) = (Offset(glyph), Offset(glyph + 1));
        if (start == end)
        {
            return "empty";
        }

        var data = glyf.AsSpan(start, end - start).ToArray();
        var contours = BinaryPrimitives.ReadInt16BigEndian(data);
        var box = Convert.ToHexString(data, 2, 8);
        if (contours < 0)
        {
            return box + " composite " + Convert.ToHexString(data, 10, data.Length - 10).TrimEnd('0');
        }

        var ends = Enumerable.Range(0, contours).Select(c => BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(10 + (2 * c)))).ToArray();
        var at = 10 + (2 * contours);
        at += 2 + BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(at));
        var count = ends[^1] + 1;
        var flags = new List<byte>();
        while (flags.Count < count)
        {
            var flag = data[at++];
            flags.Add(flag);
            for (var repeat = (flag & 8) != 0 ? data[at++] : 0; repeat > 0; repeat--)
            {
                flags.Add(flag);
            }
        }

        int[] Coordinates(int shortBit, int sameBit)
        {
            var (values, value) = (new int[count], 0);
            for (var i = 0; i < count; i++)
            {
                var flag = flags[i];
                value += (flag & shortBit) != 0 ? ((flag & sameBit) != 0 ? data[at++] : -data[at++])
                    : (flag & sameBit) != 0 ? 0 : BinaryPrimitives.ReadInt16BigEndian(data.AsSpan((at += 2) - 2));
                values[i] = value;
            }

            return values;
        }

        var xs = Coordinates(2, 16);
        var ys = Coordinates(4, 32);
        return $"{box} {string.Join(',', ends)} " + string.Join(' ', Enumerable.Range(0, count).Select(i => $"{flags[i] & 1}:{xs[i]},{ys[i]}"));
    }

    private static Dictionary<string, byte[]> Tables(byte[] sfnt)
    {
        var tables = new Dictionary<string, byte[]>();
        for (var i = 0; i < BinaryPrimitives.ReadUInt16BigEndian(sfnt.AsSpan(4)); i++)
        {
            var entry = sfnt.AsSpan(12 + (16 * i));
            var (offset, length) = (BinaryPrimitives.ReadInt32BigEndian(entry[8..]), BinaryPrimitives.ReadInt32BigEndian(entry[12..]));
            tables[Encoding.ASCII.GetString(entry[..4])] = sfnt[offset..(offset + length)];
        }

        return tables;
    }

    private static string[] Lines(PdfDocument document) => document.ExtractText().Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static int Count(string text, string part) => (text.Length - text.Replace(part, string.Empty, StringComparison.Ordinal).Length) / part.Length;

    private static string Content(PdfDocument document)
    {
        var tree = (Thor.Pdf.Model.PdfDictionary)document.Resolve(document.Catalog["Pages"]!);
        var page = (Thor.Pdf.Model.PdfDictionary)document.Resolve(((Thor.Pdf.Model.PdfArray)document.Resolve(tree["Kids"]!))[0]);
        var contents = document.Resolve(page["Contents"]!);
        var items = contents is Thor.Pdf.Model.PdfArray array ? array.ToArray() : [contents];
        return string.Concat(items.Select(item => Encoding.ASCII.GetString(((Thor.Pdf.Model.PdfStream)document.Resolve(item)).GetData())));
    }

    // A collection of fonts, their tables copied after the header and table directories, offsets from its start.
    internal static byte[] Collection(params byte[][] fonts)
    {
        var output = new MemoryStream();
        var header = new byte[12 + (4 * fonts.Length)];
        "ttcf"u8.CopyTo(header);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), 0x00010000);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(8), fonts.Length);
        output.Write(header);
        var directories = new List<(long At, byte[] Directory)>();
        foreach (var font in fonts)
        {
            var count = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(4));
            directories.Add((output.Length, font[..(12 + (16 * count))]));
            output.Write(new byte[12 + (16 * count)]);
        }

        for (var f = 0; f < fonts.Length; f++)
        {
            var (at, directory) = directories[f];
            BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(12 + (4 * f)), (int)at);
            for (var i = 0; i < BinaryPrimitives.ReadUInt16BigEndian(directory.AsSpan(4)); i++)
            {
                var entry = directory.AsSpan(12 + (16 * i));
                var (offset, length) = (BinaryPrimitives.ReadInt32BigEndian(entry[8..]), BinaryPrimitives.ReadInt32BigEndian(entry[12..]));
                BinaryPrimitives.WriteInt32BigEndian(entry[8..], (int)output.Length);
                output.Write(fonts[f], offset, length);
                output.Write(new byte[(4 - (length % 4)) % 4]);
            }
        }

        var bytes = output.ToArray();
        header.CopyTo(bytes, 0);
        foreach (var (at, directory) in directories)
        {
            directory.CopyTo(bytes, at);
        }

        return bytes;
    }

    private static byte[] Woff(byte[] sfnt)
    {
        var count = BinaryPrimitives.ReadUInt16BigEndian(sfnt.AsSpan(4));
        var tables = new List<(uint Tag, uint Checksum, byte[] Data, int Length)>();
        for (var i = 0; i < count; i++)
        {
            var entry = sfnt.AsSpan(12 + (16 * i));
            var (offset, length) = (BinaryPrimitives.ReadInt32BigEndian(entry[8..]), BinaryPrimitives.ReadInt32BigEndian(entry[12..]));
            using var compressed = new MemoryStream();
            using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
            {
                zlib.Write(sfnt, offset, length);
            }

            var data = compressed.Length < length ? compressed.ToArray() : sfnt[offset..(offset + length)];
            tables.Add((BinaryPrimitives.ReadUInt32BigEndian(entry), BinaryPrimitives.ReadUInt32BigEndian(entry[4..]), data, length));
        }

        var output = new MemoryStream();
        var header = new byte[44 + (20 * count)];
        "wOFF"u8.CopyTo(header);
        sfnt.AsSpan(0, 4).CopyTo(header.AsSpan(4));
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(12), count);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(16), sfnt.Length);
        output.Write(header);
        for (var i = 0; i < count; i++)
        {
            var (tag, checksum, data, length) = tables[i];
            var entry = header.AsSpan(44 + (20 * i));
            BinaryPrimitives.WriteUInt32BigEndian(entry, tag);
            BinaryPrimitives.WriteInt32BigEndian(entry[4..], (int)output.Length);
            BinaryPrimitives.WriteInt32BigEndian(entry[8..], data.Length);
            BinaryPrimitives.WriteInt32BigEndian(entry[12..], length);
            BinaryPrimitives.WriteUInt32BigEndian(entry[16..], checksum);
            output.Write(data);
            output.Write(new byte[(4 - (data.Length % 4)) % 4]);
        }

        var bytes = output.ToArray();
        header.CopyTo(bytes, 0);
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(8), bytes.Length);
        return bytes;
    }
}
