using Thor.Pdf.Document;
using Thor.Pdf.Drawing;
using Thor.Pdf.Geometry;

// Fills the fields of a form and flattens it, so the values become plain page content.
// Usage: dotnet run -- form.pdf          fills your own form (lists its fields first)
//        dotnet run                      creates a small form, then fills it
byte[] source = args.Length > 0 ? File.ReadAllBytes(args[0]) : CreateForm();

using var document = PdfDocument.Open(source);
foreach (var field in document.Form.Fields)
{
    Console.WriteLine($"{field.Kind,-10} {field.Name} = {field.Value}");
}

document.Form.Find("name")?.SetValue("Ada Lovelace");
document.Form.Find("email")?.SetValue("ada@example.com");
document.Form.Find("subscribe")?.SetChecked(true);
Console.WriteLine($"After filling: {string.Join(", ", document.Form.Fields.Select(field => $"{field.Name} = {field.Value}"))}");
document.Form.Flatten();

document.Save("filled.pdf");
Console.WriteLine("Wrote filled.pdf.");

static byte[] CreateForm()
{
    using var form = PdfDocument.Create();
    int page = form.AddBlankPage(595, 842);
    using (var canvas = form.DrawOnPage(page))
    {
        canvas.DrawText("Registration", PdfStandardFont.HelveticaBold, 18, 72, 770);
        canvas.DrawText("Name", PdfStandardFont.Helvetica, 11, 72, 724);
        canvas.DrawText("Email", PdfStandardFont.Helvetica, 11, 72, 694);
        canvas.DrawText("Subscribe to the newsletter", PdfStandardFont.Helvetica, 11, 96, 664);
    }

    form.Form.AddTextField(page, "name", new PdfRectangle(150, 718, 450, 736));
    form.Form.AddTextField(page, "email", new PdfRectangle(150, 688, 450, 706));
    form.Form.AddCheckBox(page, "subscribe", new PdfRectangle(72, 660, 86, 674));

    using var stream = new MemoryStream();
    form.Save(stream);
    return stream.ToArray();
}
