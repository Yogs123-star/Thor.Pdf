// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using System.Text;
using BenchmarkDotNet.Attributes;
using Thor.Pdf.Document;
using Thor.Pdf.Html;

namespace Thor.Pdf.Benchmarks;

/// <summary>
/// HTML to PDF conversion of typical pages, each converted and saved to a reused memory stream: a one-page invoice, a
/// long table, a report, web fonts, SVG drawings, images, system fonts and PDF/A.
/// </summary>
[MemoryDiagnoser]
public class HtmlBenchmarks
{
    private const string Style = "<style>body{font-family:Helvetica;font-size:10pt} th,td{border:1px solid #999;padding:2pt 4pt}" +
        " table{border-collapse:collapse;width:100%} thead th{background:#dde}</style>";

    private readonly MemoryStream _output = new();
    private readonly Dictionary<string, string> _pages = [];

    [GlobalSetup]
    public void Setup()
    {
        _pages["invoice"] = Invoice();
        _pages["table"] = Table(2000);
        _pages["report"] = Report(40);
        _pages["webfonts"] = WebFonts();
        _pages["svg"] = Svg(200);
        _pages["images"] = Images(100);
        Console.WriteLine("// Saved sizes: " + string.Join(", ", _pages.Keys.Select(key => $"{key} {Convert(key)} bytes")));
    }

    [Benchmark(Description = "Invoice, 1 page")]
    public long Invoice1() => Convert("invoice");

    [Benchmark(Description = "Table, 2000 rows with repeated header (46 pages)")]
    public long Table2000() => Convert("table");

    [Benchmark(Description = "Report, 40 sections with headings, lists, tables")]
    public long Report40() => Convert("report");

    [Benchmark(Description = "Web fonts: @font-face TTF, OTF (CFF), WOFF2")]
    public long WebFontsPage() => Convert("webfonts");

    [Benchmark(Description = "SVG: 200 inline charts (~4600 shapes)")]
    public long SvgPage() => Convert("svg");

    [Benchmark(Description = "Images: 100 PNG data URLs")]
    public long ImagesPage() => Convert("images");

    [Benchmark(Description = "Invoice with the system fonts")]
    public long InvoiceSystemFonts() =>
        Convert("invoice", new HtmlConversionOptions { FontDirectories = HtmlConversionOptions.SystemFontDirectories });

    [Benchmark(Description = "Invoice in PDF/A-2b with the system fonts")]
    public long InvoicePdfA() => Convert("invoice", new HtmlConversionOptions
    {
        FontDirectories = HtmlConversionOptions.SystemFontDirectories, Conformance = PdfConformance.PdfA2b,
    });

    private long Convert(string page, HtmlConversionOptions? options = null)
    {
        using var document = HtmlConverter.Convert(_pages[page], options);
        _output.SetLength(0);
        document.Save(_output);
        return _output.Length;
    }

    private static string Invoice()
    {
        var html = new StringBuilder($"<html><head><title>Facture</title>{Style}</head><body><h1>Facture FA-2026-0042</h1>");
        html.Append("<p>Client : Société Exemple, 12 rue des Tests, 75000 Paris</p><table><thead><tr><th>Article</th><th>Qté</th><th>Prix</th></tr></thead><tbody>");
        for (var i = 1; i <= 15; i++)
        {
            html.Append(CultureInfo.InvariantCulture, $"<tr><td>Prestation n° {i}</td><td>{i % 4 + 1}</td><td>{i * 12.5:0.00} €</td></tr>");
        }

        return html.Append("</tbody></table><p><b>Total TTC : 1 500,00 €</b></p><p>Payable à 30 jours.</p></body></html>").ToString();
    }

