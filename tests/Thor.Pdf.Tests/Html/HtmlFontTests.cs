// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Thor.Pdf.Document;
using Thor.Pdf.Html;

namespace Thor.Pdf.Tests.Html;

/// <summary>Fonts of HTML conversion found in font directories, by family or <c>local()</c>, WOFF files, and PDF/A-2b output.</summary>
public sealed class HtmlFontTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("thorpdf-fonts-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static string Fixture(string folder, string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", folder, name);

    private string Fonts => Path.Combine(_directory, "fonts");

    private void CopyFont(string fixture, string name)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(Fonts, name))!);
        File.Copy(Fixture("Fonts", fixture), Path.Combine(Fonts, name), overwrite: true);
    }

    private static PdfDocument Reread(PdfDocument document, string? name = null)
    {
        using (document)
        {
            using var output = new MemoryStream();
            document.Save(output);
            if (name is not null && Environment.GetEnvironmentVariable("THORPDF_PDFA_DIR") is { Length: > 0 } folder)
            {
                File.WriteAllBytes(Path.Combine(folder, name + ".pdf"), output.ToArray());
            }

            return PdfDocument.Open(output.ToArray());
        }
    }

    private static string[] FontNames(PdfDocument document) =>
        [.. document.Pages[0].GetText().Glyphs.Where(glyph => !glyph.IsWhitespace).Select(glyph => glyph.FontName.Split('+')[^1])];

    [Fact]
    public void AFamily_IsFoundInTheFontDirectories_InSubdirectories_ByEitherName()
    {
        CopyFont("test-glyf.ttf", "a.ttf");
        CopyFont("test-cff.otf", Path.Combine("sub", "b.otf"));
        File.WriteAllText(Path.Combine(Fonts, "broken.ttf"), "not a font");
        var html = "<p style='font-family: Missing, thortestglyf'>a</p><p style='font-family: \"ThorTestCff\"'>b</p><p>c</p>";

        using var document = Reread(HtmlConverter.Convert(html, new HtmlConversionOptions { FontDirectories = [Fonts] }));

        Assert.Equal(["ThorTestGlyf-Regular", "ThorTestCff-Regular", "Times-Roman"], FontNames(document));
    }

    [Fact]
    public void WithoutFontDirectories_AFamilyIsNotLookedFor()
    {
        CopyFont("test-glyf.ttf", "a.ttf");

        using var document = Reread(HtmlConverter.Convert("<p style='font-family: ThorTestGlyf'>a</p>"));

        Assert.Equal(["Times-Roman"], FontNames(document));
    }

    [Fact]
    public void LocalSources_AreFoundByFullOrPostScriptName()
    {
        CopyFont("test-cff.otf", "b.otf");
        var html = "<style>@font-face { font-family: F; src: local('Nothing'), local(ThorTestCff-Regular), url(none.ttf) }</style><p style='font-family: F'>b</p>";

        using var document = Reread(HtmlConverter.Convert(html, new HtmlConversionOptions { FontDirectories = [Fonts] }));
        using var without = Reread(HtmlConverter.Convert(html));

        Assert.Equal(["ThorTestCff-Regular"], FontNames(document));
        Assert.Equal(["Times-Roman"], FontNames(without));
    }

    [Fact]
    public void WoffFiles_AreRead()
    {
        Directory.CreateDirectory(Fonts);
        File.WriteAllBytes(Path.Combine(Fonts, "f.woff"), Woff(File.ReadAllBytes(Fixture("Fonts", "test-glyf.ttf"))));
        File.WriteAllBytes(Path.Combine(Fonts, "cut.woff"), Woff(File.ReadAllBytes(Fixture("Fonts", "test-cff.otf")))[..60]);
        var html = "<style>@font-face { font-family: F; src: url(fonts/cut.woff) format('woff'), url(fonts/f.woff) format('woff') }</style><p style='font-family: F'>Hello</p>";

        using var document = Reread(HtmlConverter.Convert(html, new HtmlConversionOptions { BaseDirectory = _directory }));

        Assert.All(FontNames(document), name => Assert.Equal("ThorTestGlyf-Regular", name));
        Assert.Equal("Hello", document.ExtractText().Trim());
    }

    [Fact]
    public void WithoutFontDirectories_AFaceWithOnlyLocalSources_DoesNotHideTheOthers()
    {
        CopyFont("test-glyf.ttf", "f.ttf");
        var html = "<style>@font-face { font-family: F; font-weight: bold; src: local('F Bold') } @font-face { font-family: F; src: url(fonts/f.ttf) }</style>" +
            "<p style='font-family: F'><b>x</b></p>";

        using var document = Reread(HtmlConverter.Convert(html, new HtmlConversionOptions { BaseDirectory = _directory }));

        Assert.Equal(["ThorTestGlyf-Regular"], FontNames(document));
    }

    [Fact]
    public void BrokenWoffFiles_AreNotUnpacked()
    {
        var woff = Woff(File.ReadAllBytes(Fixture("Fonts", "test-glyf.ttf")));
        Assert.NotNull(WoffFont.Unpack(woff, 1 << 20));
        Assert.Null(WoffFont.Unpack(woff, 100)); // Larger than allowed.

        var empty = (byte[])woff.Clone();
        BinaryPrimitives.WriteUInt16BigEndian(empty.AsSpan(12), 0);
        Assert.Null(WoffFont.Unpack(empty, 1 << 20));

        var inHeader = (byte[])woff.Clone();
        BinaryPrimitives.WriteInt32BigEndian(inHeader.AsSpan(44 + 4), 10); // A table offset inside the header.
        Assert.Null(WoffFont.Unpack(inHeader, 1 << 20));

        var compressedAt = Enumerable.Range(0, BinaryPrimitives.ReadUInt16BigEndian(woff.AsSpan(12))).Select(i => 44 + (20 * i))
            .First(entry => BinaryPrimitives.ReadInt32BigEndian(woff.AsSpan(entry + 8)) < BinaryPrimitives.ReadInt32BigEndian(woff.AsSpan(entry + 12)));
        var badZlib = (byte[])woff.Clone();
        badZlib.AsSpan(BinaryPrimitives.ReadInt32BigEndian(woff.AsSpan(compressedAt + 4)), 4).Fill(0xFF);
        Assert.Null(WoffFont.Unpack(badZlib, 1 << 20));
    }

    [Fact]
    public void PdfA2b_EmbedsEveryFont_DrawsUnknownCharactersInIt_AndShowsTheAltOfCmykImages()
    {
        CopyFont("test-glyf.ttf", "a.ttf");
        File.Copy(Fixture("Images", "pil-cmyk.jpg"), Path.Combine(_directory, "cmyk.jpg"));
        File.Copy(Fixture("Images", "pil-rgba8.png"), Path.Combine(_directory, "rgba.png"));
        var html = "<title>Report</title><style>body { font-family: ThorTestGlyf, sans-serif }</style>" +
            "<h1>Hello</h1><p><a href='https://example.com/'>link</a> ア <img src=cmyk.jpg alt=CMYK> <img src=rgba.png alt=RGBA></p>";
        var options = new HtmlConversionOptions { BaseDirectory = _directory, FontDirectories = [Fonts], Conformance = PdfConformance.PdfA2b };

        using var document = Reread(HtmlConverter.Convert(html, options), "html-pdfa");

        Assert.All(FontNames(document), name => Assert.Equal("ThorTestGlyf-Regular", name));
        Assert.Equal("Hello\nlink ? CMYK", document.ExtractText().Trim().Replace("\r", string.Empty, StringComparison.Ordinal));
        var xmp = Encoding.UTF8.GetString(document.GetXmpMetadata()!);
        Assert.Contains("<pdfaid:part>2</pdfaid:part>", xmp, StringComparison.Ordinal);
        Assert.Contains("Report", xmp, StringComparison.Ordinal);
        Assert.NotNull(document.Catalog["OutputIntents"]);
    }

    [Fact]
    public void PdfA2b_WithoutAnEmbeddableFontForTheText_Fails()
    {
        var options = new HtmlConversionOptions { Conformance = PdfConformance.PdfA2b };

        var error = Assert.Throws<InvalidOperationException>(() => HtmlConverter.Convert("<p>text</p>", options).Dispose());

        Assert.Contains("FontDirectories", error.Message, StringComparison.Ordinal);
        HtmlConverter.Convert("<div style='height: 10px; background: red'></div>", options).Dispose();
    }

    [Fact]
    public void SystemFontDirectories_AreThoseThatExist()
    {
        Assert.All(HtmlConversionOptions.SystemFontDirectories, directory => Assert.True(Directory.Exists(directory)));
        if (OperatingSystem.IsWindows())
        {
            Assert.Contains(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), HtmlConversionOptions.SystemFontDirectories);
        }
    }

    [Fact]
    public void WithSystemFonts_TheStandardFontsAreReplaced_WhenTheSystemHasArialTimesAndCourier()
    {
        var fonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        if (!OperatingSystem.IsWindows() || !new[] { "arial.ttf", "arialbd.ttf", "times.ttf", "cour.ttf" }.All(name => File.Exists(Path.Combine(fonts, name))))
        {
            return;
        }

        var html = "<p style='font-family: sans-serif'>a<b>b</b></p><p>c</p><p style='font-family: monospace'>d</p><p style='font-family: Verdana, Helvetica'>e</p>";
        var options = new HtmlConversionOptions { FontDirectories = HtmlConversionOptions.SystemFontDirectories, Conformance = PdfConformance.PdfA2b };

        using var document = Reread(HtmlConverter.Convert(html, options), "html-pdfa-system");

        Assert.Equal(["ArialMT", "Arial-BoldMT", "TimesNewRomanPSMT", "CourierNewPSMT", "Verdana"], FontNames(document));
    }

    /// <summary>A WOFF 1.0 file of the font <paramref name="sfnt"/>, its tables compressed.</summary>
    [Fact]
    public void AQuestionMark_StandingForAMissingCharacter_IsDrawnInTheTextsFont()
    {
        CopyFont("test-glyf.ttf", "a.ttf");

        using var document = Reread(HtmlConverter.Convert("<p style='font-family: ThorTestGlyf'>a☺b</p>", new HtmlConversionOptions { FontDirectories = [Fonts] }));

        Assert.Equal("a?b", document.ExtractText().Trim());
        Assert.All(FontNames(document), name => Assert.Equal("ThorTestGlyf-Regular", name));
    }

    private static byte[] Woff(byte[] sfnt)
    {
        var count = BinaryPrimitives.ReadUInt16BigEndian(sfnt.AsSpan(4));
        var tables = new List<(uint Tag, uint Checksum, byte[] Data, int Length)>();
        for (var i = 0; i < count; i++)
        {
            var entry = sfnt.AsSpan(12 + (16 * i));
            var (offset, length) = (BinaryPrimitives.ReadInt32BigEndian(entry[8..]), BinaryPrimitives.ReadInt32BigEndian(entry[12..]));
            using var compressed = new MemoryStream();
            using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
            {
                zlib.Write(sfnt, offset, length);
            }

            var data = compressed.Length < length ? compressed.ToArray() : sfnt[offset..(offset + length)];
            tables.Add((BinaryPrimitives.ReadUInt32BigEndian(entry), BinaryPrimitives.ReadUInt32BigEndian(entry[4..]), data, length));
        }

        var output = new MemoryStream();
        var header = new byte[44 + (20 * count)];
        "wOFF"u8.CopyTo(header);
        sfnt.AsSpan(0, 4).CopyTo(header.AsSpan(4));
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(12), count);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(16), sfnt.Length);
        output.Write(header);
        for (var i = 0; i < count; i++)
        {
            var (tag, checksum, data, length) = tables[i];
            var entry = header.AsSpan(44 + (20 * i));
            BinaryPrimitives.WriteUInt32BigEndian(entry, tag);
            BinaryPrimitives.WriteInt32BigEndian(entry[4..], (int)output.Length);
            BinaryPrimitives.WriteInt32BigEndian(entry[8..], data.Length);
            BinaryPrimitives.WriteInt32BigEndian(entry[12..], length);
            BinaryPrimitives.WriteUInt32BigEndian(entry[16..], checksum);
            output.Write(data);
            output.Write(new byte[(4 - (data.Length % 4)) % 4]);
        }

        var bytes = output.ToArray();
        header.CopyTo(bytes, 0);
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(8), bytes.Length);
        return bytes;
    }
}
