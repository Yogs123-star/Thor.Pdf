// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Text;
using Thor.Pdf.Document;
using Thor.Pdf.Drawing;
using Thor.Pdf.Fonts;
using Thor.Pdf.Model;
using Thor.Pdf.Tests.TestSupport;

namespace Thor.Pdf.Tests.Drawing;

/// <summary>
/// Text is drawn with embedded TrueType and OpenType fonts (Fixtures/Fonts, made by Fixtures/src/fonts.py), subset on
/// save, measured from hmtx, and read back through the ToUnicode CMap.
/// </summary>
public sealed class EmbeddedFontTests
{
    // Accent (composite glyph in the TrueType font), euro, Greek, CJK and a character outside the basic plane.
    private const string Unicode = "Hello é € Ω 中 \U0001D400!";

    private static readonly PdfEmbeddedFont Glyf = PdfEmbeddedFont.FromFile(FixturePath("test-glyf.ttf"));

    private static readonly PdfEmbeddedFont Cff = PdfEmbeddedFont.FromFile(FixturePath("test-cff.otf"));

    private static string FixturePath(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "Fonts", name);

    private static byte[] Save(PdfDocument document, PdfSaveOptions? options = null)
    {
        using var output = new MemoryStream();
        document.Save(output, options);
        return output.ToArray();
    }

    private static PdfDocument Drawn(Action<PdfCanvas> draw)
    {
        using var document = PdfDocument.Create();
        document.AddBlankPage(400, 200);
        using (var canvas = document.DrawOnPage(0))
        {
            draw(canvas);
        }

        return PdfDocument.Open(Save(document));
    }

    private static PdfDictionary PageObject(PdfDocument document, int index = 0)
    {
        var tree = (PdfDictionary)document.Resolve(document.Catalog["Pages"]!);
        return (PdfDictionary)document.Resolve(((PdfArray)document.Resolve(tree["Kids"]!))[index]);
    }

    private static PdfDictionary Type0(PdfDocument document)
    {
        var page = PageObject(document);
        var fonts = (PdfDictionary)document.Resolve(((PdfDictionary)document.Resolve(page["Resources"]!))["Font"]!);
        return (PdfDictionary)document.Resolve(fonts.Single().Value);
    }

    private static PdfDictionary Descendant(PdfDocument document) =>
        (PdfDictionary)document.Resolve(((PdfArray)document.Resolve(Type0(document)["DescendantFonts"]!))[0]);

    private static PdfDictionary Descriptor(PdfDocument document) => (PdfDictionary)document.Resolve(Descendant(document)["FontDescriptor"]!);

    /// <summary>The length of each glyph of a TrueType font file, from its loca table.</summary>
    private static int[] GlyphLengths(byte[] font)
    {
        var loca = TrueTypeCmap.FindTable(font, "loca"u8);
        var isLong = TrueTypeCmap.U16(TrueTypeCmap.FindTable(font, "head"u8), 50) == 1;
        var count = TrueTypeCmap.U16(TrueTypeCmap.FindTable(font, "maxp"u8), 4);
        var lengths = new int[count];
        for (var i = 0; i < count; i++)
        {
            lengths[i] = isLong
                ? (int)(TrueTypeCmap.U32(loca, (4 * i) + 4) - TrueTypeCmap.U32(loca, 4 * i))
                : 2 * (TrueTypeCmap.U16(loca, (2 * i) + 2) - TrueTypeCmap.U16(loca, 2 * i));
        }

        return lengths;
    }

    private static int GlyphOf(PdfEmbeddedFont font, string character)
    {
        Assert.Equal(character.Length, font.NextGlyph(character, 0, out var glyph));
        return glyph;
    }

    [Fact]
    public void TheFonts_GiveTheirPostScriptNames()
    {
        Assert.Equal("ThorTestGlyf-Regular", Glyf.Name);
        Assert.Equal("ThorTestCff-Regular", Cff.Name);
    }

    [Theory]
    [InlineData("test-glyf.ttf")]
    [InlineData("test-cff.otf")]
    public void UnicodeText_IsReadBackIdentical(string file)
    {
        var font = PdfEmbeddedFont.FromFile(FixturePath(file));
        using var reread = Drawn(canvas => canvas.DrawText(Unicode, font, 12, 20, 100));

        Assert.Equal(Unicode, reread.Pages[0].ExtractText().Trim());
    }

