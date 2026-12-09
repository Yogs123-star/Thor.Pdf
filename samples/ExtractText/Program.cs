using Thor.Pdf.Document;
using Thor.Pdf.Html;

// Extracts the text of each page in reading order, then searches a phrase and prints where it is.
// Usage: dotnet run -- file.pdf "phrase"   reads your file
//        dotnet run                        converts a small HTML page first, then reads it
string path = args.Length > 0 ? args[0] : CreateSample();
string phrase = args.Length > 1 ? args[1] : "total due";

using var document = PdfDocument.Open(path);
for (int i = 0; i < document.Pages.Count; i++)
{
    Console.WriteLine($"--- Page {i + 1} ---");
    Console.WriteLine(document.Pages[i].ExtractText());
}

foreach (var hit in document.Search(phrase))
{
    // PDF user space: points, origin at the bottom-left of the page.
    var area = hit.Rectangles[0];
    Console.WriteLine($"\"{phrase}\" on page {hit.PageNumber} at {area.Left:F1},{area.Bottom:F1}: {hit.Context}");
}

static string CreateSample()
{
    using var document = HtmlConverter.Convert("""
        <h1>Quarterly report</h1>
        <p>Revenue grew by 12 % over the quarter.</p>
        <p>Total due before the end of the month: 4,230.00 €.</p>
        """);
    document.Save("sample.pdf");
    return "sample.pdf";
}
