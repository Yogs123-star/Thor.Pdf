// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using System.Text;
using Thor.Pdf.Document;
using Thor.Pdf.Geometry;
using Thor.Pdf.Objects;
using Thor.Pdf.Parsing;
using Thor.Pdf.Text;

namespace Thor.Pdf.Tests.Text;

/// <summary>
/// Characterization of the interpreter: every field of every glyph it emits, before layout, for the documents of
/// <see cref="ReadingOrderSnapshotTests"/>. It records what the page snapshots only see through the layout: the
/// baseline, the writing direction and the width of a space. Recorded before OPT-21 changed how glyphs are placed.
/// Snapshots live in Text/EmittedGlyphs. To record them again after an intended change, run these tests alone with
/// THORPDF_UPDATE_SNAPSHOTS=1, then review the difference.
/// </summary>
public sealed class EmittedGlyphSnapshotTests
{
    private const string SnapshotFolder = "EmittedGlyphs";

    [Theory]
    [MemberData(nameof(ReadingOrderSnapshotTests.Documents), MemberType = typeof(ReadingOrderSnapshotTests))]
    public void EmittedGlyphs_MatchTheRecordedSnapshot(string name)
    {
        using var document = ReadingOrderSnapshotTests.Open(name);
        var actual = Snapshot(document);
        if (Environment.GetEnvironmentVariable("THORPDF_UPDATE_SNAPSHOTS") == "1")
        {
            File.WriteAllText(Path.Combine(ReadingOrderSnapshotTests.SourceFolder(), SnapshotFolder, name + ".txt"), actual);
            return;
        }

        var expected = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Text", SnapshotFolder, name + ".txt")).ReplaceLineEndings("\n");
        ReadingOrderSnapshotTests.AssertSameLines(name, expected, actual);
    }

    /// <summary>
    /// From its second glyph on, a horizontal string reuses what does not change within it (OPT-26). A string shown
    /// one character per <c>Tj</c> never does: both must emit the same glyphs, bit for bit, whatever the matrices and
    /// the text state, glyphs skipped at non-finite coordinates included.
    /// </summary>
    [Fact]
    public void AStringShownAtOnce_EmitsTheGlyphsOfItsCharactersShownOneByOne()
    {
        var huge = "1" + new string('0', 200);
        var overflowing = "1" + new string('0', 307);
        var infinite = "1" + new string('0', 400);
        List<(string Before, string Text)> cases =
        [
            ("BT /F1 10 Tf 72 700 Td", "plain words here"),
            ("-1 0 0 1 300 0 cm BT /F1 10 Tf -0.0 -1 1 0 100 400 Tm", "first advance flips"),
            ("-1 -0.0 -0.0 -1 -0.0 -0.0 cm BT /F1 10 Tf 2 Ts -0.0 Tc 1 0 -1 1 -0.0 -0.0 Tm", "all minus"),
            ("BT /F1 10 Tf -100 Tz 3 Tw -1.5 Tc 300 390 Td", "mirror with spaces"),
            ("BT /F1 10 Tf 0 Tz 72 215 Td", "zero scale"),
            ("0.9 0.1 -0.1 0.9 3.3 7.7 cm BT /F1 9.7 Tf 33.3 Tz 0.3 Tc 0.7 Tw 1.1 Ts 0.8660254 0.5 -0.5 0.8660254 72.3 300.1 Tm", "no round value here"),
            // The advances overflow near the 36th glyph: the next ones are skipped, and the text after them is not.
            ($"BT /F1 {overflowing} Tf 0 0 Td", new string('a', 50)),
            ($"{huge} 0 0 {huge} 0 0 cm {huge} 0 0 {huge} 0 0 cm BT /F1 10 Tf 1 1 Td", "infinite ctm"),
            ($"BT /F1 10 Tf {huge} 0 0 1 0 0 Tm {huge} 0 0 1 0 0 cm", "overflowing product"),
            ($"{huge} 0 0 {huge} 0 0 cm BT /F1 10 Tf 1 0 {huge} 1 5 5 Tm", "infinite product"),
            // The linear part of the text matrix is not finite: nothing is reused, and every glyph is skipped.
            ($"BT /F1 10 Tf 1 0 {infinite} 1 5 5 Tm", "infinite text matrix"),
            ($"BT /F1 10 Tf {infinite} 0 0 1 5 5 Tm", "infinite scale"),
        ];
        // Values that are not sums of a few powers of two, so that an operation moved or reordered changes a bit.
        string[] linear = ["1", "-1", "0", "-0.0", "0.5", "-0.3", "2", "0.000001", "0.7071068", "1.1"];
        string[] state = ["0", "-0.0", "1.5", "-2", "0.3", "0.7"];
        string[] scaling = ["100", "-100", "50", "0", "-0.0", "33.3", "97"];
        string[] sizes = ["10", "-10", "0.5", "-0.0", "24", "9.7"];
        var random = new Random(2026);
        string Pick(string[] values) => values[random.Next(values.Length)];
        for (var i = 0; i < 300; i++)
        {
            cases.Add((
                $"{Pick(linear)} {Pick(linear)} {Pick(linear)} {Pick(linear)} {Pick(state)} {random.Next(600)} cm BT /F1 {Pick(sizes)} Tf "
                + $"{Pick(linear)} {Pick(linear)} {Pick(linear)} {Pick(linear)} {Pick(state)} {Pick(state)} Tm {Pick(state)} Tc {Pick(state)} Tw {Pick(scaling)} Tz {Pick(state)} Ts",
                "ab c  de"));
        }

        foreach (var (before, text) in cases)
        {
            // What follows reads the text matrix the string left behind: a string, a kerned array, a move and a new line.
            const string After = " 3 -12 Td (down) Tj 14 TL T* (star) Tj ET Q BT /F1 10 Tf 72 100 Td (after) Tj ET";
            var atOnce = Emitted($"q {before} ({text}) Tj (again) Tj [(ke) -120 (rned)] TJ" + After);
            var oneByOne = Emitted($"q {before} {string.Concat(text.Select(c => $"({c}) Tj "))}(a) Tj (g) Tj (a) Tj (i) Tj (n) Tj [(k)] TJ [(e) -120 (r)] TJ (n) Tj (e) Tj (d) Tj" + After);
            Assert.True(oneByOne == atOnce, $"'{before}' ({text}):\n{oneByOne}\nbut at once:\n{atOnce}");
        }
    }

