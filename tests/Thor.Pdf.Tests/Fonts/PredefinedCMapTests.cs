// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using Thor.Pdf.Document;
using Thor.Pdf.Fonts;
using Thor.Pdf.Tests.TestSupport;
using static Thor.Pdf.Tests.TestSupport.TestDocuments;

namespace Thor.Pdf.Tests.Fonts;

/// <summary>The predefined CMaps of ISO 32000-1, 9.7.5.2, from Adobe's cmap-resources, and the CID-to-Unicode tables drawn from them.</summary>
public sealed class PredefinedCMapTests
{
    /// <summary>Table 118 of ISO 32000-1, without Identity-H and Identity-V.</summary>
    public static TheoryData<string> StandardNames => new((
        "GB-EUC-H GB-EUC-V GBpc-EUC-H GBpc-EUC-V GBK-EUC-H GBK-EUC-V GBKp-EUC-H GBKp-EUC-V GBK2K-H GBK2K-V UniGB-UCS2-H UniGB-UCS2-V UniGB-UTF16-H UniGB-UTF16-V "
        + "B5pc-H B5pc-V HKscs-B5-H HKscs-B5-V ETen-B5-H ETen-B5-V ETenms-B5-H ETenms-B5-V CNS-EUC-H CNS-EUC-V UniCNS-UCS2-H UniCNS-UCS2-V UniCNS-UTF16-H UniCNS-UTF16-V "
        + "83pv-RKSJ-H 90ms-RKSJ-H 90ms-RKSJ-V 90msp-RKSJ-H 90msp-RKSJ-V 90pv-RKSJ-H Add-RKSJ-H Add-RKSJ-V EUC-H EUC-V Ext-RKSJ-H Ext-RKSJ-V H V "
        + "UniJIS-UCS2-H UniJIS-UCS2-V UniJIS-UCS2-HW-H UniJIS-UCS2-HW-V UniJIS-UTF16-H UniJIS-UTF16-V "
        + "KSC-EUC-H KSC-EUC-V KSCms-UHC-H KSCms-UHC-V KSCms-UHC-HW-H KSCms-UHC-HW-V KSCpc-EUC-H UniKS-UCS2-H UniKS-UCS2-V UniKS-UTF16-H UniKS-UTF16-V")
        .Split(' '));

    [Theory]
    [MemberData(nameof(StandardNames))]
    public void EveryPredefinedCMapOfTheStandard_LoadsWithItsCodespaces(string name)
    {
        var cmap = PredefinedCMaps.Get(name);

        Assert.NotNull(cmap);
        Assert.NotEmpty(cmap.Codespaces);
        Assert.Equal(name == "V" || name.EndsWith("-V", StringComparison.Ordinal), cmap.IsVertical);
    }

    [Theory]
    [InlineData("Identity-H")]
    [InlineData("Identity-V")]
    [InlineData("NoSuchCMap-H")]
    public void IdentityAndUnknownNames_HaveNoData(string name)
    {
        Assert.Null(PredefinedCMaps.Get(name));
    }

    [Fact]
    public void VerticalCMaps_OverrideTheirBaseAndInheritTheRest()
    {
        var vertical = PredefinedCMaps.Get("90ms-RKSJ-V")!;

        Assert.Equal(7891, vertical.ToCid(0x815B));
        Assert.Equal(843, vertical.ToCid(0x82A0));
        Assert.Equal(new CharCode(0x41, 1), vertical.ReadCode([0x41, 0x82, 0xA0], 0));
        Assert.Equal(new CharCode(0x82A0, 2), vertical.ReadCode([0x41, 0x82, 0xA0], 1));
    }

