# Samples

Four small programs, each one file. Run them from this folder; each writes its PDF next to it.

| Sample | What it does | Run |
| --- | --- | --- |
| [HtmlInvoice](HtmlInvoice/Program.cs) | Builds an invoice as HTML from data and converts it to PDF | `dotnet run --project HtmlInvoice` |
| [FillForm](FillForm/Program.cs) | Lists the fields of a form, fills them and flattens the form | `dotnet run --project FillForm -- form.pdf` |
| [MergePdfs](MergePdfs/Program.cs) | Merges PDF files into one | `dotnet run --project MergePdfs -- a.pdf b.pdf` |
| [ExtractText](ExtractText/Program.cs) | Extracts the text of each page and finds a phrase with its position | `dotnet run --project ExtractText -- file.pdf "total due"` |

Without arguments, each sample creates the input it needs, so all four run as they are. CI builds and runs them on
every change.

The samples reference the library's project. To copy one into your own project, reference the package instead:

```
dotnet add package Thor.Pdf --prerelease
```