    private static string Emitted(string content)
    {
        using var document = TestSupport.TestDocuments.Open(content);
        return Snapshot(document) + string.Join('|', document.Pages[0].GetText().Warnings);
    }

    private static string Snapshot(PdfDocument document)
    {
        var builder = new StringBuilder();
        var pages = PageTree.Collect(document.Reader);
        for (var i = 0; i < pages.Count; i++)
        {
            var options = document.Options;
            using var interpreter = new TextInterpreter(document.Reader, document.Fonts, options.MaxFormXObjectDepth, new PageBudget(options, CancellationToken.None));
            interpreter.Run(Content(document.Reader, pages[i]), pages[i].Resources);
            builder.Append(CultureInfo.InvariantCulture, $"page {i + 1} fonts ").AppendJoin(' ', interpreter.FontNames.Select(ReadingOrderSnapshotTests.Quote)).Append('\n');
            foreach (ref readonly var glyph in interpreter.Glyphs)
            {
                Append(builder, in glyph);
            }
        }

        return builder.ToString();
    }

    private static void Append(StringBuilder builder, in EmittedGlyph glyph)
    {
        var quad = glyph.Quad;
        builder.Append(CultureInfo.InvariantCulture, $"glyph {glyph.ContentOrder} {ReadingOrderSnapshotTests.Quote(glyph.Text)} font {glyph.FontIndex} size {glyph.FontSize:R} space {glyph.SpaceWidth:R} whitespace {(glyph.IsWhitespace ? 1 : 0)}");
        builder.Append(CultureInfo.InvariantCulture, $" quad {Point(quad.BottomLeft)} {Point(quad.BottomRight)} {Point(quad.TopRight)} {Point(quad.TopLeft)}");
        builder.Append(CultureInfo.InvariantCulture, $" baseline {Point(glyph.BaselineStart)} {Point(glyph.BaselineEnd)} direction {Point(glyph.Direction)}\n");
    }

    /// <summary>The content of a page, its parts joined by a newline as <see cref="PdfPage"/> joins them.</summary>
    private static byte[] Content(PdfFileReader reader, PageNode page) =>
        reader.Resolve(page.Page.Get("Contents")) switch
        {
            PdfStream stream => reader.DecodeStream(stream),
            PdfArray parts => [.. parts.Select(reader.Resolve).OfType<PdfStream>().SelectMany(part => reader.DecodeStream(part).Append((byte)'\n'))],
            _ => [],
        };

    /// <summary>Round-trip formatting, so that the snapshot records every bit of each coordinate, the sign of zero included.</summary>
    private static string Point(PdfPoint point) => string.Create(CultureInfo.InvariantCulture, $"{point.X:R} {point.Y:R}");
}
