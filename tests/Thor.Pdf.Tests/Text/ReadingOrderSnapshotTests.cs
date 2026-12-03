// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using Thor.Pdf.Document;
using Thor.Pdf.Geometry;
using Thor.Pdf.Text;

namespace Thor.Pdf.Tests.Text;

/// <summary>
/// Characterization of the layout engine: for each document, the page text, the character to glyph map, the glyph
/// order and the exact boxes of every line and glyph must match the snapshot recorded before lot A1 optimized the
/// layout. Snapshots live in Text/ReadingOrder. To record them again after an intended change, run the tests with
/// THORPDF_UPDATE_SNAPSHOTS=1, then review the difference before committing it.
/// </summary>
public sealed class ReadingOrderSnapshotTests
{
    private const string SnapshotFolder = "ReadingOrder";

    private static readonly string[] Fixtures = ["latex-fr", "edge-invoice"];

    public static TheoryData<string> Documents
    {
        get
        {
            var data = new TheoryData<string>();
            foreach (var name in ReadingOrderDocuments.All.Keys.Concat(Fixtures))
            {
                data.Add(name);
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Documents))]
    public void Layout_MatchesTheRecordedSnapshot(string name)
    {
        using var document = Open(name);
        var actual = Snapshot(document);
        if (Environment.GetEnvironmentVariable("THORPDF_UPDATE_SNAPSHOTS") == "1")
        {
            File.WriteAllText(Path.Combine(SourceFolder(), SnapshotFolder, name + ".txt"), actual);
            return;
        }

        var expected = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Text", SnapshotFolder, name + ".txt")).ReplaceLineEndings("\n");
        AssertSameLines(name, expected, actual);
    }

    internal static PdfDocument Open(string name) =>
        ReadingOrderDocuments.All.TryGetValue(name, out var create)
            ? PdfDocument.Open(create())
            : PdfDocument.Open(Path.Combine(AppContext.BaseDirectory, "Fixtures", name + ".pdf"));

    private static string Snapshot(PdfDocument document)
    {
        var builder = new StringBuilder();
        foreach (var page in document.Pages)
        {
            AppendPage(builder, page.GetText());
        }

        return builder.ToString();
    }

    private static void AppendPage(StringBuilder builder, PdfPageText page)
    {
        builder.Append(CultureInfo.InvariantCulture, $"page {page.PageNumber}\n");
        builder.Append("text ").Append(Quote(page.Text)).Append('\n');
        builder.Append("map ").AppendJoin(' ', Enumerable.Range(0, page.Text.Length).Select(i => Number(page.GlyphIndexAt(i)))).Append('\n');
        builder.Append("glyph-order ").AppendJoin(' ', page.Glyphs.Select(glyph => Number(glyph.ContentOrder))).Append('\n');
        builder.Append("glyph-lines ").AppendJoin(' ', Enumerable.Range(0, page.Glyphs.Count).Select(i => Number(page.LineIndexOf(i)))).Append('\n');
        for (var i = 0; i < page.Lines.Count; i++)
        {
            var line = page.Lines[i];
            builder.Append(CultureInfo.InvariantCulture, $"line {i} start {line.StartIndex} box {Box(line.Bounds)} text {Quote(line.Text)}\n");
            foreach (var glyph in line.Glyphs)
            {
                builder.Append(CultureInfo.InvariantCulture, $"  glyph {glyph.ContentOrder} {Quote(glyph.Text)} box {Box(glyph.Bounds)}\n");
            }
        }
    }

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>Round-trip formatting, so that the snapshot records every bit of each coordinate.</summary>
    private static string Box(PdfRectangle box) =>
        string.Create(CultureInfo.InvariantCulture, $"{box.Left:R} {box.Bottom:R} {box.Right:R} {box.Top:R}");

    /// <summary>Quotes text with every character outside printable ASCII escaped, so that snapshots stay ASCII.</summary>
    internal static string Quote(string text)
    {
        var builder = new StringBuilder("\"");
        foreach (var c in text)
        {
            if (c is < ' ' or > '~' or '"' or '\\')
            {
                builder.Append(CultureInfo.InvariantCulture, $"\\x{(int)c:X4}");
            }
            else
            {
                builder.Append(c);
            }
        }

        return builder.Append('"').ToString();
    }

    internal static void AssertSameLines(string name, string expected, string actual)
    {
        var expectedLines = expected.Split('\n');
        var actualLines = actual.Split('\n');
        for (var i = 0; i < Math.Min(expectedLines.Length, actualLines.Length); i++)
        {
            Assert.True(expectedLines[i] == actualLines[i], $"{name}, line {i + 1}:\nexpected: {expectedLines[i]}\nactual:   {actualLines[i]}");
        }

        Assert.True(expectedLines.Length == actualLines.Length, $"{name}: {actualLines.Length} lines instead of {expectedLines.Length}.");
    }

    internal static string SourceFolder([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;
}
