// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

// Makes untyped-appearance.pdf: one page, one text field "name" holding "Hello", whose appearance stream has neither
// /Type nor /Subtype, as some real-world filled forms have. Run from this folder: dotnet run untyped-appearance.cs
#:project ../../../../src/Thor.Pdf/Thor.Pdf.csproj
#:property PublishAot=false

using Thor.Pdf.Document;
using Thor.Pdf.Geometry;
using Thor.Pdf.Model;

using var document = PdfDocument.Create();
document.AddBlankPage(595, 842);
var field = document.Form.AddTextField(0, "name", new PdfRectangle(50, 700, 250, 720), "Hello");
var widget = (PdfDictionary)document.Resolve(field.Widgets[0]);
var appearance = (PdfStream)document.Resolve(((PdfDictionary)document.Resolve(widget["AP"]))["N"]);
appearance.Dictionary.Remove("Type");
appearance.Dictionary.Remove("Subtype");
document.Save(Path.Combine("..", "untyped-appearance.pdf"));
