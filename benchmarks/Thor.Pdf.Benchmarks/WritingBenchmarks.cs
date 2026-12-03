// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using System.IO.Compression;
using System.Text;
using BenchmarkDotNet.Attributes;
using Thor.Pdf.Document;
using Thor.Pdf.Drawing;
using Thor.Pdf.Html;

namespace Thor.Pdf.Benchmarks;

/// <summary>
/// The writing side: drawing pages and saving them, converting HTML, and saving a document that was read. Each
/// benchmark builds the document and saves it to a reused memory stream, so the time covers drawing and writing.
/// </summary>
[MemoryDiagnoser]
public class WritingBenchmarks
{
    private const int Pages = 20;

    private static readonly string Paragraph = string.Join(' ', Enumerable.Repeat(
        "Thor.Pdf draws text, paths and images, breaks paragraphs into lines and writes the objects with their cross-reference table.", 4));

    private readonly MemoryStream _output = new();
    private PdfEmbeddedFont _font = null!;
    private PdfImage _image = null!;
    private byte[] _read = [];
    private string _html = "";

    [GlobalSetup]
    public void Setup()
    {
        _font = PdfEmbeddedFont.FromBytes(Corpus.Fixture(Path.Combine("Fonts", "test-glyf.ttf")));
        _image = PdfImage.FromBytes(Corpus.Fixture(Path.Combine("Images", "pil-rgb8.png")));
        _read = Corpus.Load(Corpus.Helvetica);
        var html = new StringBuilder("<html><body>");
        for (var section = 0; section < 40; section++)
        {
            html.Append(CultureInfo.InvariantCulture, $"<h2>Section {section}</h2><p>{Paragraph} <b>Bold</b> and <i>italic</i>.</p>");
            html.Append("<table border=\"1\"><tr><th>Name</th><th>Value</th></tr>");
            for (var row = 0; row < 5; row++)
            {
                html.Append(CultureInfo.InvariantCulture, $"<tr><td>Row {row}</td><td>{row * section}</td></tr>");
            }

            html.Append("</table><ul><li>One</li><li>Two</li></ul>");
        }

        _html = html.Append("</body></html>").ToString();
        Console.WriteLine($"// Saved sizes: {DrawStandard()} bytes, {DrawStandardTwoDecimals()} with 2 decimals, {DrawStandardFastest()} Fastest, {DrawStandardSmallest()} SmallestSize.");
    }

    [Benchmark(Description = "Draw paths and standard-font text on 20 pages, save")]
    public long DrawStandard() => Draw(PdfStandardFont.Helvetica, image: false);

    [Benchmark(Description = "Same, numbers drawn with 2 decimals")]
    public long DrawStandardTwoDecimals() => Draw(PdfStandardFont.Helvetica, image: false, decimals: 2);

    [Benchmark(Description = "Same, Fastest compression")]
    public long DrawStandardFastest() => Draw(PdfStandardFont.Helvetica, image: false, level: CompressionLevel.Fastest);

    [Benchmark(Description = "Same, SmallestSize compression")]
    public long DrawStandardSmallest() => Draw(PdfStandardFont.Helvetica, image: false, level: CompressionLevel.SmallestSize);

    [Benchmark(Description = "Draw embedded-font paragraphs and an image on 20 pages, save")]
    public long DrawEmbedded() => Draw(_font, image: true);

    [Benchmark(Description = "Convert a 40-section HTML page with tables, save")]
    public long ConvertHtml()
    {
        using var document = HtmlConverter.Convert(_html);
        return Save(document);
    }

    [Benchmark(Description = "Open the 200-page Helvetica document, save it again")]
    public long Rewrite()
    {
        using var document = PdfDocument.Open(_read);
        return Save(document);
    }

    private long Draw(PdfDrawingFont font, bool image, int? decimals = null, CompressionLevel level = CompressionLevel.Optimal)
    {
        using var document = PdfDocument.Create();
        document.DrawingDecimals = decimals;
        document.CompressionLevel = level;
        for (var page = 0; page < Pages; page++)
        {
            document.AddBlankPage(595, 842);
            using var canvas = document.DrawOnPage(page);
            for (var i = 0; i < 200; i++)
            {
                canvas.SetFillColor(PdfColor.Rgb(i / 200.0, 0.5, 1 - (i / 200.0)))
                    .Rectangle(20 + (i % 20 * 27), 20 + (i / 20 * 15), 25, 12)
                    .Fill();
            }

            canvas.SetStrokeColor(PdfColor.Gray(0.2)).SetLineWidth(0.5).MoveTo(20, 200).LineTo(575, 200).Stroke();
            for (var line = 0; line < 30; line++)
            {
                canvas.DrawText(string.Create(CultureInfo.InvariantCulture, $"Line {line} of page {page}: the quick brown fox"), font, 10, 40, 800 - (line * 12));
            }

            canvas.DrawParagraph(Paragraph, font, 10, 40, 420, 500);
            if (image)
            {
                canvas.DrawImage(_image, 400, 40, 100, 100);
            }
        }

        return Save(document);
    }

    private long Save(PdfDocument document)
    {
        _output.SetLength(0);
        document.Save(_output);
        return _output.Length;
    }
}