    [Fact]
    public void TheMeasure_IsTheSumOfTheHmtxAdvances()
    {
        // fonts.py: space 250, CJK 1000, other characters 300 + (code * 37) % 500, on 1000 units per em.
        Assert.Equal((300 + (0x41 * 37 % 500) + 250 + 1000) * 12 / 1000.0, Glyf.MeasureText("A 中", 12), 9);
        Assert.Equal(Glyf.MeasureText(Unicode, 9.7), Cff.MeasureText(Unicode, 9.7), 9);
    }

    [Fact]
    public void TheGlyphsOfReadText_AreWhereTheyWereDrawn()
    {
        using var reread = Drawn(canvas => canvas.DrawText("Hello", Glyf, 9.7, 50.3, 80));

        var glyphs = reread.Pages[0].GetText().Glyphs;
        Assert.Equal(5, glyphs.Count);
        Assert.Equal(50.3, glyphs[0].Bounds.Left, 6);
        Assert.Equal(50.3 + Glyf.MeasureText("Hello", 9.7), glyphs[4].Bounds.Right, 6);
    }

    [Fact]
    public void TheFont_IsAType0FontWithIdentityEncodingWidthsAndDescriptor()
    {
        using var reread = Drawn(canvas => canvas.DrawText("ba", Glyf, 10, 10, 10));

        var font = Type0(reread);
        Assert.Equal(new PdfName("Type0"), font["Subtype"]!);
        Assert.Equal(new PdfName("Identity-H"), font["Encoding"]!);
        var name = ((PdfName)font["BaseFont"]!).Value;
        Assert.Matches("^[A-Z]{6}\\+ThorTestGlyf-Regular$", name);
        var descendant = Descendant(reread);
        Assert.Equal(new PdfName("CIDFontType2"), descendant["Subtype"]!);
        Assert.IsType<PdfStream>(reread.Resolve(descendant["CIDToGIDMap"]!));
        Assert.Equal(new PdfName(name), descendant["BaseFont"]!);

        // a and b are consecutive glyphs: one run, in glyph order.
        var widths = ((PdfArray)reread.Resolve(descendant["W"]!)).ToArray();
        Assert.Equal(2, widths.Length);
        Assert.Equal(GlyphOf(Glyf, "a"), ((PdfNumber)widths[0]).Value);
        Assert.Equal([Glyf.Width(GlyphOf(Glyf, "a")), Glyf.Width(GlyphOf(Glyf, "b"))], ((PdfArray)widths[1]).Select(w => ((PdfNumber)w).Value));

        var descriptor = Descriptor(reread);
        Assert.Equal(new PdfName(name), descriptor["FontName"]!);
        Assert.Equal(800, ((PdfNumber)descriptor["Ascent"]!).Value);
        Assert.Equal(-200, ((PdfNumber)descriptor["Descent"]!).Value);
        Assert.Equal(700, ((PdfNumber)descriptor["CapHeight"]!).Value);
        Assert.Equal(4, ((PdfNumber)descriptor["Flags"]!).Value);
        Assert.True(descriptor.ContainsKey("FontFile2"));
    }

