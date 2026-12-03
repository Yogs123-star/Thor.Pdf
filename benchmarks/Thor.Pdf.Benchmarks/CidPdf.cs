// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using System.Text;

namespace Thor.Pdf.Benchmarks;

/// <summary>
/// Writes the text of <see cref="SyntheticPdf"/> with a subset Type 0 font: Identity-H two-byte codes, widths in /W,
/// and a ToUnicode CMap. Lines are written the way word processors do, one text object per line with a kerned
/// TJ array, so the lexer sees hexadecimal strings and numbers inside arrays.
/// </summary>
internal static class CidPdf
{
    private const string FontName = "BENCHA+BenchSans";

    /// <summary>Glyphs of printable ASCII follow the standard TrueType order, where the space is glyph 3.</summary>
    private const int AsciiGlyphOffset = 3 - ' ';

    private const int GlyphsPerKernedRun = 5;

    private static readonly int[] Kerning = [-15, 10, -25, 5];

    public static byte[] Create(int pages, int linesPerPage)
    {
        var glyphs = new GlyphMap();
        var contents = new List<byte[]>();
        for (var page = 0; page < pages; page++)
        {
            var content = new StringBuilder();
            for (var line = 0; line < linesPerPage; line++)
            {
                content.Append(CultureInfo.InvariantCulture, $"BT /F1 10 Tf 1 0 0 1 50 {760 - (12 * line)} Tm ");
                AppendKernedRun(content, SyntheticPdf.LineText(page, line), glyphs);
                content.Append(" TJ ET\n");
            }

            contents.Add(Encoding.ASCII.GetBytes(content.ToString()));
        }

        var builder = new BenchmarkPdfBuilder();
        var catalog = builder.Add("<< /Type /Catalog /Pages 2 0 R >>");
        var tree = builder.Reserve();
        var font = AddFont(builder, glyphs);
        var kids = new List<int>();
        foreach (var data in contents)
        {
            var stream = builder.AddStream(data);
            kids.Add(builder.Add(BenchmarkPdfBuilder.Invariant(
                $"<< /Type /Page /Parent {tree} 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 {font} 0 R >> >> /Contents {stream} 0 R >>")));
        }

        builder.Set(tree, BenchmarkPdfBuilder.Invariant($"<< /Type /Pages /Kids [{BenchmarkPdfBuilder.References(kids)}] /Count {kids.Count} >>"));
        return builder.BuildClassic(catalog);
    }

    private static void AppendKernedRun(StringBuilder content, string text, GlyphMap glyphs)
    {
        content.Append('[');
        for (var i = 0; i < text.Length; i += GlyphsPerKernedRun)
        {
            if (i > 0)
            {
                content.Append(CultureInfo.InvariantCulture, $"{Kerning[i / GlyphsPerKernedRun % Kerning.Length]}");
            }

            content.Append('<');
            foreach (var c in text.AsSpan(i, Math.Min(GlyphsPerKernedRun, text.Length - i)))
            {
                content.Append(CultureInfo.InvariantCulture, $"{glyphs.Get(c):X4}");
            }

            content.Append('>');
        }

        content.Append(']');
    }

    private static int AddFont(BenchmarkPdfBuilder builder, GlyphMap glyphs)
    {
        var toUnicode = builder.AddStream(Encoding.ASCII.GetBytes(ToUnicodeCMap(glyphs)));
        var descriptor = builder.Add(
            $"<< /Type /FontDescriptor /FontName /{FontName} /Flags 32 /FontBBox [-166 -225 1000 931] /ItalicAngle 0 /Ascent 905 /Descent -212 /CapHeight 716 /StemV 80 >>");
        var widths = string.Join(' ', Enumerable.Range(' ', '~' - ' ' + 1).Select(c => Width((char)c)));
        var extraWidths = string.Concat(glyphs.Extra.Select(pair => BenchmarkPdfBuilder.Invariant($" {pair.Glyph} [{Width(pair.Character)}]")));
        var descendant = builder.Add(BenchmarkPdfBuilder.Invariant(
            $"<< /Type /Font /Subtype /CIDFontType2 /BaseFont /{FontName} /CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> /FontDescriptor {descriptor} 0 R /CIDToGIDMap /Identity /DW 1000 /W [{' ' + AsciiGlyphOffset} [{widths}]{extraWidths}] >>"));
        return builder.Add(BenchmarkPdfBuilder.Invariant(
            $"<< /Type /Font /Subtype /Type0 /BaseFont /{FontName} /Encoding /Identity-H /DescendantFonts [{descendant} 0 R] /ToUnicode {toUnicode} 0 R >>"));
    }

    /// <summary>One bfrange for printable ASCII, and one bfchar per other character, as subsetting writers produce.</summary>
    private static string ToUnicodeCMap(GlyphMap glyphs)
    {
        var cmap = new StringBuilder("/CIDInit /ProcSet findresource begin\n12 dict begin\nbegincmap\n")
            .Append("/CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def\n")
            .Append("/CMapName /Adobe-Identity-UCS def\n/CMapType 2 def\n")
            .Append("1 begincodespacerange\n<0000> <FFFF>\nendcodespacerange\n")
            .Append(CultureInfo.InvariantCulture, $"1 beginbfrange\n<{' ' + AsciiGlyphOffset:X4}> <{'~' + AsciiGlyphOffset:X4}> <0020>\nendbfrange\n")
            .Append(CultureInfo.InvariantCulture, $"{glyphs.Extra.Count} beginbfchar\n");
        foreach (var (character, glyph) in glyphs.Extra)
        {
            cmap.Append(CultureInfo.InvariantCulture, $"<{glyph:X4}> <{(int)character:X4}>\n");
        }

        return cmap.Append("endbfchar\nendcmap\nCMapName currentdict /CMap defineresource pop\nend\nend\n").ToString();
    }

    /// <summary>Widths close to a sans-serif font, in thousandths of an em.</summary>
    private static int Width(char c) => c switch
    {
        ' ' or '.' or ',' or '\'' or 'i' or 'l' => 278,
        >= '0' and <= '9' => 556,
        >= 'A' and <= 'Z' => 667,
        'm' or 'w' => 833,
        _ => 556,
    };

    /// <summary>Glyph numbers: printable ASCII at their standard place, other characters after it in order of use.</summary>
    private sealed class GlyphMap
    {
        private readonly Dictionary<char, int> _extra = [];

        public List<(char Character, int Glyph)> Extra { get; } = [];

        public int Get(char c)
        {
            if (c is >= ' ' and <= '~')
            {
                return c + AsciiGlyphOffset;
            }

            if (!_extra.TryGetValue(c, out var glyph))
            {
                glyph = '~' + AsciiGlyphOffset + 1 + _extra.Count;
                _extra[c] = glyph;
                Extra.Add((c, glyph));
            }

            return glyph;
        }
    }
}