    private static string Table(int rows)
    {
        var html = new StringBuilder($"<html><head>{Style}</head><body><h2>Grand tableau</h2><table><thead><tr><th>N°</th><th>Désignation</th><th>Montant</th></tr></thead><tbody>");
        for (var i = 0; i < rows; i++)
        {
            html.Append(CultureInfo.InvariantCulture, $"<tr><td>{i}</td><td>Article de démonstration {i}</td><td>{i * 3.7:0.00}</td></tr>");
        }

        return html.Append("</tbody></table></body></html>").ToString();
    }

    private static string Report(int sections)
    {
        const string Paragraph = "Ce rapport mesure la conversion : des paragraphes coupés en lignes, du gras, de l'italique, des listes et des tableaux, comme dans un document courant. ";
        var html = new StringBuilder($"<html><head>{Style}</head><body>");
        for (var s = 0; s < sections; s++)
        {
            html.Append(CultureInfo.InvariantCulture, $"<h2>Section {s}</h2><p>{Paragraph}{Paragraph}<b>Gras</b> et <i>italique</i>.</p>");
            html.Append("<ul><li>Premier point</li><li>Deuxième point</li></ul><table><tr><th>Nom</th><th>Valeur</th></tr>");
            for (var r = 0; r < 5; r++)
            {
                html.Append(CultureInfo.InvariantCulture, $"<tr><td>Ligne {r}</td><td>{r * s}</td></tr>");
            }

            html.Append("</table>");
        }

        return html.Append("</body></html>").ToString();
    }

    private static string WebFonts()
    {
        string Face(string family, string file, string format) =>
            $"@font-face{{font-family:{family};src:url(data:{format};base64,{System.Convert.ToBase64String(Corpus.Fixture(Path.Combine("Fonts", file)))})}}";
        var html = new StringBuilder("<html><head><style>")
            .Append(Face("Glyf", "test-glyf.ttf", "font/ttf")).Append(Face("Cff", "test-cff.otf", "font/otf")).Append(Face("Woff", "test-glyf.woff2", "font/woff2"))
            .Append("</style></head><body>");
        foreach (var family in new[] { "Glyf", "Cff", "Woff" })
        {
            for (var p = 0; p < 30; p++)
            {
                html.Append(CultureInfo.InvariantCulture, $"<p style=\"font-family:{family}\">The quick brown fox jumps over the lazy dog, paragraph {p}, with <b>bold</b> imitated.</p>");
            }
        }

        return html.Append("</body></html>").ToString();
    }

    private static string Svg(int charts)
    {
        var html = new StringBuilder("<html><body>");
        for (var c = 0; c < charts; c++)
        {
            html.Append("<p>Graphique ").Append(c).Append(" : <svg width=\"300\" height=\"120\" viewBox=\"0 0 300 120\"><g fill=\"#4a7fc1\">");
            for (var b = 0; b < 20; b++)
            {
                html.Append(CultureInfo.InvariantCulture, $"<rect x=\"{b * 15}\" y=\"{120 - ((b * 37 + c) % 100)}\" width=\"12\" height=\"{(b * 37 + c) % 100}\"/>");
            }

            html.Append("</g><path d=\"M0 60 C50 0 100 120 150 60 S250 0 300 60\" fill=\"none\" stroke=\"#e67e22\" stroke-width=\"3\"/>")
                .Append("<circle cx=\"280\" cy=\"20\" r=\"10\" fill=\"#2a2\" opacity=\".7\"/><polyline points=\"0,110 100,90 200,100 300,70\" fill=\"none\" stroke=\"#333\" stroke-dasharray=\"4 2\"/></svg></p>");
        }

        return html.Append("</body></html>").ToString();
    }

    private static string Images(int count)
    {
        var png = System.Convert.ToBase64String(Corpus.Fixture(Path.Combine("Images", "pil-rgb8.png")));
        var html = new StringBuilder("<html><body>");
        for (var i = 0; i < count; i++)
        {
            html.Append(CultureInfo.InvariantCulture, $"<p>Image {i} <img src=\"data:image/png;base64,{png}\" width=\"120\"></p>");
        }

        return html.Append("</body></html>").ToString();
    }
}
