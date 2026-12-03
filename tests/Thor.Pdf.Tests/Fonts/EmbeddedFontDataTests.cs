// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using System.Text;
using Thor.Pdf.Fonts;

namespace Thor.Pdf.Tests.Fonts;

/// <summary>
/// Characterization tests for the compiled font tables: every entry of the source text files must give exactly what
/// the original text parser gave. The files are read here with that original algorithm, as an independent reference.
/// </summary>
public sealed class EmbeddedFontDataTests
{
    private static readonly string DataDirectory = Path.Combine(AppContext.BaseDirectory, "FontData");

    private sealed record ReferenceGlyph(int Code, string Name, int Width);

    private sealed record ReferenceFont(string Name, double Ascender, double Descender, List<ReferenceGlyph> Glyphs);

    private static Dictionary<string, string> ReadGlyphList()
    {
        var table = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in File.ReadLines(Path.Combine(DataDirectory, "glyphlist.txt")))
        {
            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }

            var separator = line.IndexOf(';', StringComparison.Ordinal);
            var builder = new StringBuilder();
            foreach (var hex in line[(separator + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                builder.Append(char.ConvertFromUtf32(int.Parse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture)));
            }

            table.TryAdd(line[..separator], builder.ToString());
        }

        return table;
    }

    private static List<ReferenceFont> ReadMetrics()
    {
        var fonts = new List<ReferenceFont>();
        foreach (var line in File.ReadLines(Path.Combine(DataDirectory, "standard14.txt")))
        {
            var parts = line.Split(' ');
            if (parts[0] == "F")
            {
                fonts.Add(new ReferenceFont(parts[1], double.Parse(parts[2], CultureInfo.InvariantCulture), double.Parse(parts[3], CultureInfo.InvariantCulture), []));
            }
            else if (parts[0] == "C")
            {
                fonts[^1].Glyphs.Add(new ReferenceGlyph(int.Parse(parts[1], CultureInfo.InvariantCulture), parts[2], int.Parse(parts[3], CultureInfo.InvariantCulture)));
            }
        }

        return fonts;
    }

    [Fact]
    public void GlyphList_GivesTheSameTextForEveryAdobeGlyphName()
    {
        var reference = ReadGlyphList();
        Assert.Equal(4281, reference.Count);
        var mismatches = reference.Where(pair => GlyphList.ToUnicode(pair.Key) != pair.Value).Select(pair => pair.Key).ToList();
        Assert.Empty(mismatches);
    }

    [Theory]
    [InlineData("A")]
    [InlineData("zero")]
    [InlineData("zcaron")]
    [InlineData("dalethatafpatah")]
    public void GlyphList_FindsTheFirstAndLastAndMultiCodePointEntries(string name)
    {
        Assert.Equal(ReadGlyphList()[name], GlyphList.ToUnicode(name));
    }

    [Theory]
    [InlineData("a")]
    [InlineData("zzzz")]
    [InlineData("AAAA")]
    [InlineData("é")]
    public void GlyphList_ReturnsNullForNamesBetweenOrOutsideTheEntries(string name)
    {
        Assert.Equal(ReadGlyphList().GetValueOrDefault(name), GlyphList.ToUnicode(name));
    }

    [Fact]
    public void StandardFonts_GiveTheSameMetricsForEveryGlyph()
    {
        var mismatches = new List<string>();
        foreach (var font in ReadMetrics())
        {
            var metrics = StandardFontMetrics.Find(font.Name);
            Assert.NotNull(metrics);
            Assert.Equal(font.Name, metrics.Name);
            Assert.Equal(font.Ascender, metrics.Ascender);
            Assert.Equal(font.Descender, metrics.Descender);
            CompareWidths(font, metrics, mismatches);
            CompareBuiltInEncoding(font, metrics, mismatches);
        }

        Assert.Empty(mismatches);
    }

    private static void CompareWidths(ReferenceFont font, StandardFontMetrics metrics, List<string> mismatches)
    {
        var byUnicode = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var glyph in font.Glyphs)
        {
            if (metrics.GetWidth(glyph.Name, null) != glyph.Width)
            {
                mismatches.Add($"{font.Name} {glyph.Name} by name");
            }

            if (GlyphList.ToUnicode(glyph.Name) is { } unicode)
            {
                byUnicode.TryAdd(unicode, glyph.Width);
            }
        }

        foreach (var (unicode, width) in byUnicode)
        {
            if (metrics.GetWidth(null, unicode) != width)
            {
                mismatches.Add($"{font.Name} U+{(int)unicode[0]:X4} by Unicode");
            }
        }

        if (metrics.GetWidth("notaglyph", "\u0001") is not null)
        {
            mismatches.Add($"{font.Name} unknown glyph");
        }
    }

    private static void CompareBuiltInEncoding(ReferenceFont font, StandardFontMetrics metrics, List<string> mismatches)
    {
        var expected = new string?[256];
        foreach (var glyph in font.Glyphs.Where(g => g.Code is >= 0 and < 256))
        {
            expected[glyph.Code] = glyph.Name;
        }

        for (var code = 0; code < 256; code++)
        {
            if (metrics.BuiltInEncoding[code] != expected[code])
            {
                mismatches.Add($"{font.Name} code {code}");
            }
        }
    }

    [Fact]
    public void FontTables_AreCompiledIntoTheAssemblyRatherThanReadFromResources()
    {
        Assert.DoesNotContain(typeof(GlyphList).Assembly.GetManifestResourceNames(), name => name.EndsWith(".txt", StringComparison.Ordinal));
    }

    /// <summary>
    /// In an optimized build the tables are read in place, so a lookup allocates nothing. A Debug build disables the
    /// JIT expansion of <c>RuntimeHelpers.CreateSpan</c> and allocates a small handle per access; the bound still
    /// catches a real regression, such as a table copied to the heap on every access (kilobytes per lookup).
    /// </summary>
    [Fact]
    public void FontTableLookups_DoNotAllocateInOptimizedBuilds()
    {
        GlyphList.ToUnicode("eacute");
        var helvetica = StandardFontMetrics.Find("Helvetica")!;
        helvetica.GetWidth("eacute", null);
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 1000; i++)
        {
            GlyphList.ToUnicode("eacute");
            helvetica.GetWidth("eacute", null);
            helvetica.GetWidth(null, "A");
        }

        var perIteration = (GC.GetAllocatedBytesForCurrentThread() - before) / 1000.0;
        var optimized = typeof(GlyphList).Assembly.GetCustomAttributes(typeof(System.Diagnostics.DebuggableAttribute), false)
            .Cast<System.Diagnostics.DebuggableAttribute>().All(a => !a.IsJITOptimizerDisabled);
        Assert.True(optimized ? perIteration == 0 : perIteration < 2048, $"{perIteration} bytes allocated per iteration (optimized build: {optimized}).");
    }
}