    [Fact]
    public void TheTrueTypeFont_IsSubsetToTheGlyphsDrawnAndTheComponentsTheyUse()
    {
        using var reread = Drawn(canvas => canvas.DrawText("Aé", Glyf, 10, 10, 10));

        var file = (PdfStream)reread.Resolve(Descriptor(reread)["FontFile2"]!);
        var data = file.GetData();
        Assert.Equal(data.Length, ((PdfNumber)file.Dictionary["Length1"]!).Value);
        Assert.True(data.Length < File.ReadAllBytes(FixturePath("test-glyf.ttf")).Length);
        var acute = Glyf.GlyphCount - 1; // The last glyph of fonts.py, reached by no character.
        int[] kept = [0, GlyphOf(Glyf, "A"), GlyphOf(Glyf, "e"), GlyphOf(Glyf, "é"), acute];
        Assert.Equal(kept.Order(), kept);

        // The kept glyphs are numbered again in order, every one with its outline and its advance.
        Assert.All(GlyphLengths(data), length => Assert.True(length > 0));
        Assert.Equal(kept.Length, GlyphLengths(data).Length);
        var map = CidToGid(reread);
        Assert.Equal(kept.Max() + 1, map.Length);
        Assert.Equal(Enumerable.Range(0, kept.Length), kept.Select(glyph => map[glyph]));
        Assert.All(Enumerable.Range(0, map.Length).Except(kept), cid => Assert.Equal(0, map[cid]));
        var hmtx = TrueTypeCmap.FindTable(data, "hmtx"u8).ToArray();
        Assert.Equal(kept.Select(Glyf.Width), Enumerable.Range(0, kept.Length).Select(i => (double)TrueTypeCmap.U16(hmtx, 4 * i)));

        // The composite é names its components by their new ids: e is glyph 2, acute glyph 4.
        var glyf = TrueTypeCmap.FindTable(data, "glyf"u8);
        var eacute = GlyphLengths(data).Take(3).Sum();
        Assert.Equal(0xFFFF, TrueTypeCmap.U16(glyf, eacute)); // -1 contours: composite.
        Assert.Equal(2, TrueTypeCmap.U16(glyf, eacute + 12));
        var second = eacute + 10 + 4 + 2; // Flags, glyph, two byte arguments (fonts.py offsets fit in a byte).
        Assert.Equal(4, TrueTypeCmap.U16(glyf, second + 2));
    }

    private static int[] CidToGid(PdfDocument document)
    {
        var data = ((PdfStream)document.Resolve(Descendant(document)["CIDToGIDMap"]!)).GetData();
        return [.. Enumerable.Range(0, data.Length / 2).Select(i => TrueTypeCmap.U16(data, 2 * i))];
    }

    [Fact]
    public void TheSubset_IsAValidFontFile()
    {
        using var reread = Drawn(canvas => canvas.DrawText("Hello é", Glyf, 10, 10, 10));
        var data = ((PdfStream)reread.Resolve(Descriptor(reread)["FontFile2"]!)).GetData();

        // Whole-file checksum is 0xB1B0AFBA once head's adjustment is in; every table's checksum is right.
        var sum = 0u;
        for (var i = 0; i < data.Length; i += 4)
        {
            sum = unchecked(sum + (uint)TrueTypeCmap.U32(data, i));
        }

        Assert.Equal(0xB1B0AFBA, sum);
        Assert.Equal(0, data.Length % 4);
        var tables = TrueTypeCmap.U16(data, 4);
        Assert.Equal(new[] { "cvt ", "fpgm", "glyf", "head", "hhea", "hmtx", "loca", "maxp", "prep" }.Where(t => !TrueTypeCmap.FindTable(File.ReadAllBytes(FixturePath("test-glyf.ttf")), Encoding.ASCII.GetBytes(t)).IsEmpty),
            Enumerable.Range(0, tables).Select(i => Encoding.ASCII.GetString(data, 12 + (16 * i), 4)));
    }

    [Fact]
    public void TheCffFont_IsEmbeddedWholeAsOpenType()
    {
        using var reread = Drawn(canvas => canvas.DrawText("Hi", Cff, 10, 10, 10));

        Assert.Equal(new PdfName("CIDFontType0"), Descendant(reread)["Subtype"]!);
        Assert.False(Descendant(reread).ContainsKey("CIDToGIDMap"));
        var file = (PdfStream)reread.Resolve(Descriptor(reread)["FontFile3"]!);
        Assert.Equal(new PdfName("OpenType"), file.Dictionary["Subtype"]!);
        Assert.Equal(File.ReadAllBytes(FixturePath("test-cff.otf")), file.GetData());
    }

    [Fact]
    public void GlyphsDrawnAfterASave_AreInTheNextSave()
    {
        using var document = PdfDocument.Create();
        document.AddBlankPage(400, 200);
        using (var canvas = document.DrawOnPage(0))
        {
            canvas.DrawText("one", Glyf, 10, 10, 100);
        }

        using var first = PdfDocument.Open(Save(document));
        using (var canvas = document.DrawOnPage(0))
        {
            canvas.DrawText("two", Glyf, 10, 10, 50);
        }

        using var second = PdfDocument.Open(Save(document));
        Assert.Equal("one", first.Pages[0].ExtractText().Trim());
        Assert.Equal("one\ntwo", second.Pages[0].ExtractText().Trim());
        Assert.NotEqual(Type0(first)["BaseFont"], Type0(second)["BaseFont"]!);
        Assert.NotEqual(0, CidToGid(second)[GlyphOf(Glyf, "w")]);
    }

