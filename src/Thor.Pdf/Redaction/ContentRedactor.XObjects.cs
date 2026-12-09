// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Thor.Pdf.Geometry;
using Thor.Pdf.Model;

namespace Thor.Pdf.Redaction;

/// <summary>Images and forms drawn by <c>Do</c> (ISO 32000-1, 8.8 and 8.10).</summary>
internal sealed partial class ContentRedactor
{
    private void DrawXObject(string name, ReadOnlyMemory<byte> original)
    {
        var entry = Resources.Get("XObject", name);
        var xObject = _context.Document.Resolve(entry) as PdfStream;
        switch ((_context.Document.Resolve(xObject?.Dictionary["Subtype"]) as PdfName)?.Value)
        {
            case "Image" when _context.Hits(RedactionContext.Bounds(_state.Ctm, 0, 0, 1, 1)):
                var (result, replacement) = ImageRedactor.Redact(_context, xObject!, _state.Ctm, Resources.Original);
                if (result == ImageRedaction.Unchanged)
                {
                    DrawUnchanged(name, original);
                }
                else
                {
                    DrawReplacement(name, replacement);
                }

                return;
            case "Form":
                DrawForm(name, entry as PdfReference, xObject!, original);
                return;
            default:
                DrawUnchanged(name, original);
                return;
        }
    }

    private void DrawForm(string name, PdfReference? reference, PdfStream form, ReadOnlyMemory<byte> original)
    {
        var document = _context.Document;
        var dictionary = form.Dictionary;
        var ctm = (Matrix.FromNumbers(Numbers(dictionary["Matrix"])) ?? Matrix.Identity).Multiply(_state.Ctm);
        if (Numbers(dictionary["BBox"]) is { Length: 4 } box && !_context.Hits(RedactionContext.Bounds(ctm, box[0], box[1], box[2], box[3])))
        {
            DrawUnchanged(name, original);
            return;
        }

        var number = reference?.Number ?? -1;
        if (_depth + 1 > _context.MaxFormDepth || (number > 0 && !_context.ActiveForms.Add(number)))
        {
            DrawReplacement(name, null); // Too deep, or drawing itself: what it holds under the areas cannot be found.
            return;
        }

        try
        {
            byte[] content;
            try
            {
                content = form.GetData();
            }
            catch (PdfException ex) when (ex is not PdfLimitExceededException)
            {
                DrawReplacement(name, null);
                return;
            }

            var resources = document.Resolve(dictionary["Resources"]) as PdfDictionary ?? Resources.Original;
            var redactor = new ContentRedactor(_context, resources, _state with { Ctm = ctm }, _depth + 1);
            var data = redactor.Run(content);
            if (!redactor.Changed)
            {
                DrawUnchanged(name, original);
                return;
            }

            var copy = new PdfStream();
            foreach (var (key, value) in dictionary)
            {
                if (key is not ("Length" or "Filter" or "DecodeParms" or "DL"))
                {
                    copy.Dictionary[key] = value;
                }
            }

            if (redactor.Resources.Result(redactor.Uses) is { } edited)
            {
                copy.Dictionary["Resources"] = edited;
            }

            copy.SetData(data, document.CompressionLevel);
            DrawReplacement(name, document.AddObject(copy));
        }
        finally
        {
            _context.ActiveForms.Remove(number);
        }
    }

    private void DrawUnchanged(string name, ReadOnlyMemory<byte> original)
    {
        Use("XObject", name);
        Copy(original);
    }

    /// <summary>Draws <paramref name="replacement"/> where <paramref name="name"/> was; nothing when it is null.</summary>
    private void DrawReplacement(string name, PdfReference? replacement)
    {
        MarkRemoved();
        if (Resources.Replace("XObject", name, replacement) is { } added)
        {
            Use("XObject", added);
            Write("/" + added + " Do");
        }
    }

    private double[]? Numbers(PdfObject? value) =>
        _context.Document.Resolve(value) is PdfArray array && array.All(item => _context.Document.Resolve(item) is PdfNumber)
            ? [.. array.Select(item => ((PdfNumber)_context.Document.Resolve(item)).Value)]
            : null;
}
