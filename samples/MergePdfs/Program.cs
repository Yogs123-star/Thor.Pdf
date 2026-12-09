using Thor.Pdf.Document;
using Thor.Pdf.Drawing;

// Merges PDF files into one, page by page. Pages of another document are copied with what they use.
// Usage: dotnet run -- a.pdf b.pdf c.pdf   merges your files
//        dotnet run                        creates two small files, then merges them
string[] files = args.Length > 0 ? args : [CreateSample("first.pdf", 2), CreateSample("second.pdf", 3)];

using var merged = PdfDocument.Create();
foreach (var file in files)
{
    using var source = PdfDocument.Open(file);
    foreach (var page in source.Pages)
    {
        merged.AddPage(page);
    }

    // The pages are copied by AddPage, so the source can be closed before the merged file is saved.
}

merged.Save("merged.pdf");
Console.WriteLine($"Wrote merged.pdf: {merged.Pages.Count} pages from {files.Length} files.");

static string CreateSample(string path, int pageCount)
{
    using var document = PdfDocument.Create();
    for (int i = 0; i < pageCount; i++)
    {
        int page = document.AddBlankPage(595, 842);
        using var canvas = document.DrawOnPage(page);
        canvas.DrawText($"{path}, page {i + 1}", PdfStandardFont.Helvetica, 24, 72, 760);
    }

    document.Save(path);
    return path;
}
