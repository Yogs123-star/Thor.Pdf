// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using static Thor.Pdf.Generators.Tests.GeneratorHarness;

namespace Thor.Pdf.Generators.Tests;

public sealed class FontDataGeneratorTests
{
    private static string RepositoryFile(string name) =>
        Path.Combine(AppContext.BaseDirectory, "FontData", name);

    [Fact]
    public void ValidData_GeneratesTablesThatCompile()
    {
        var outcome = Run(GlyphList("A;0041", "AE;00C6", "dalethatafpatah;05D3 05B2"), StandardFonts());

        Assert.Null(outcome.Run.Exception);
        Assert.Empty(outcome.Run.Diagnostics);
        Assert.Empty(outcome.CompilationErrors);
        Assert.Equal(["GlyphListData.g.cs", "StandardFontData.g.cs", "ZapfDingbatsData.g.cs"], outcome.Run.GeneratedSources.Select(s => s.HintName).Order());
        Assert.Contains("public const int Count = 3;", Source(outcome, "GlyphListData.g.cs"), StringComparison.Ordinal);
        Assert.Contains("internal static class ZapfDingbatsData", Source(outcome, "ZapfDingbatsData.g.cs"), StringComparison.Ordinal);
        Assert.Contains("public const int Count = 1;", Source(outcome, "ZapfDingbatsData.g.cs"), StringComparison.Ordinal);
    }

    [Fact]
    public void RepositoryData_GeneratesWithoutDiagnostics()
    {
        var outcome = Run(
            new DataFile(GlyphListPath, File.ReadAllText(RepositoryFile("glyphlist.txt"))),
            new DataFile(StandardFontsPath, File.ReadAllText(RepositoryFile("standard14.txt"))),
            new DataFile(DingbatsPath, File.ReadAllText(RepositoryFile("zapfdingbats.txt"))));

        Assert.Null(outcome.Run.Exception);
        Assert.Empty(outcome.Run.Diagnostics);
        Assert.Empty(outcome.CompilationErrors);
        Assert.Contains("public const int Count = 201;", Source(outcome, "ZapfDingbatsData.g.cs"), StringComparison.Ordinal);
    }

