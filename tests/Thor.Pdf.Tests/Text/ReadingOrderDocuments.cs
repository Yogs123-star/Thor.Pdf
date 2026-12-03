// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using System.Text;
using Thor.Pdf.Tests.TestSupport;
using static Thor.Pdf.Tests.TestSupport.TestDocuments;

namespace Thor.Pdf.Tests.Text;

/// <summary>
/// Synthetic pages that exercise each decision of the layout engine: drawing order, line tolerance, word gaps, writing
/// directions and their clustering, fake bold, and the font kinds that place glyphs differently. Their layout is
/// recorded by <see cref="ReadingOrderSnapshotTests"/>; changing a page here means recording its snapshot again.
/// </summary>
internal static partial class ReadingOrderDocuments
{
    public static IReadOnlyDictionary<string, Func<byte[]>> All { get; } = new Dictionary<string, Func<byte[]>>
    {
        ["lines"] = () => Create([Lines()]),
        ["directions"] = () => Create([Directions()]),
        ["fake-bold"] = () => Create([FakeBold()]),
        ["simple-fonts"] = SimpleFonts,
        ["cid"] = Cid,
        ["cid-vertical"] = CidVertical,
        ["form-xobject"] = FormXObject,
        ["paragraphs"] = () => Create([Paragraph(), KernedParagraph()]),
        ["ties"] = () => Create([Ties(), string.Empty, "BT /F1 10 Tf 72 700 Td /Span << /ActualText () >> BDC (-) Tj EMC ET"]),
        ["placement"] = () => Create([SignedZerosAndMatrices(), TextStateInEveryDirection(), RandomPlacements()]),
        ["cid-metrics"] = CidMetrics,
    };

    /// <summary>
    /// Glyphs that sort equal: the one drawn first starts the line, and its size sets the tolerance that decides
    /// whether the glyph 3.5 points lower joins the line. Drawn in both orders, so a sort that is not stable shows.
    /// </summary>
    private static string Ties() =>
        TextAt(72, 300, "A", 20) + TextAt(72, 300, "b", 2) + TextAt(100, 296.5, "C", 20)
        + TextAt(72, 250, "b", 2) + TextAt(72, 250, "A", 20) + TextAt(100, 246.5, "C", 20)
        + TextAt(72, 200, "same") + TextAt(72, 200, "other") + TextAt(72, 200, "third");

    /// <summary>Lines drawn out of order, baselines that straddle a point, kerning, rise, mixed sizes and columns.</summary>
    private static string Lines() =>
        TextAt(72, 680, "second line") + TextAt(200, 700, "right") + TextAt(72, 700, "first")
        + TextAt(72, 659.9, "ab") + TextAt(82, 660.1, "cd")
        + "BT /F1 10 Tf 12 TL 72 640 Td (one) Tj T* (two) Tj (three) ' 1 0 (four) \" ET\n"
        + "BT /F1 10 Tf 72 580 Td [(Hel) -20 (lo) -600 (World)] TJ ET\n"
        + "BT /F1 10 Tf 72 565 Td (E=mc) Tj 4 Ts (2) Tj 0 Ts ( ok) Tj ET\n"
        + "BT /F1 20 Tf 72 540 Td (Big) Tj /F1 6 Tf ( small) Tj 0 -2 Td (low) Tj 0 -3 Td (lower) Tj ET\n"
        + TextAt(72, 500, "left col one") + TextAt(320, 500, "right col one") + TextAt(72, 488, "left col two") + TextAt(320, 489, "right col two")
        + TextAt(72, 460, "a  b   c")
        + TextAt(72, 440, "X") + TextAt(72, 440, "Y") + TextAt(92, 440, "c") + TextAt(87, 440, "b") + TextAt(82, 440, "a")
        + "BT /F1 10 Tf 3 Tw 2 Tc 72 420 Td (a b) Tj ET\n"
        + "BT /F1 10 Tf 50 Tz 72 405 Td (narrow text) Tj ET\n"
        + "BT /F1 10 Tf -100 Tz 300 390 Td (mirror) Tj 100 Tz ET\n"
        + TextAt(72, 370, "tight", 4) + TextAt(72, 369.5, "tiny", 0.5);

    /// <summary>Right angles, both ends of the -180/180 range, a skew within tolerance and a chain of small turns.</summary>
    private static string Directions() =>
        TextAt(72, 700, "horizontal words here")
        + ShownWith("0 1 -1 0 300 400", "Up") + ShownWith("0 -1 1 0 350 500", "Dn")
        + ShownWith("-1 0 0 -1 400 300", "upside down")
        + ShownWith("-0.99997563 0.00698126 -0.00698126 -0.99997563 400 280", "near plus")
        + ShownWith("-0.99997563 -0.00698126 0.00698126 -0.99997563 400 260", "near minus")
        + ShownWith("0.8660254 0.5 -0.5 0.8660254 100 100", "thirty degrees")
        + TextAt(72, 650, "flat") + ShownWith("0.99996192 0.00872654 -0.00872654 0.99996192 180 650", "skew")
        + ShownWith("0.9998477 0.0174524 -0.0174524 0.9998477 72 600", "one degree")
        + ShownWith("0.99939083 0.0348995 -0.0348995 0.99939083 72 580", "two degrees")
        + ShownWith("0.99862953 0.05233596 -0.05233596 0.99862953 72 560", "three degrees")
        + ShownWith("0 1 -1 0 500 100", "vertical line one") + ShownWith("0 1 -1 0 512 100", "vertical line two");