    [Theory]
    [InlineData("Japan1", 843, "あ")]
    [InlineData("Japan1", 1200, "一")]
    [InlineData("Japan1", 264, "A")]
    [InlineData("Japan1", 7891, "ー")]
    [InlineData("Japan1", 13803, "\U00020B9F")]
    [InlineData("Japan1", 1, " ")]
    [InlineData("GB1", 4559, "中")]
    [InlineData("GB1", 901, "x")]
    [InlineData("CNS1", 661, "中")]
    [InlineData("Korea1", 3296, "한")]
    [InlineData("CNS1", 13758, "［")]
    [InlineData("CNS1", 536, "丨")]
    [InlineData("Japan1", 14198, "⺿")]
    [InlineData("CNS1", 130, "（")]
    [InlineData("CNS1", 16715, "\U0002F894")]
    public void CidToUnicode_ChoosesTheMainCharacterOfEachCid(string ordering, int cid, string expected)
    {
        // 1200: U+4E00, not the Kangxi radical U+2F00; 264: half-width Roman, only in UniJIS-UCS2-HW-H; 7891: vertical
        // form, only in the -V CMaps; 13803: beyond the BMP, only in UniJIS-UTF16-H; 1: U+0020, not U+00A0; 901:
        // half-width Latin, in no Unicode CMap, reached by the one-byte code 0x78 of GBK-EUC-H. Each rank once:
        // 13758 U+FF3B over private use U+F6F4; 536 U+4E28 over the radical U+2F01; 14198 the radical U+2EBF over the
        // compatibility ideograph U+FA5E; 130 U+FF08 over the vertical form U+FE35; 16715 the compatibility
        // ideograph U+2F894 over private use U+E142.
        Assert.Equal(expected, PredefinedCMaps.CidToUnicode(ordering)![cid]);
    }

    [Fact]
    public void CidToUnicode_TakesOnlyAsciiFromCMapsThatAreNotUnicode()
    {
        // GBpc-EUC-H reaches CID 7712 by the one-byte code 0x80, which is not ASCII; no Unicode CMap reaches it.
        Assert.Null(PredefinedCMaps.CidToUnicode("GB1")![7712]);
    }

    [Theory]
    [InlineData("Identity")]
    [InlineData("Manga1")]
    public void CidToUnicode_IsNullForOrderingsWithoutData(string ordering)
    {
        Assert.Null(PredefinedCMaps.CidToUnicode(ordering));
    }

    [Theory]
    [InlineData("/90ms-RKSJ-H", "Japan1", "<414282A093FA967B>", "ABあ日本")]
    [InlineData("/GBK-EUC-H", "GB1", "<78D6D0CEC4>", "x中文")]
    [InlineData("/ETen-B5-H", "CNS1", "<A4A4A4E5>", "中文")]
    [InlineData("/KSCms-UHC-H", "Korea1", "<C7D1B1B9>", "한국")]
    [InlineData("/UniJIS-UTF16-H", "Japan1", "<D842DF9F3042>", "\U00020B9Fあ")]
    [InlineData("/UniJIS-UTF16-H", "Identity", "<D842DF9F3042>", "\U00020B9Fあ")]
    [InlineData("/90ms-RKSJ-V", "Japan1", "<815B82A0>", "ーあ")]
    [InlineData("/Identity-H", "Japan1", "<034B04B0>", "あ一")]
    [InlineData("/NoSuchCMap-H", "Japan1", "<034B>", "�")]
    public void FontsWithoutToUnicode_ReadTheirTextThroughThePredefinedData(string encoding, string ordering, string codes, string expected)
    {
        using var document = OpenCidFont(encoding, ordering, codes);

        Assert.Equal(expected, GlyphText(document));
    }

    [Fact]
    public void TheJapaneseCMapNamedV_WritesVertically()
    {
        // V holds no "-V" in its name: the font must take the writing mode of the CMap, not guess it from the name.
        using var document = OpenCidFont("/V", "Japan1", "<24222424>");

        var glyphs = document.Pages[0].GetText().Glyphs;
        Assert.Equal("あい", GlyphText(document));
        Assert.Equal(glyphs[0].Bounds.Left, glyphs[1].Bounds.Left, 3);
        Assert.True(glyphs[1].Bounds.Top <= glyphs[0].Bounds.Bottom + 0.001, $"{glyphs[1].Bounds} is not below {glyphs[0].Bounds}.");
    }

    [Fact]
    public void EveryCidTable_Builds()
    {
        Assert.All(new[] { "CNS1", "GB1", "Japan1", "Korea1" }, ordering => Assert.NotEmpty(PredefinedCMaps.CidToUnicode(ordering)!));
    }

    [Theory]
    [InlineData("/90ms-RKSJ-H", "<82A0>")]
    [InlineData("/UniJIS-UTF16-H", "<3042>")]
    public void PredefinedCMaps_GiveTheCidsThatWidthsAreKeyedBy(string encoding, string code)
    {
        // CID 843 (あ) is 1000 wide, every other CID 500.
        using var document = OpenCidFont(encoding, "Japan1", code, "/DW 500 /W [843 [1000]]");

        Assert.Equal(10, document.Pages[0].GetText().Glyphs[0].Bounds.Width, 3);
    }