    [Fact]
    public void MissingDingbatsList_IsReportedByName()
    {
        var outcome = Run(GlyphList("A;0041"), StandardFonts(), Dingbats("a20;2714") with { Tagged = false });

        var error = Assert.Single(outcome.FontDataErrors);
        Assert.Contains("zapfdingbats.txt", error.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Empty(outcome.Run.GeneratedSources);
    }

    [Fact]
    public void MalformedDingbatsLine_IsReportedInItsFile()
    {
        var outcome = Run(GlyphList("A;0041"), StandardFonts(), Dingbats("a20;2714", "a1;zz"));

        var error = Assert.Single(outcome.FontDataErrors);
        Assert.Equal(DingbatsPath, error.Location.GetLineSpan().Path);
        Assert.Equal(1, error.Location.GetLineSpan().StartLinePosition.Line);
    }

    [Fact]
    public void CMaps_AreCompressedIntoEntriesSortedByName()
    {
        var outcome = Run(GlyphList("A;0041"), StandardFonts(), CMap("B-H", "/Ordering (GB1) begincmap endcmap"), CMap("A-H", "/Ordering (Japan1) begincmap\r\nendcmap"));

        Assert.Empty(outcome.Run.Diagnostics);
        Assert.Empty(outcome.CompilationErrors);
        var source = Source(outcome, "PredefinedCMapData.g.cs");
        Assert.Contains("public const int Count = 2;", source, StringComparison.Ordinal);
        Assert.Contains("\"A-HB-H\"u8", source, StringComparison.Ordinal);
    }

    [Fact]
    public void FilesWithoutAnOrdering_AreRejectedAsCMaps()
    {
        // A stray file in the CMaps folder (Thumbs.db, a README) has no CIDSystemInfo: say so rather than ship it.
        var outcome = Run(GlyphList("A;0041"), StandardFonts(), CMap("README", "Notes about these files."));

        var error = Assert.Single(outcome.FontDataErrors);
        Assert.Contains("README", error.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public void CMaps_CompressTheSameWhateverTheirLineEnds()
    {
        var crlf = Run(GlyphList("A;0041"), StandardFonts(), CMap("A-H", "/Ordering (Japan1)\r\nbegincmap\r\n1 begincidchar\r\n<41> 34\r\nendcidchar\r\nendcmap"));
        var lf = Run(GlyphList("A;0041"), StandardFonts(), CMap("A-H", "/Ordering (Japan1)\nbegincmap\n1 begincidchar\n<41> 34\nendcidchar\nendcmap"));

        Assert.Equal(Source(lf, "PredefinedCMapData.g.cs"), Source(crlf, "PredefinedCMapData.g.cs"));
    }

    [Fact]
    public void CMaps_RecordTheOrderingOfTheirCidSystemInfo()
    {
        var outcome = Run(GlyphList("A;0041"), StandardFonts(),
            CMap("B-H", "/CIDSystemInfo 3 dict dup begin /Registry (Adobe) def /Ordering (GB1) def end def"), CMap("A-H", "/Ordering (Japan1) def"));

        Assert.Contains("Orderings => \"Japan1GB1\"u8", Source(outcome, "PredefinedCMapData.g.cs"), StringComparison.Ordinal);
    }

    [Fact]
    public void WithoutCMaps_NoCMapDataIsGenerated()
    {
        var outcome = Run(GlyphList("A;0041"), StandardFonts());

        Assert.DoesNotContain(outcome.Run.GeneratedSources, s => s.HintName == "PredefinedCMapData.g.cs");
    }

    [Fact]
    public void CMapNamesThatWouldBreakTheGeneratedCode_AreRejected()
    {
        var outcome = Run(GlyphList("A;0041"), StandardFonts(), CMap("Bad\"Name", "/Ordering (Japan1) begincmap endcmap"));

        var error = Assert.Single(outcome.FontDataErrors);
        Assert.Contains("Bad\"Name", error.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.DoesNotContain(outcome.Run.GeneratedSources, s => s.HintName == "PredefinedCMapData.g.cs");
    }

    [Fact]
    public void RepositoryCMaps_GenerateWithoutDiagnostics()
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "FontData", "CMaps");
        var cmaps = Directory.GetFiles(folder).Select(path => CMap(Path.GetFileName(path), File.ReadAllText(path))).ToArray();
        var outcome = Run([GlyphList("A;0041"), StandardFonts(), .. cmaps]);

        Assert.Empty(outcome.Run.Diagnostics);
        Assert.Empty(outcome.CompilationErrors);
        Assert.Contains("public const int Count = 59;", Source(outcome, "PredefinedCMapData.g.cs"), StringComparison.Ordinal);
    }

    private static string Source(GeneratorOutcome outcome, string hintName) =>
        outcome.Run.GeneratedSources.Single(s => s.HintName == hintName).SourceText.ToString();

    [Fact]
    public void MalformedHexadecimal_IsReportedAtItsLineRatherThanCrashing()
    {
        var outcome = Run(GlyphList("A;0041", "B;zz"), StandardFonts());

        Assert.Null(outcome.Run.Exception);
        var error = Assert.Single(outcome.FontDataErrors);
        Assert.Equal(GlyphListPath, error.Location.GetLineSpan().Path);
        Assert.Equal(1, error.Location.GetLineSpan().StartLinePosition.Line);
    }

    [Theory]
    [InlineData("110000")]
    [InlineData("D800")]
    [InlineData("FFFFFFFFF")]
    public void CodePointsOutsideUnicode_AreRejected(string hex)
    {
        var outcome = Run(GlyphList("A;0041", "B;" + hex), StandardFonts());

        Assert.Null(outcome.Run.Exception);
        Assert.Single(outcome.FontDataErrors);
    }

    [Fact]
    public void EmptyGlyphList_IsRejected()
    {
        var outcome = Run(GlyphList("# only a comment"), StandardFonts());

        Assert.Single(outcome.FontDataErrors);
    }

    [Fact]
    public void MetricsWithoutFourteenFonts_AreRejected()
    {
        var outcome = Run(GlyphList("A;0041", "AE;00C6"), StandardFonts(fontCount: 13));

        Assert.Single(outcome.FontDataErrors);
    }

    [Fact]
    public void UnrecognizedMetricsLines_AreReportedAtTheirLine()
    {
        var file = StandardFonts();
        var outcome = Run(GlyphList("A;0041", "AE;00C6"), file with { Text = file.Text + "\nC 66 B" });

        var error = Assert.Single(outcome.FontDataErrors);
        Assert.Equal(StandardFontsPath, error.Location.GetLineSpan().Path);
    }

    [Theory]
    [InlineData("C 66 f_i 500")]
    [InlineData("C 66 a.sc 500")]
    [InlineData("C 66 uni0042 500")]
    public void AlgorithmicGlyphNamesMissingFromTheList_AreRejected(string glyphLine)
    {
        var outcome = Run(GlyphList("A;0041", "AE;00C6"), StandardFonts(14, "C 65 A 600", glyphLine));

        Assert.NotEmpty(outcome.FontDataErrors);
        Assert.Null(outcome.Run.Exception);
    }

    [Fact]
    public void FontNamesThatWouldBreakTheGeneratedCode_AreRejected()
    {
        var file = StandardFonts();
        var outcome = Run(GlyphList("A;0041", "AE;00C6"), file with { Text = file.Text.Replace("F Font3 ", "F Bad\"Name ", StringComparison.Ordinal) });

        Assert.Contains(outcome.FontDataErrors, e => e.GetMessage(System.Globalization.CultureInfo.InvariantCulture).Contains("Bad\"Name", StringComparison.Ordinal));
        Assert.Empty(outcome.Run.GeneratedSources);
    }

    [Fact]
    public void FilesWithoutTheFontDataMetadata_AreIgnored()
    {
        var outcome = Run(GlyphList("A;0041") with { Tagged = false }, StandardFonts() with { Tagged = false });

        Assert.Single(outcome.FontDataErrors);
        Assert.Empty(outcome.Run.GeneratedSources);
    }

    [Fact]
    public void ManyErrors_AreCappedWithASummary()
    {
        var lines = Enumerable.Range(0, 30).Select(i => $"Bad{i};zz").Prepend("A;0041").ToArray();
        var outcome = Run(GlyphList(lines), StandardFonts());

        var errors = outcome.FontDataErrors.ToList();
        Assert.Equal(21, errors.Count);
        Assert.Contains("10 more", errors[^1].GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }
}
