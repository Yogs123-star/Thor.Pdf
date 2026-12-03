// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using System.Text;
using Thor.Pdf.Tests.TestSupport;
using static Thor.Pdf.Tests.TestSupport.TestDocuments;

namespace Thor.Pdf.Tests.Text;

/// <summary>
/// Pages that lock how the interpreter places glyphs, added before OPT-21: signed zeros in the matrices, rotated,
/// skewed and scaled text, the text state operators in every direction, odd font sizes, and the code, Unicode and
/// width lookups of Type 0 fonts. The lexer reads <c>-0</c> as +0, so negative zeros are written <c>-0.0</c>.
/// </summary>
internal static partial class ReadingOrderDocuments
{
    /// <summary>Matrices with negative zeros, rotations, skews and scales, in the text matrix and the CTM.</summary>
    private static string SignedZerosAndMatrices() =>
        "BT /F1 10 Tf 1 -0.0 -0.0 1 72 700 Tm (minus zero flat) Tj ET\n"
        + "BT /F1 10 Tf -0.0 1 -1 -0.0 300 400 Tm (minus zero up) Tj ET\n"
        // Each pair differs only by the sign of a zero, which the second keeps in its direction: (-1, 0) then (-1, -0),
        // (0, -1) then (-0, -1). A cache of the direction that confused 0 and -0 would repeat the first.
        + "BT /F1 10 Tf -1 0 0 -1 400 670 Tm (plain down) Tj ET\n"
        + "BT /F1 10 Tf -1 -0.0 0 -1 400 650 Tm (minus zero down) Tj ET\n"
        + "BT /F1 10 Tf 0 -1 -1 0 450 520 Tm (plain mirror) Tj ET\n"
        + "BT /F1 10 Tf -0.0 -1 -1 -0.0 450 500 Tm (minus zero mirror) Tj ET\n"
        + "BT /F1 10 Tf -0.0 -1 1 -0.0 470 500 Tm (minus zero dn) Tj ET\n"
        // The first advance turns the -0 of the text matrix into +0: the first glyph goes (0, -1), the next ones (-0, -1).
        + "q -1 0 0 1 300 0 cm BT /F1 10 Tf -0.0 -1 1 0 100 400 Tm (first advance flips) Tj ET Q\n"
        + "q -0.0 1 -1 -0.0 500 100 cm BT /F1 10 Tf 0 0 Td (cm minus zero) Tj ET Q\n"
        + "q 1 0 0 1 -0.0 -0.0 cm BT /F1 10 Tf -0.0 -0.0 Td (zero td) Tj -0.0 -12 Td (next) Tj ET Q\n"
        + "BT /F1 10 Tf 1 0 0.3 1 72 600 Tm (skewed italic) Tj ET\n"
        + "BT /F1 10 Tf 1 0.2 0 1 72 580 Tm (sheared up) Tj ET\n"
        + "BT /F1 10 Tf 2 0 0 0.5 72 560 Tm (stretched) Tj ET\n"
        + "BT /F1 10 Tf 0.7071068 0.7071068 -0.7071068 0.7071068 200 200 Tm (forty five) Tj ET\n"
        + "q 0.5 0 0 0.5 0 0 cm BT /F1 20 Tf 144 1000 Td (half scale) Tj ET Q\n"
        + "q 0 1 -1 0 612 0 cm BT /F1 10 Tf 72 72 Td (page turned) Tj ET Q\n"
        + "q 1 0 0.5 1 0 0 cm 0 1 -1 0 0 0 cm BT /F1 10 Tf 0.8660254 0.5 -0.5 0.8660254 100 300 Tm (both turned) Tj ET Q\n"
        // Glyphs at the origin, with a quad from the baseline (2 Ts). Coordinates are never -0: the CTM starts from a +0
        // translation, and a zero sum with a +0 term is +0. Only directions, which skip the translation, keep -0.
        + "q -1 0 -1 1 -0.0 -0.0 cm BT /F1 10 Tf 2 Ts (origin minus) Tj 0 Ts ET Q\n"
        + "q -1 -0.0 -0.0 -1 -0.0 -0.0 cm BT /F1 10 Tf 2 Ts -0.0 Tc (all minus) Tj 0 Ts 0 Tc ET Q\n";