    [Fact]
    public void EmbeddedCMaps_UseThePredefinedCMapTheyName()
    {
        // No codespace of its own: the two-byte codes of 90ms-RKSJ-H must still be read as such, and its mappings
        // apply wherever the embedded CMap has none.
        var builder = new TestPdfBuilder();
        var cmap = builder.AddStream("/CIDInit /ProcSet findresource begin 12 dict begin begincmap /CMapName /Test-RKSJ-H def /CMapType 1 def "
            + "/90ms-RKSJ-H usecmap 1 begincidchar <41> 843 endcidchar endcmap CMapName currentdict /CMap defineresource pop end end", "/Type /CMap /CMapName /Test-RKSJ-H");
        using var document = OpenCidFont(string.Create(CultureInfo.InvariantCulture, $"{cmap} 0 R"), "Japan1", "<414282A0>", builder: builder);

        Assert.Equal("あBあ", GlyphText(document));
    }

    [Fact]
    public void EmbeddedCMaps_ReadCodesWithTheirCodespacesAndThoseOfTheirBase()
    {
        // The union, tried shortest first (ISO 32000-1, 9.7.6.2): the one-byte ranges of 90ms-RKSJ-H take 0x41 before
        // the two-byte range the embedded CMap declares.
        var builder = new TestPdfBuilder();
        var cmap = builder.AddStream("/CIDInit /ProcSet findresource begin 12 dict begin begincmap /CMapName /Test-RKSJ-H def "
            + "/90ms-RKSJ-H usecmap 1 begincodespacerange <0000> <FFFF> endcodespacerange endcmap CMapName currentdict /CMap defineresource pop end end", "/Type /CMap /CMapName /Test-RKSJ-H");
        using var document = OpenCidFont(string.Create(CultureInfo.InvariantCulture, $"{cmap} 0 R"), "Japan1", "<4142>", builder: builder);

        Assert.Equal("AB", GlyphText(document));
    }

    [Fact]
    public void CMapsWhoseBaseIsUnknown_InferTheirCodespaceAsBefore()
    {
        var cmap = CMapParser.Parse("/NoSuchCMap-H usecmap 1 begincidchar <41> 5 endcidchar"u8.ToArray(), PredefinedCMaps.Get);

        Assert.Equal(new CharCode(0x41, 1), cmap.ReadCode([0x41, 0x42], 0));
        Assert.Equal(5, cmap.ToCid(0x41));
    }

    [Fact]
    public void CodesAPredefinedCMapDoesNotMap_TakeTheWidthOfCid0()
    {
        // 0x10 lies in the codespace of 90ms-RKSJ-H but maps to nothing: it draws CID 0, not CID 16 (ISO 32000-1, 9.7.6.3).
        using var document = OpenCidFont("/90ms-RKSJ-H", "Japan1", "<10>", "/DW 500 /W [16 [2000]]");

        Assert.Equal(5, document.Pages[0].GetText().Glyphs[0].Bounds.Width, 3);
    }

    private static string GlyphText(PdfDocument document) => string.Concat(document.Pages[0].GetText().Glyphs.Select(g => g.Text));

    /// <summary>A non-embedded CID font of an Adobe ordering, without ToUnicode, showing <paramref name="codes"/>.</summary>
    private static PdfDocument OpenCidFont(string encoding, string ordering, string codes, string metrics = "/DW 1000", TestPdfBuilder? builder = null)
    {
        builder ??= new TestPdfBuilder();
        var font = builder.Add(string.Create(CultureInfo.InvariantCulture,
            $"<< /Type /Font /Subtype /Type0 /BaseFont /KozMinPr6N-Regular /Encoding {encoding} /DescendantFonts [<< /Type /Font /Subtype /CIDFontType0 /BaseFont /KozMinPr6N-Regular /CIDSystemInfo << /Registry (Adobe) /Ordering ({ordering}) /Supplement 6 >> {metrics} /FontDescriptor << /Type /FontDescriptor /FontName /KozMinPr6N-Regular /Flags 4 /Ascent 880 /Descent -120 >> >>] >>"));
        return PdfDocument.Open(SinglePage(builder, string.Create(CultureInfo.InvariantCulture, $"<< /Font << /F2 {font} 0 R >> >>"), $"BT /F2 10 Tf 72 700 Td {codes} Tj ET"));
    }
}
