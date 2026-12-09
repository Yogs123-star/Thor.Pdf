// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Text;
using Thor.Pdf.Document;
using Thor.Pdf.Drawing;
using Thor.Pdf.Fonts;
using Thor.Pdf.Model;

namespace Thor.Pdf.Forms;

/// <summary>
/// A simple font of the form's resources (<c>/DR</c>), as a field's <c>/DA</c> names it, drawn with the codes its encoding
/// gives each character and measured with its widths, as the text extractor reads them.
/// </summary>
internal sealed class FormFont : PdfDrawingFont
{
    private readonly PdfObject _entry;
    private readonly Dictionary<char, (byte Code, double Width)> _characters;
    private readonly double _ascent;
    private readonly double _descent;
    private PdfReference? _reference;

    private FormFont(string name, PdfObject entry, Dictionary<char, (byte Code, double Width)> characters, double ascent, double descent)
    {
        Name = name;
        _entry = entry;
        _characters = characters;
        _ascent = ascent;
        _descent = descent;
    }

    public override string Name { get; }

    public override double Ascent => _ascent;

    public override double Descent => _descent;

    /// <summary>The font <paramref name="entry"/> of the resources is or refers to; null when it is not a simple font that can be read.</summary>
    public static FormFont? From(PdfDocument document, PdfObject entry)
    {
        if (document.Resolve(entry) is not PdfDictionary font
            || font["Subtype"] is not PdfName { Value: "Type1" or "TrueType" or "MMType1" })
        {
            return null;
        }

        try
        {
            // Inlined, its font file left out: the reader then needs no object of the edited document.
            var inlined = (PdfDictionary)InlineForReading(document, font);
            var simple = SimpleFont.Create((Objects.PdfDictionary)ModelConversion.ToInternal(inlined), document.Reader, null);
            var characters = new Dictionary<char, (byte, double)>();
            for (var code = 255; code >= 0; code--)
            {
                // Downwards, so that a character two codes show is drawn with the lower one.
                var text = simple.GetUnicode(new CharCode(code, 1));
                if (text.Length == 1 && text[0] != '�' && !char.IsControl(text[0]))
                {
                    characters[text[0]] = ((byte)code, simple.GetAdvance(new CharCode(code, 1)) * 1000);
                }
            }

            return new FormFont(simple.Name, entry, characters, simple.Ascent * 1000, Math.Min(0, simple.Descent * 1000));
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return null;
        }
    }

    /// <summary>Whether every character of <paramref name="text"/> has a code in this font.</summary>
    public bool CanShow(string text) => text.All(_characters.ContainsKey);

    internal override bool CanShow(int codePoint) => codePoint <= char.MaxValue && _characters.ContainsKey((char)codePoint);

    public override double MeasureText(string text, double size)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Sum(character => Character(text, character).Width) * size / 1000;
    }

    internal override (string Codes, PdfReference Font) Show(string text, PdfDocument document)
    {
        var codes = new StringBuilder(text.Length * 2);
        foreach (var character in text)
        {
            codes.Append(Character(text, character).Code.ToString("X2", System.Globalization.CultureInfo.InvariantCulture));
        }

        // A font written in the resources themselves becomes an object of its own, once.
        _reference ??= _entry as PdfReference ?? document.AddObject(_entry);
        return (codes.ToString(), _reference);
    }

    private (byte Code, double Width) Character(string text, char character) =>
        _characters.TryGetValue(character, out var entry)
            ? entry
            : throw new ArgumentException($"The form's font {Name} cannot show the character U+{(int)character:X4}; give a font for it.", nameof(text));

    /// <summary><paramref name="font"/> with the objects it refers to copied in, its font program left out, for the reader to read without the edited document.</summary>
    internal static PdfObject InlineForReading(PdfDocument document, PdfDictionary font)
    {
        var budget = 4096;
        return Inline(document, font, 0, ref budget);
    }

    /// <summary>A copy without references; <paramref name="budget"/> caps the objects copied, as shared entries could multiply them.</summary>
    private static PdfObject Inline(PdfDocument document, PdfObject value, int depth, ref int budget)
    {
        if (depth > 8 || --budget < 0)
        {
            return PdfNull.Instance;
        }

        switch (document.Resolve(value))
        {
            case PdfDictionary dictionary:
                var copy = new PdfDictionary();
                foreach (var (key, entry) in dictionary)
                {
                    if (key is not ("FontFile" or "FontFile2" or "FontFile3" or "ToUnicode" or "Parent"))
                    {
                        copy[key] = Inline(document, entry, depth + 1, ref budget);
                    }
                }

                return copy;
            case PdfArray array:
                var items = new PdfArray();
                foreach (var item in array)
                {
                    items.Add(Inline(document, item, depth + 1, ref budget));
                }

                return items;
            case PdfStream:
                return PdfNull.Instance;
            case var other:
                return other;
        }
    }
}