    /// <summary>Tc, Tw, Tz, Ts and TL in rotated, skewed and mirrored text, with kerning, and odd font sizes.</summary>
    private static string TextStateInEveryDirection() =>
        "BT /F1 10 Tf 0 1 -1 0 100 100 Tm 2 Tc 3 Tw (spaced up text) Tj 0 Tc 0 Tw ET\n"
        + "BT /F1 10 Tf 1 0 0.25 1 72 700 Tm 50 Tz (narrow skew) Tj 100 Tz ET\n"
        + "BT /F1 10 Tf -1 0 0 1 400 680 Tm 4 Ts (rise mirror) Tj 0 Ts ET\n"
        + "BT /F1 10 Tf 0.8660254 0.5 -0.5 0.8660254 250 400 Tm 14 TL (rotated one) Tj T* (rotated two) Tj (three) ' 1 0.5 (four) \" 0 Tw 0 Tc ET\n"
        + "BT /F1 10 Tf 0.8660254 -0.5 0.5 0.8660254 72 300 Tm [(Ker) -250 (ned) 120 ( ro) -0.0 (tated)] TJ ET\n"
        + "BT /F1 10 Tf -1.5 Tc 72 250 Td (negative spacing) Tj 0 Tc ET\n"
        + "BT /F1 10 Tf -0.0 Tz 72 230 Td (minus zero scale) Tj 100 Tz ET\n"
        + "BT /F1 10 Tf 0 Tz 72 215 Td (zero scale) Tj 100 Tz ET\n"
        + "BT /F1 10 Tf -50 Tz 300 200 Td [(mirror) 300 (kern)] TJ 100 Tz ET\n"
        + "BT /F1 10 Tf -0.0 Ts -0.0 Tc -0.0 Tw 72 180 Td (minus zero state) Tj 0 Ts 0 Tc 0 Tw ET\n"
        + "BT /F1 -10 Tf 300 160 Td (negative size) Tj ET\n"
        + "BT /F1 -0.0 Tf 72 140 Td (minus zero size) Tj ET\n"
        + "BT /F1 0 Tf 72 130 Td (zero size) Tj ET\n"
        + "BT /F1 0.25 Tf 72 120 Td (tiny) Tj /F1 72 Tf 0 -60 Td (Huge) Tj ET\n";

    /// <summary>Text objects drawn with random matrices and text states, from a fixed seed, to catch any bit that a cache would change.</summary>
    private static string RandomPlacements()
    {
        string[] linear = ["1", "-1", "0", "-0.0", "0.5", "-0.25", "2", "0.000001"];
        string[] spacing = ["0", "-0.0", "1.5", "-2"];
        string[] scaling = ["100", "-100", "50", "0", "-0.0"];
        string[] sizes = ["10", "-10", "0.5", "-0.0", "24"];
        string[] words = ["ab", "a b", "xyz w", "m", "  "];
        string[] zeros = ["0", "-0.0"];
        var random = new Random(2026);
        string Pick(string[] values) => values[random.Next(values.Length)];

        // A quarter of the offsets are zeros of either sign, so that some glyphs start at the origin.
        string Offset(int max) => random.Next(4) == 0 ? Pick(zeros) : random.Next(max).ToString(CultureInfo.InvariantCulture);
        var content = new StringBuilder();
        for (var i = 0; i < 150; i++)
        {
            content.Append(CultureInfo.InvariantCulture, $"q {Pick(linear)} {Pick(linear)} {Pick(linear)} {Pick(linear)} {Offset(600)} {Offset(780)} cm ");
            content.Append(CultureInfo.InvariantCulture, $"BT /F1 {Pick(sizes)} Tf {Pick(linear)} {Pick(linear)} {Pick(linear)} {Pick(linear)} {Offset(50)} {Offset(50)} Tm ");
            content.Append(CultureInfo.InvariantCulture, $"{Pick(spacing)} Tc {Pick(spacing)} Tw {Pick(scaling)} Tz {Pick(spacing)} Ts ");
            content.Append(random.Next(2) == 0
                ? $"({Pick(words)}) Tj"
                : $"[({Pick(words)}) {Pick(spacing)}00 ({Pick(words)}) {Pick(spacing)} ({Pick(words)})] TJ");
            content.Append(" 0 Tc 0 Tw 100 Tz 0 Ts ET Q\n");
        }

        return content.ToString();
    }

