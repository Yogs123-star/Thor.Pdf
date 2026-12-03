// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Text;
using Thor.Pdf.Fonts;
using Thor.Pdf.Objects;
using Thor.Pdf.Parsing;

namespace Thor.Pdf.Tests.Fonts;

/// <summary>
/// The lookups the interpreter makes for every glyph of a Type 0 font: the Unicode text of a code, and the width of a
/// CID. Posed before OPT-21 replaced the dictionaries behind them, around every boundary such a table has.
/// </summary>
public sealed class CodeLookupTests
{
    private static CMap Parse(string text) => CMapParser.Parse(Encoding.Latin1.GetBytes(text));

    private static PdfDictionary Dictionary(string text) =>
        (PdfDictionary)new PdfObjectParser(new PdfLexer(Encoding.Latin1.GetBytes(text)), allowReferences: false).ReadObject();

    [Fact]
    public void ToUnicode_AnswersCodesAroundEveryMapping_AndBeyondTwoBytes()
    {
        var cmap = Parse(
            "1 begincodespacerange <000000> <FFFFFF> endcodespacerange\n"
            + "3 beginbfchar <0000> <0041> <FFFF> <0042> <010000> <0043> endbfchar\n"
            + "2 beginbfrange <00FE> <0101> <00FE> <0300> <0302> [<0061> <D83DDE00>] endbfrange");
        Assert.Equal("A", cmap.ToUnicode(0));
        Assert.Equal("B", cmap.ToUnicode(0xFFFF));
        Assert.Equal("C", cmap.ToUnicode(0x10000));
        Assert.Null(cmap.ToUnicode(0xFD));
        Assert.Equal(((char)0xFE).ToString(), cmap.ToUnicode(0xFE));
        Assert.Equal(((char)0x101).ToString(), cmap.ToUnicode(0x101));
        Assert.Null(cmap.ToUnicode(0x102));
        Assert.Equal("a", cmap.ToUnicode(0x300));
        Assert.Equal(char.ConvertFromUtf32(0x1F600), cmap.ToUnicode(0x301));
        Assert.Null(cmap.ToUnicode(0x302));
        Assert.Null(cmap.ToUnicode(0xFFFE));
        Assert.Null(cmap.ToUnicode(0x10001));
        Assert.Null(cmap.ToUnicode(-1));
        Assert.Null(cmap.ToUnicode(int.MinValue));
        Assert.Null(cmap.ToUnicode(int.MaxValue));
    }

    [Fact]
    public void ToUnicode_AnswersTheSameTwice_ForMappedAndUnmappedCodes()
    {
        var cmap = Parse("1 begincodespacerange <0000> <FFFF> endcodespacerange\n1 beginbfrange <0010> <0012> <0066> endbfrange");
        for (var pass = 0; pass < 2; pass++)
        {
            Assert.Equal("g", cmap.ToUnicode(0x11));
            Assert.Null(cmap.ToUnicode(0x13));
            Assert.Null(cmap.ToUnicode(0x0F));
        }
    }

    [Fact]
    public void ToUnicode_GivesTheSameTextFromManyThreadsAtOnce()
    {
        const string Body = "1 begincodespacerange <0000> <FFFF> endcodespacerange\n2 beginbfrange <0000> <7FFF> <4E00> <9000> <FFFF> [<0041> <0042>] endbfrange";
        var reference = Parse(Body);
        var expected = Enumerable.Range(0, 0x10000).Select(reference.ToUnicode).ToArray();
        var shared = Parse(Body);
        const int Threads = 8;
        var results = new string?[Threads][];
        using var start = new Barrier(Threads);
        var threads = Enumerable.Range(0, Threads).Select(t => new Thread(() =>
        {
            var texts = new string?[0x10000];
            start.SignalAndWait();
            for (var i = 0; i < texts.Length; i++)
            {
                // Each thread walks the codes from a different start, so that threads meet on codes not yet looked up.
                var code = (i + (t * 0x2000)) & 0xFFFF;
                texts[code] = shared.ToUnicode(code);
            }

            results[t] = texts;
        })).ToList();
        threads.ForEach(thread => thread.Start());
        threads.ForEach(thread => thread.Join());
        Assert.All(results, texts => Assert.Equal(expected, texts));
    }

    [Fact]
    public void CidWidths_ComeFromTheListThenTheLastRangeThenTheDefault()
    {
        var widths = CidMetrics.ReadHorizontal(
            Dictionary("<< /DW 450 /W [3 [250 260] 10 20 700 15 17 800 16 [999] 30 [1 2] 2147483000 2147483647 300] >>"),
            DirectObjectResolver.Instance);
        (int Cid, double Width)[] expected =
        [
            (3, 0.25), (4, 0.26), (5, 0.45), (9, 0.45), (10, 0.7), (14, 0.7), (15, 0.8), (16, 0.999), (17, 0.8), (18, 0.7),
            (20, 0.7), (21, 0.45), (30, 0.001), (31, 0.002), (32, 0.45), (65535, 0.45), (65536, 0.45), (2147482999, 0.45),
            (2147483000, 0.3), (int.MaxValue, 0.3), (-1, 0.45), (int.MinValue, 0.45),
        ];
        Assert.All(expected, pair => Assert.Equal(pair.Width, widths.Get(pair.Cid)));
    }

    [Fact]
    public void CidWidths_DefaultToOneEm_AndVerticalAdvancesToMinusOneEm()
    {
        var horizontal = CidMetrics.ReadHorizontal(null, DirectObjectResolver.Instance);
        Assert.Equal(1.0, horizontal.Get(0));
        Assert.Equal(1.0, CidMetrics.ReadHorizontal(Dictionary("<< /W [1 [500]] >>"), DirectObjectResolver.Instance).Get(2));
        var vertical = CidMetrics.ReadVertical(Dictionary("<< /DW2 [880 -900] /W2 [1 [-800 250 880] 4 6 -700 500 880] >>"), DirectObjectResolver.Instance);
        (int Cid, double Advance)[] expected = [(0, -0.9), (1, -0.8), (2, -0.9), (4, -0.7), (6, -0.7), (7, -0.9), (-1, -0.9)];
        Assert.All(expected, pair => Assert.Equal(pair.Advance, vertical.Get(pair.Cid)));
        Assert.Equal(-1.0, CidMetrics.ReadVertical(null, DirectObjectResolver.Instance).Get(3));
    }
}
