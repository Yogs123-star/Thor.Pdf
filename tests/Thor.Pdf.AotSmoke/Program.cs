using Thor.Pdf.Document;
using Thor.Pdf.Drawing;
using Thor.Pdf.Html;

// Writes, draws, reads back and converts HTML, so the AOT-compiled program goes through the main code paths.
using var document = PdfDocument.Create();
document.AddBlankPage(595, 842);
using (var canvas = document.DrawOnPage(0))
{
    canvas.SetFillColor(PdfColor.Rgb(0.2, 0.4, 0.6)).Rectangle(50, 50, 100, 40).Fill();
    canvas.DrawText("Native AOT round trip", PdfStandardFont.Helvetica, 12, 72, 700);
}

using var written = new MemoryStream();
document.Save(written);
using var reread = PdfDocument.Open(written.ToArray());
var drawnText = reread.ExtractText();
var hits = reread.Search("round trip").Count();

using var converted = HtmlConverter.Convert("<h1>Bonjour</h1><p>Converted by <b>Thor.Pdf</b>.</p>");
using var html = new MemoryStream();
converted.Save(html);
using var htmlReread = PdfDocument.Open(html.ToArray());
var htmlText = htmlReread.ExtractText();

var ok = drawnText.Contains("Native AOT round trip", StringComparison.Ordinal) && hits == 1
    && htmlText.Contains("Bonjour", StringComparison.Ordinal) && htmlText.Contains("Thor.Pdf", StringComparison.Ordinal);
Console.WriteLine(ok ? "AOT smoke test passed." : $"AOT smoke test failed: '{drawnText}', {hits} hit(s), '{htmlText}'.");
return ok ? 0 : 1;
