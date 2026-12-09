using System.Globalization;
using System.Net;
using Thor.Pdf.Html;

// Builds an invoice as HTML from data, then converts it to PDF: no browser, no external process.
var lines = new (string Item, int Quantity, decimal UnitPrice)[]
{
    ("Annual licence", 3, 1250.00m),
    ("Support, priority", 1, 480.00m),
    ("Training day", 2, 900.00m),
};
var culture = CultureInfo.GetCultureInfo("en-US");
decimal total = lines.Sum(line => line.Quantity * line.UnitPrice);

var rows = string.Concat(lines.Select(line =>
    $"<tr><td>{WebUtility.HtmlEncode(line.Item)}</td><td class=\"n\">{line.Quantity}</td>" +
    $"<td class=\"n\">{line.UnitPrice.ToString("C", culture)}</td>" +
    $"<td class=\"n\">{(line.Quantity * line.UnitPrice).ToString("C", culture)}</td></tr>"));

var html = $$"""
    <style>
      @page { size: A4; margin: 2cm }
      body { font-family: sans-serif; font-size: 10pt; color: #222 }
      h1 { color: #1a4d8f; border-bottom: 2px solid #1a4d8f; padding-bottom: 4pt }
      table { border-collapse: collapse; width: 100%; margin-top: 12pt }
      th { background: #1a4d8f; color: white; text-align: left }
      td, th { border: 1px solid #bbb; padding: 4pt 8pt }
      .n { text-align: right }
      tfoot td { font-weight: bold; background: #eef3fa }
    </style>
    <h1>Invoice 2026-0042</h1>
    <p>Billed to: <b>Example Ltd</b>, 1 Main Street, Springfield</p>
    <table>
      <thead><tr><th>Item</th><th class="n">Qty</th><th class="n">Unit price</th><th class="n">Amount</th></tr></thead>
      <tbody>{{rows}}</tbody>
      <tfoot><tr><td colspan="3">Total due</td><td class="n">{{total.ToString("C", culture)}}</td></tr></tfoot>
    </table>
    """;

using var document = HtmlConverter.Convert(html);
document.Save("invoice.pdf");
Console.WriteLine($"Wrote invoice.pdf ({document.Pages.Count} page).");