    [Fact]
    public void AFontDrawnTwiceAndOnTwoPages_IsAddedOnce()
    {
        using var document = PdfDocument.Create();
        document.AddBlankPage(400, 200);
        document.AddBlankPage(400, 200);
        foreach (var (page, y) in new[] { (0, 100), (0, 50), (1, 100) })
        {
            using var canvas = document.DrawOnPage(page);
            canvas.DrawText("a", Glyf, 10, 10, y);
        }

        using var reread = PdfDocument.Open(Save(document));
        var references = reread.Pages.Select((_, i) => ((PdfDictionary)reread.Resolve(((PdfDictionary)reread.Resolve(PageObject(reread, i)["Resources"]!))["Font"]!)).Single().Value).ToArray();
        Assert.Equal(references[0], references[1]);
    }

    [Fact]
    public void TheSameFont_DrawsInTwoDocuments()
    {
        using var first = Drawn(canvas => canvas.DrawText("one", Glyf, 10, 10, 10));
        using var second = Drawn(canvas => canvas.DrawText("two", Glyf, 10, 10, 10));

        Assert.Equal("one", first.Pages[0].ExtractText().Trim());
        Assert.Equal("two", second.Pages[0].ExtractText().Trim());
    }

    [Fact]
    public void TextOverAnExistingPage_SavedIncrementally_IsReadWithTheOriginalText()
    {
        using var document = TestDocuments.Open(TestDocuments.TextAt(72, 700, "Kept text"));
        using (var canvas = document.DrawOnPage(0))
        {
            canvas.DrawText("中 é", Glyf, 10, 72, 600);
        }

        using var reread = PdfDocument.Open(Save(document, new PdfSaveOptions { Incremental = true }));
        Assert.Equal("Kept text\n中 é", reread.Pages[0].ExtractText());
    }

