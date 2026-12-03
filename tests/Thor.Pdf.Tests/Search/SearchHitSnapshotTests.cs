// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using System.Text;
using Thor.Pdf.Document;
using Thor.Pdf.Geometry;
using Thor.Pdf.Search;
using Thor.Pdf.Tests.Text;

namespace Thor.Pdf.Tests.Search;

/// <summary>
/// Characterization of every field of every search hit, for the documents of <see cref="ReadingOrderSnapshotTests"/>:
/// each word with a short context, single letters (ligatures, accents, hits inside one glyph) and phrases across a line
/// break (one area per line). Recorded before OPT-09 changed how hits are built. Snapshots live in Search/Hits. To
/// record them again after an intended change, run these tests alone with THORPDF_UPDATE_SNAPSHOTS=1, then review the
/// difference.
/// </summary>
public sealed class SearchHitSnapshotTests
{
    private const string SnapshotFolder = "Hits";
    private const int PhrasesPerPage = 12;

    [Theory]
    [MemberData(nameof(ReadingOrderSnapshotTests.Documents), MemberType = typeof(ReadingOrderSnapshotTests))]
    public void Hits_MatchTheRecordedSnapshot(string name)
    {
        using var document = ReadingOrderSnapshotTests.Open(name);
        var actual = Snapshot(document);
        if (Environment.GetEnvironmentVariable("THORPDF_UPDATE_SNAPSHOTS") == "1")
        {
            File.WriteAllText(Path.Combine(ReadingOrderSnapshotTests.SourceFolder(), SnapshotFolder, name + ".txt"), actual);
            return;
        }

        var expected = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Search", SnapshotFolder, name + ".txt")).ReplaceLineEndings("\n");
        ReadingOrderSnapshotTests.AssertSameLines(name, expected, actual);
    }

    private static string Snapshot(PdfDocument document)
    {
        var builder = new StringBuilder();
        foreach (var (query, label, options) in Queries(document))
        {
            builder.Append(CultureInfo.InvariantCulture, $"query {ReadingOrderSnapshotTests.Quote(query)} {label}\n");
            foreach (var hit in document.Search(query, options))
            {
                Append(builder, hit);
            }
        }

        return builder.ToString();
    }

    private static IEnumerable<(string Query, string Label, PdfSearchOptions Options)> Queries(PdfDocument document)
    {
        yield return (@"\S+", "regex, context 3", new PdfSearchOptions { UseRegex = true, ContextLength = 3 });
        yield return ("e", "ignoring diacritics", new PdfSearchOptions { IgnoreDiacritics = true });
        yield return ("i", "default", PdfSearchOptions.Default);
        foreach (var phrase in document.Pages.SelectMany(PhrasesAcrossLines).Distinct(StringComparer.Ordinal))
        {
            yield return (phrase, "across lines", PdfSearchOptions.Default);
        }
    }

    /// <summary>The last word of a line and the first of the next, which a hit covers with one area per line.</summary>
    private static IEnumerable<string> PhrasesAcrossLines(PdfPage page)
    {
        var lines = page.GetText().Text.Split('\n');
        for (var i = 0; i + 1 < lines.Length && i < PhrasesPerPage; i++)
        {
            var last = lines[i].Split(' ', StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
            var first = lines[i + 1].Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            if (last is not null && first is not null)
            {
                yield return last + " " + first;
            }
        }
    }

    private static void Append(StringBuilder builder, PdfSearchHit hit)
    {
        builder.Append(CultureInfo.InvariantCulture, $"hit page {hit.PageNumber} at {hit.StartIndex} length {hit.Length}");
        builder.Append(CultureInfo.InvariantCulture, $" text {ReadingOrderSnapshotTests.Quote(hit.Text)} context {ReadingOrderSnapshotTests.Quote(hit.Context)}\n");
        foreach (var area in hit.Rectangles)
        {
            builder.Append(CultureInfo.InvariantCulture, $"  rect {area.Left:R} {area.Bottom:R} {area.Right:R} {area.Top:R}\n");
        }

        foreach (var quad in hit.Quads)
        {
            builder.Append(CultureInfo.InvariantCulture, $"  quad {Point(quad.BottomLeft)} {Point(quad.BottomRight)} {Point(quad.TopRight)} {Point(quad.TopLeft)}\n");
        }
    }

    /// <summary>Round-trip formatting, so that the snapshot records every bit of each coordinate.</summary>
    private static string Point(PdfPoint point) => string.Create(CultureInfo.InvariantCulture, $"{point.X:R} {point.Y:R}");
}
