// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using System.Text;
using Thor.Pdf.Document;
using Thor.Pdf.Geometry;

namespace Thor.Pdf.Tests.Text;

/// <summary>
/// Characterization of the public details of every glyph that <see cref="ReadingOrderSnapshotTests"/> does not record:
/// the four corners of its quadrilateral, its font name and size, and whether it is whitespace, for the same documents.
/// Recorded before OPT-06 changed how pages keep their glyphs. Snapshots live in Text/GlyphDetails. To record them
/// again after an intended change, run these tests alone with THORPDF_UPDATE_SNAPSHOTS=1, then review the difference.
/// </summary>
public sealed class GlyphDetailsSnapshotTests
{
    private const string SnapshotFolder = "GlyphDetails";

    [Theory]
    [MemberData(nameof(ReadingOrderSnapshotTests.Documents), MemberType = typeof(ReadingOrderSnapshotTests))]
    public void Glyphs_MatchTheRecordedSnapshot(string name)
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

    private static string Snapshot(PdfDocument document)
    {
        var builder = new StringBuilder();
        foreach (var page in document.Pages)
        {
            builder.Append(CultureInfo.InvariantCulture, $"page {page.Number}\n");
            foreach (var glyph in page.GetText().Glyphs)
            {
                var quad = glyph.Quad;
                builder.Append(CultureInfo.InvariantCulture, $"glyph {glyph.ContentOrder} {ReadingOrderSnapshotTests.Quote(glyph.Text)}");
                builder.Append(CultureInfo.InvariantCulture, $" font {ReadingOrderSnapshotTests.Quote(glyph.FontName)} size {glyph.FontSize:R} whitespace {(glyph.IsWhitespace ? 1 : 0)}");
                builder.Append(CultureInfo.InvariantCulture, $" quad {Point(quad.BottomLeft)} {Point(quad.BottomRight)} {Point(quad.TopRight)} {Point(quad.TopLeft)}\n");
            }
        }

        return builder.ToString();
    }

    /// <summary>Round-trip formatting, so that the snapshot records every bit of each coordinate.</summary>
    private static string Point(PdfPoint point) => string.Create(CultureInfo.InvariantCulture, $"{point.X:R} {point.Y:R}");
}