    [Fact]
    public void TheContent_ShowsTwoBytesPerGlyphId()
    {
        using var document = PdfDocument.Create();
        document.AddBlankPage(400, 200);
        using (var canvas = document.DrawOnPage(0))
        {
            canvas.DrawText("A\U0001D400", Glyf, 10, 1, 2);
        }

        using var reread = PdfDocument.Open(Save(document));
        var contents = reread.Resolve(PageObject(reread)["Contents"]!);
        var content = string.Concat((contents is PdfArray array ? array.ToArray() : [contents]).Select(item => Encoding.ASCII.GetString(((PdfStream)reread.Resolve(item)).GetData())));
        Assert.Contains($"<{GlyphOf(Glyf, "A"):X4}{GlyphOf(Glyf, "\U0001D400"):X4}> Tj", content, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("一")] // Not in the font.
    [InlineData("a\nb")]
    [InlineData("\u0085")]
    [InlineData("a\uD800")] // Unpaired surrogate.
    public void TextTheFontCannotShow_IsRefusedBeforeAnythingIsWritten(string text)
    {
        using var document = PdfDocument.Create();
        document.AddBlankPage(400, 200);
        using var canvas = document.DrawOnPage(0);

        Assert.Throws<ArgumentException>(() => canvas.DrawText(text, Glyf, 10, 10, 10));
        Assert.Throws<ArgumentException>(() => Glyf.MeasureText(text, 10));
        canvas.Dispose();
        Assert.False(PageObject(PdfDocument.Open(Save(document))).ContainsKey("Contents"));
    }

    [Fact]
    public void EmptyText_WritesNothing()
    {
        using var reread = Drawn(canvas => canvas.DrawText(string.Empty, Glyf, 10, 10, 10));

        Assert.False(PageObject(reread).ContainsKey("Contents"));
    }

    private static byte[] WithPermissions(int fsType)
    {
        var data = File.ReadAllBytes(FixturePath("test-glyf.ttf"));
        for (var i = 0; i < TrueTypeCmap.U16(data, 4); i++)
        {
            if (Encoding.ASCII.GetString(data, 12 + (16 * i), 4) == "OS/2")
            {
                var at = (int)TrueTypeCmap.U32(data, 12 + (16 * i) + 8) + 8;
                (data[at], data[at + 1]) = ((byte)(fsType >> 8), (byte)fsType);
            }
        }

        return data;
    }

    [Theory]
    [InlineData(0x0002)] // Restricted license.
    [InlineData(0x0200)] // Bitmap embedding only.
    public void AFontForbiddingEmbedding_IsRefused(int fsType)
    {
        var error = Assert.Throws<ArgumentException>(() => PdfEmbeddedFont.FromBytes(WithPermissions(fsType)));
        Assert.Contains("fsType", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AFontForbiddingSubsetting_IsEmbeddedWhole()
    {
        var data = WithPermissions(0x0100);
        var font = PdfEmbeddedFont.FromBytes(data);
        using var reread = Drawn(canvas => canvas.DrawText("Hi", font, 10, 10, 10));

        Assert.Equal(data, ((PdfStream)reread.Resolve(Descriptor(reread)["FontFile2"]!)).GetData());
        Assert.Equal(new PdfName("Identity"), Descendant(reread)["CIDToGIDMap"]);
        Assert.Equal("ThorTestGlyf-Regular", ((PdfName)Type0(reread)["BaseFont"]!).Value); // Not a subset: no tag.
        Assert.Equal("Hi", reread.Pages[0].ExtractText().Trim());
    }

    [Fact]
    public void APageCopiedBeforeItsDocumentIsSaved_TakesTheWholeFont()
    {
        using var source = PdfDocument.Create();
        source.AddBlankPage(400, 200);
        using (var canvas = source.DrawOnPage(0))
        {
            canvas.DrawText("Copié", Glyf, 10, 10, 100);
        }

        using var target = PdfDocument.Create();
        target.AddPage(source.Pages[0]);
        using var reread = PdfDocument.Open(Save(target));
        Assert.Equal("Copié", reread.Pages[0].ExtractText().Trim());
    }

    [Fact]
    public void AFontObjectReadBeforeSaving_IsAlreadyWritten()
    {
        using var document = PdfDocument.Create();
        document.AddBlankPage(400, 200);
        using (var canvas = document.DrawOnPage(0))
        {
            canvas.DrawText("a", Glyf, 10, 10, 100);
        }

        var type0 = (PdfDictionary)document.Resolve(document.EmbeddedFontObject(Glyf, ""));
        var font = (PdfDictionary)document.Resolve(((PdfArray)document.Resolve(type0["DescendantFonts"]!))[0]);
        Assert.Equal(new PdfName("CIDFontType2"), font["Subtype"]);
    }

    [Fact]
    public void AFontWhoseGlyphsOverlap_IsRefused()
    {
        // Every loca entry of glyph 1 on is made the end of glyf, so glyph 1 would span what follows it: unordered.
        var data = File.ReadAllBytes(FixturePath("test-glyf.ttf"));
        var head = TrueTypeCmap.FindTable(data, "head"u8);
        Assert.Equal(0, TrueTypeCmap.U16(head, 50)); // Short loca in the fixture.
        var at = TableOffset(data, "loca");
        (data[at + 2], data[at + 3]) = (0xFF, 0xFF);

        var error = Assert.Throws<ArgumentException>(() => PdfEmbeddedFont.FromBytes(data));
        Assert.Contains("loca", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ACidKeyedCffFont_IsDrawnByCid()
    {
        // test-cid.otf maps A, B and C to glyphs 1, 2 and 3, whose CIDs its charset gives as 1, 2 and 7.
        var font = PdfEmbeddedFont.FromFile(FixturePath("test-cid.otf"));
        Assert.Equal(2.1, font.MeasureText("ABC", 1), 6);
        using var document = Drawn(canvas => canvas.DrawText("ABC", font, 10, 10, 100));

        Assert.Equal("ABC", document.Pages[0].ExtractText().Trim());
        var contents = document.Resolve(PageObject(document)["Contents"]!) is PdfArray parts ? parts.Select(document.Resolve).Cast<PdfStream>() : [(PdfStream)document.Resolve(PageObject(document)["Contents"]!)];
        Assert.Contains("<000100020007> Tj", string.Concat(contents.Select(c => System.Text.Encoding.ASCII.GetString(c.GetData()))), StringComparison.Ordinal);
        var cidFont = Descendant(document);
        Assert.Equal("CIDFontType0", ((PdfName)cidFont["Subtype"]!).Value);
        Assert.Null(cidFont["CIDToGIDMap"]);
        var widths = ((PdfArray)cidFont["W"]!).ToList();
        Assert.Equal(7, ((PdfNumber)widths[2]).Value); // 1 [600 700] 7 [800]
        Assert.Equal(800, ((PdfNumber)((PdfArray)widths[3])[0]).Value);
    }

    [Fact]
    public void ASaveThatFails_WritesTheFontAtTheNextSave()
    {
        using var document = PdfDocument.Create();
        document.AddBlankPage(400, 200);
        using (var canvas = document.DrawOnPage(0))
        {
            canvas.DrawText("again", Glyf, 10, 10, 100);
        }

        Assert.ThrowsAny<Exception>(() => document.Save(new FailingStream()));
        using var reread = PdfDocument.Open(Save(document));
        Assert.Equal("again", reread.Pages[0].ExtractText().Trim());
    }

    private sealed class FailingStream : MemoryStream
    {
        public override void Write(byte[] buffer, int offset, int count) => throw new IOException("Disk full.");

        public override void Write(ReadOnlySpan<byte> buffer) => throw new IOException("Disk full.");

        public override void WriteByte(byte value) => throw new IOException("Disk full.");
    }

    private static int TableOffset(byte[] data, string tag)
    {
        for (var i = 0; i < TrueTypeCmap.U16(data, 4); i++)
        {
            if (Encoding.ASCII.GetString(data, 12 + (16 * i), 4) == tag)
            {
                return (int)TrueTypeCmap.U32(data, 12 + (16 * i) + 8);
            }
        }

        throw new InvalidOperationException(tag);
    }

    public static TheoryData<byte[]> NotFonts() => new(
        [],
        Encoding.ASCII.GetBytes("not a font at all, only text"),
        [.. "ttcf"u8, .. new byte[40]],
        File.ReadAllBytes(FixturePath("test-glyf.ttf"))[..200]);

    [Theory]
    [MemberData(nameof(NotFonts))]
    public void BytesThatAreNotASupportedFont_AreRefused(byte[] data) =>
        Assert.Throws<ArgumentException>(() => PdfEmbeddedFont.FromBytes(data));

    [Fact]
    public void ACutFontFile_GivesAnArgumentExceptionAtEveryLength()
    {
        var data = File.ReadAllBytes(FixturePath("test-glyf.ttf"));
        for (var length = 0; length < data.Length; length += 7)
        {
            try
            {
                var font = PdfEmbeddedFont.FromBytes(data.AsSpan(0, length));
                using var document = PdfDocument.Create();
                document.AddBlankPage(100, 100);
                using (var canvas = document.DrawOnPage(0))
                {
                    canvas.DrawText("A", font, 10, 10, 10);
                }

                Save(document);
            }
            catch (ArgumentException)
            {
            }
        }
    }

    [Fact]
    public void AFontOfACollection_IsReadByItsIndex_TheFirstByDefault()
    {
        var glyf = File.ReadAllBytes(FixturePath("test-glyf.ttf"));
        var cff = File.ReadAllBytes(FixturePath("test-cff.otf"));
        var collection = Thor.Pdf.Tests.Html.HtmlFontTests.Collection(glyf, cff);

        Assert.False(PdfEmbeddedFont.FromBytes(collection).IsCff);
        Assert.Equal(PdfEmbeddedFont.FromBytes(glyf).MeasureText("Hello", 12), PdfEmbeddedFont.FromBytes(collection).MeasureText("Hello", 12));
        Assert.True(PdfEmbeddedFont.FromBytes(collection, 1).IsCff);
        Assert.Equal(PdfEmbeddedFont.FromBytes(cff).MeasureText("Hello", 12), PdfEmbeddedFont.FromBytes(collection, 1).MeasureText("Hello", 12));
        Assert.Throws<ArgumentOutOfRangeException>(() => PdfEmbeddedFont.FromBytes(collection, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => PdfEmbeddedFont.FromBytes(glyf, 1));

        using var document = PdfDocument.Create();
        document.AddBlankPage(595, 842);
        using (var canvas = document.DrawOnPage(0))
        {
            canvas.DrawText("Hello", PdfEmbeddedFont.FromBytes(collection, 1), 12, 72, 760);
        }

        using var output = new MemoryStream();
        document.Save(output);
        using var reread = PdfDocument.Open(output.ToArray());
        Assert.Equal("Hello", reread.ExtractText().Trim());
    }
}