    /// <summary>
    /// Type 0 fonts: two-byte ToUnicode codes in bfchar and in both bfrange forms, codes it does not map, widths from
    /// <c>/W</c> lists and ranges (overlapping, and a list inside a range) and from <c>/DW</c>; a vertical font with
    /// <c>/W2</c> and <c>/DW2</c>; and an embedded CMap with codes of one and two bytes.
    /// </summary>
    private static byte[] CidMetrics()
    {
        var builder = new TestPdfBuilder();
        var horizontal = AddCidFont(
            builder,
            "3 beginbfchar\n<0003> <0020>\n<0141> <0141>\n<0005> <00660066>\nendbfchar\n2 beginbfrange\n<00F0> <0110> <00F0>\n<0200> <0202> [<0041> <D835DC00> <0043>]\nendbfrange",
            metrics: "/DW 450 /W [3 [250] 5 [600 610 620] 240 260 720 250 [333] 10 30 500 20 25 800 321 [900] 512 513 0]");
        var vertical = AddCidFont(builder, "1 beginbfrange\n<0001> <0007> <0041>\nendbfrange", "/Identity-V", "/DW 1000 /W [1 [500 600]] /DW2 [880 -1000] /W2 [1 [-900 250 880] 3 4 -700 500 880]");
        var encoding = builder.AddStream("/CIDInit /ProcSet findresource begin\n12 dict begin\nbegincmap\n/CMapName /Test-Mixed def\n"
            + "2 begincodespacerange\n<00> <80>\n<8140> <9FFC>\nendcodespacerange\n1 begincidchar\n<41> 3\nendcidchar\n1 begincidrange\n<8140> <8142> 10\nendcidrange\n"
            + "endcmap\nCMapName currentdict /CMap defineresource pop\nend\nend\n");
        var mixed = AddCidFont(builder, "1 beginbfchar\n<41> <0058>\nendbfchar\n1 beginbfrange\n<8140> <8142> <3042>\nendbfrange", $"{encoding} 0 R");
        var content = "BT /F2 10 Tf 72 700 Td <0003000500060007000A000F00140016001A001C0050> Tj ET\n"
            + "BT /F2 10 Tf 72 680 Td <00F000F500FA00FF0100010A01100141020002010202FFFF0000> Tj ET\n"
            + "BT /F2 12 Tf 2 Tc 5 Tw 3 Ts 80 Tz 72 660 Td [<00030020> -300 <0005> 250 <0141>] TJ 0 Tc 0 Tw 0 Ts 100 Tz ET\n"
            + "BT /F2 10 Tf 0 1 -1 0 500 300 Tm <02000201000A> Tj ET\n"
            + "BT /F3 10 Tf 300 600 Td <0001000200030004000500060007> Tj ET\n"
            + "BT /F3 12 Tf 2 Tc 1 Ts 260 600 Td [<0001> -300 <0002> 200 <0003>] TJ 0 Tc 0 Ts ET\n"
            + "BT /F3 10 Tf 0 1 -1 0 200 300 Tm <00010002> Tj ET\n"
            + "BT /F4 10 Tf 72 400 Td <418140418141428142> Tj ET\n";
        return SinglePage(builder, $"<< /Font << /F2 {horizontal} 0 R /F3 {vertical} 0 R /F4 {mixed} 0 R >> >>", content);
    }
}
