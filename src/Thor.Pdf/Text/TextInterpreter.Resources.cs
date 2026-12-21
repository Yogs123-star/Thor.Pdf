// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using Thor.Pdf.Fonts;
using Thor.Pdf.Geometry;
using Thor.Pdf.Objects;

namespace Thor.Pdf.Text;

/// <summary>Fonts, form XObjects and marked content: the operators that reach into page resources.</summary>
internal sealed partial class TextInterpreter
{
    private void SetFont(PdfName? name, double size, PdfDictionary resources)
    {
        var fontObject = resources.GetDictionary("Font", _reader)?.Get(name?.Value ?? string.Empty);
        var font = LoadFont(name?.Value, fontObject);

        // Writers that draw word by word select the same font before every word: keep the state rather than copy it.
        // The sizes are compared bit by bit, so that 0 and -0, which place glyphs differently, stay apart.
        if (!ReferenceEquals(font, _state.Font) || BitConverter.DoubleToInt64Bits(size) != BitConverter.DoubleToInt64Bits(_state.FontSize))
        {
            _state = _state with { FontSize = size, Font = font };
        }
    }

    private PdfFont LoadFont(string? name, PdfObject? fontObject)
    {
        if (fontObject is null)
        {
            AddWarning(string.Create(CultureInfo.InvariantCulture, $"Font resource '{name}' was not found; a fallback font was used."));
            return SimpleFont.Fallback;
        }

        try
        {
            return _fonts.Get(fontObject);
        }
        catch (PdfException ex) when (ex is not PdfLimitExceededException)
        {
            AddWarning(string.Create(CultureInfo.InvariantCulture, $"Font '{name}' could not be read ({ex.Message}); a fallback font was used."));
            return SimpleFont.Fallback;
        }
    }

    private void ApplyExtGState(string name, PdfDictionary resources)
    {
        var extGState = resources.GetDictionary("ExtGState", _reader)?.GetDictionary(name, _reader);
        if (extGState?.GetArray("Font", _reader) is { Count: 2 } font && _reader.Resolve(font[1]) is PdfNumber size)
        {
            _state = _state with { Font = LoadFont(name, font[0]), FontSize = size.Value };
        }
    }

    private void DrawXObject(string name, PdfDictionary resources, int depth)
    {
        var entry = resources.GetDictionary("XObject", _reader)?.Get(name);
        if (_reader.Resolve(entry) is not PdfStream form)
        {
            return;
        }

        if (form.Dictionary.GetName("Subtype", _reader) == "Image")
        {
            // shortcut: inline images (BI ... EI) are not listed; add them if a caller needs them.
            Images.Add(new PlacedImage(form, (entry as PdfReference)?.Id.Number ?? -1, name, _state.Ctm));
            return;
        }

        // An untyped stream with a box is a form whose /Subtype was left out, as in some flattened appearances.
        if (form.Dictionary.GetName("Subtype", _reader) is var subtype && subtype != "Form"
            && (subtype is not null || !form.Dictionary.ContainsKey("BBox")))
        {
            return;
        }

        DrawForm(form, (entry as PdfReference)?.Id.Number ?? -1, "Form XObject", name, resources, depth);
    }

    /// <summary>
    /// Runs a form in the current state, its matrix first. <paramref name="kind"/> and <paramref name="name"/> name it in
    /// warnings; <paramref name="resources"/> serve when the form has none.
    /// </summary>
    private void DrawForm(PdfStream form, int number, string kind, string name, PdfDictionary resources, int depth)
    {
        if (depth >= _maxFormDepth || !_activeForms.Add(number))
        {
            AddWarning(string.Create(CultureInfo.InvariantCulture, $"{kind} '{name}' was skipped: nesting is too deep or recursive."));
            return;
        }

        var saved = (_state, _textMatrix, _lineMatrix, Stack: _stack.Count, Marked: _marked.Count, _skippedSaves);
        try
        {
            var matrix = Matrix.FromNumbers(form.Dictionary.GetArray("Matrix", _reader).ToNumbers(_reader)) ?? Matrix.Identity;
            _state = _state with { Ctm = matrix.Multiply(_state.Ctm) };
            var formResources = form.Dictionary.GetDictionary("Resources", _reader) ?? resources;
            Execute(DecodeForm(form, number), formResources, depth + 1);
        }
        catch (PdfException ex) when (ex is not PdfLimitExceededException)
        {
            AddWarning(string.Create(CultureInfo.InvariantCulture, $"{kind} '{name}' could not be read: {ex.Message}"));
        }
        finally
        {
            _activeForms.Remove(number);
            Unwind(_stack, saved.Stack);
            Unwind(_marked, saved.Marked);
            (_state, _textMatrix, _lineMatrix, _skippedSaves) = (saved._state, saved._textMatrix, saved._lineMatrix, saved._skippedSaves);
        }
    }

    /// <summary>Decodes a form once per page, and counts each decode against the page budget.</summary>
    private byte[] DecodeForm(PdfStream form, int number)
    {
        if (number >= 0 && _formContent.TryGetValue(number, out var cached))
        {
            return cached;
        }

        var content = _reader.DecodeStream(form);
        _budget.CountContentBytes(content.Length);
        if (number >= 0)
        {
            _formContent[number] = content;
        }

        return content;
    }

    private static void Unwind<T>(Stack<T> stack, int count)
    {
        while (stack.Count > count)
        {
            stack.Pop();
        }
    }

    private string? ReadActualText(PdfObject? properties, PdfDictionary resources)
    {
        var dictionary = properties switch
        {
            PdfDictionary inline => inline,
            PdfName named => resources.GetDictionary("Properties", _reader)?.GetDictionary(named.Value, _reader),
            _ => null,
        };
        return _reader.Resolve(dictionary?.Get("ActualText")) is PdfString actual ? actual.ToTextString() : null;
    }

    private void EndMarkedContent()
    {
        if (_marked.Count == 0)
        {
            return;
        }

        var marked = _marked.Pop();
        if (marked.ActualText is null || marked.FirstGlyph >= _glyphs.Count)
        {
            return;
        }

        var merged = EmittedGlyph.Merge(_glyphs[marked.FirstGlyph], _glyphs[_glyphs.Count - 1], marked.ActualText);
        _glyphs.Truncate(marked.FirstGlyph);
        if (marked.ActualText.Length > 0)
        {
            _glyphs.Add(merged);
        }
    }
}