    /// <summary>Text drawn twice: offsets within and beyond tolerance, across cell borders, large and rotated glyphs.</summary>
    private static string FakeBold() =>
        TextAt(72, 700, "Bold") + TextAt(72.3, 700.2, "Bold")
        + TextAt(72, 680, "Heading line") + TextAt(72, 660, "Other") + TextAt(72.4, 680.1, "Heading line")
        + TextAt(79.9, 640, "W") + TextAt(80.1, 640, "W") + TextAt(100, 615.9, "Q") + TextAt(100.1, 616.1, "Q")
        + TextAt(72, 600, "Z") + TextAt(74.5, 600, "Z") + TextAt(72, 580, "A") + TextAt(72, 580, "B")
        + TextAt(100, 500, "M", 40) + TextAt(107, 506, "M", 40)
        + ShownWith("0 1 -1 0 300 300", "Rot") + ShownWith("0 1 -1 0 300.2 300.1", "Rot")
        + TextAt(72, 420, "a b") + TextAt(72, 420, "a b");

    /// <summary>A standard font without widths, a Type 3 font, StandardEncoding, octal escapes, ActualText and a missing font.</summary>
    private static byte[] SimpleFonts()
    {
        var fonts = new Dictionary<string, string>
        {
            ["F1"] = MonoFont(),
            ["F2"] = "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            ["F3"] = "<< /Type /Font /Subtype /Type3 /FontMatrix [0.01 0 0 0.01 0 0] /FontBBox [0 -20 100 80] /FirstChar 65 /LastChar 66 /Widths [50 50] /Encoding << /Differences [65 /A /B] >> /CharProcs << >> >>",
            ["F4"] = MonoFont(encoding: "/StandardEncoding"),
        };
        string[] pages =
        [
            "BT /F2 12 Tf 100 700 Td (Hello) Tj ET\nBT /F3 10 Tf 72 680 Td (AB) Tj ET\nBT /F4 10 Tf 72 660 Td (It's) Tj ET\n" + TextAt(72, 640, @"L'\351cole \200"),
            "BT /F1 10 Tf 72 700 Td /Span << /ActualText (fi) >> BDC (X) Tj EMC (nal) Tj ET\nBT /F1 10 Tf 72 680 Td (ok) Tj /Span << /ActualText () >> BDC (-) Tj EMC ET\n",
            "BT /Nope 10 Tf 72 700 Td (Still here) Tj ET",
        ];
        return Create(pages, fonts);
    }

    private static byte[] Cid()
    {
        var builder = new TestPdfBuilder();
        var font = AddCidFont(builder, "2 beginbfchar\n<0003> <0020>\n<0005> <FB01>\nendbfchar\n1 beginbfrange\n<000A> <000C> <0048>\nendbfrange\n1 beginbfrange\n<0010> <0011> [<00E9> <D83DDE00>]\nendbfrange");
        var content = "BT /F2 10 Tf 72 700 Td <000A000B0003000C000500100011> Tj ET\nBT /F2 10 Tf 1 0 0 1 72 680 Tm [<000A> -120 <000B> 40 <000C>] TJ ET";
        return SinglePage(builder, $"<< /Font << /F2 {font} 0 R >> >>", content);
    }

    private static byte[] CidVertical()
    {
        var builder = new TestPdfBuilder();
        var font = AddCidFont(builder, "1 beginbfrange\n<0001> <0003> <0041>\nendbfrange", "/Identity-V", "/DW 1000");
        return SinglePage(builder, $"<< /Font << /F2 {font} 0 R >> >>", "BT /F2 10 Tf 300 700 Td <000100020003> Tj ET\nBT /F2 10 Tf 280 700 Td <00030001> Tj ET");
    }

    private static byte[] FormXObject()
    {
        var builder = new TestPdfBuilder();
        var font = builder.Add(MonoFont());
        var form = builder.AddStream(TextAt(0, 0, "In form") + TextAt(0, 20, "Above"), "/Type /XObject /Subtype /Form /BBox [0 0 200 50] /Matrix [1 0 0 1 100 500]");
        return SinglePage(builder, $"<< /Font << /F1 {font} 0 R >> /XObject << /X1 {form} 0 R >> >>", "q 1 0 0 1 10 0 cm /X1 Do Q " + TextAt(72, 700, "Page") + TextAt(110, 500, "Beside"));
    }

    /// <summary>Lines of 72 glyphs shown with the <c>'</c> operator, as in the Helvetica benchmark document.</summary>
    private static string Paragraph()
    {
        var content = new StringBuilder("BT /F1 10 Tf 12 TL 50 760 Td\n");
        for (var line = 0; line < 12; line++)
        {
            content.Append(CultureInfo.InvariantCulture, $"(Lorem ipsum dolor sit amet, l'ecole 2026-{line + 1:D2} consectetur adipiscing elit.) '\n");
        }

        return content.Append("ET").ToString();
    }

    /// <summary>One positioned, kerned <c>TJ</c> per line, as word processors write them.</summary>
    private static string KernedParagraph()
    {
        var content = new StringBuilder();
        for (var line = 0; line < 10; line++)
        {
            content.Append(CultureInfo.InvariantCulture, $"BT /F1 10 Tf 1 0 0 1 50 {760 - (12 * line)} Tm [(Lor) 15 (em ip) -10 (sum) -500 (dolor) 30 (sit {line})] TJ ET\n");
        }

        return content.ToString();
    }

    private static string ShownWith(string matrix, string text) => $"BT /F1 10 Tf {matrix} Tm ({text}) Tj ET\n";
}
