// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using Thor.Pdf.Document;

namespace Thor.Pdf.Tests.TestSupport;

/// <summary>Ready-made test documents built on <see cref="TestPdfBuilder"/>.</summary>
internal static class TestDocuments
{
    /// <summary>A simple font whose glyphs all advance <paramref name="width"/> thousandths of an em, ascent 800, descent -200.</summary>
    public static string MonoFont(string baseFont = "TestMono", int width = 500, string encoding = "/WinAnsiEncoding", string extra = "") =>
        string.Create(CultureInfo.InvariantCulture,
            $"<< /Type /Font /Subtype /Type1 /BaseFont /{baseFont} /FirstChar 32 /LastChar 255 /Widths [{string.Join(' ', Enumerable.Repeat(width, 224))}] /Encoding {encoding} /FontDescriptor << /Type /FontDescriptor /FontName /{baseFont} /Flags 32 /Ascent 800 /Descent -200 >> {extra} >>");

    /// <summary>Builds a document with one page per content stream. Fonts are keyed by resource name.</summary>
    public static byte[] Create(
        IReadOnlyList<string> pageContents,
        IReadOnlyDictionary<string, string>? fonts = null,
        XrefStyle style = XrefStyle.Classic,
        bool compress = false,
        string pageExtra = "",
        string extraResources = "")
    {
        var builder = new TestPdfBuilder();
        fonts ??= new Dictionary<string, string> { ["F1"] = MonoFont() };
        var fontEntries = fonts.Select(pair => string.Create(CultureInfo.InvariantCulture, $"/{pair.Key} {builder.Add(pair.Value)} 0 R"));
        var fontResources = "<< " + string.Join(' ', fontEntries) + " >>";
        return CreatePages(builder, fontResources, pageContents, style, compress, pageExtra, extraResources);
    }

    /// <summary>Builds a document with one page per content stream, on a builder that already holds the fonts named by <paramref name="fontResources"/>.</summary>
    public static byte[] CreatePages(
        TestPdfBuilder builder,
        string fontResources,
        IReadOnlyList<string> pageContents,
        XrefStyle style = XrefStyle.Classic,
        bool compress = false,
        string pageExtra = "",
        string extraResources = "")
    {
        var pages = builder.Reserve();
        var kids = new List<int>();
        foreach (var content in pageContents)
        {
            var stream = builder.AddStream(content, compress: compress);
            kids.Add(builder.Add(string.Create(CultureInfo.InvariantCulture,
                $"<< /Type /Page /Parent {pages} 0 R /MediaBox [0 0 612 792] /Resources << /Font {fontResources} {extraResources} >> /Contents {stream} 0 R {pageExtra} >>")));
        }

        builder.Set(pages, string.Create(CultureInfo.InvariantCulture, $"<< /Type /Pages /Kids [{string.Join(' ', kids.Select(k => $"{k} 0 R"))}] /Count {kids.Count} >>"));
        var catalog = builder.Add(string.Create(CultureInfo.InvariantCulture, $"<< /Type /Catalog /Pages {pages} 0 R >>"));
        return builder.Build(catalog, style);
    }

    public static PdfDocument Open(params string[] pageContents) => PdfDocument.Open(Create(pageContents));

    /// <summary>Finishes a one-page document on a builder that already holds the objects the resources refer to.</summary>
    public static byte[] SinglePage(TestPdfBuilder builder, string resources, string content, string pageExtra = "")
    {
        var stream = builder.AddStream(content);
        var pages = builder.Reserve();
        var page = builder.Add(string.Create(CultureInfo.InvariantCulture,
            $"<< /Type /Page /Parent {pages} 0 R /MediaBox [0 0 612 792] /Resources {resources} /Contents {stream} 0 R {pageExtra} >>"));
        builder.Set(pages, string.Create(CultureInfo.InvariantCulture, $"<< /Type /Pages /Kids [{page} 0 R] /Count 1 >>"));
        var catalog = builder.Add(string.Create(CultureInfo.InvariantCulture, $"<< /Type /Catalog /Pages {pages} 0 R >>"));
        return builder.Build(catalog);
    }

    /// <summary>A Type 0 font with Identity encoding (H or V), widths and a ToUnicode CMap, added to <paramref name="builder"/>.</summary>
    public static int AddCidFont(TestPdfBuilder builder, string toUnicodeBody, string encoding = "/Identity-H", string metrics = "/DW 600 /W [3 [250] 10 20 700]")
    {
        var toUnicode = builder.AddStream(
            "/CIDInit /ProcSet findresource begin\n12 dict begin\nbegincmap\n/CMapName /Test-UCS def\n/CMapType 2 def\n"
            + "1 begincodespacerange\n<0000> <FFFF>\nendcodespacerange\n" + toUnicodeBody
            + "\nendcmap\nCMapName currentdict /CMap defineresource pop\nend\nend\n");
        return builder.Add(string.Create(CultureInfo.InvariantCulture,
            $"<< /Type /Font /Subtype /Type0 /BaseFont /ABCDEF+TestCID /Encoding {encoding} /ToUnicode {toUnicode} 0 R /DescendantFonts [<< /Type /Font /Subtype /CIDFontType2 /BaseFont /ABCDEF+TestCID /CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> {metrics} /FontDescriptor << /Type /FontDescriptor /FontName /ABCDEF+TestCID /Flags 4 /Ascent 900 /Descent -100 >> >>] >>"));
    }

    /// <summary>Text shown at (x, y) with font F1 at the given size.</summary>
    public static string TextAt(double x, double y, string text, double size = 10) =>
        string.Create(CultureInfo.InvariantCulture, $"BT /F1 {size} Tf {x} {y} Td ({text}) Tj ET\n");
}
