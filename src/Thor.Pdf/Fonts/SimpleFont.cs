// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Thor.Pdf.Objects;
using Thor.Pdf.Parsing;

namespace Thor.Pdf.Fonts;

/// <summary>Type 1, MMType1, TrueType and Type 3 fonts: one byte per code (ISO 32000-1, 9.6).</summary>
internal sealed class SimpleFont : PdfFont
{
    private const double UnknownAdvance = 0.5;

    private static readonly Lazy<SimpleFont> SharedFallback = new(CreateFallback);

    private readonly string?[] _unicode;
    private readonly double[] _advances;

    private SimpleFont(string name, CMap? toUnicode, string?[] unicode, double[] advances)
        : base(name, toUnicode)
    {
        _unicode = unicode;
        _advances = advances;
    }

    public static SimpleFont Create(PdfDictionary font, PdfFileReader reader, CMap? toUnicode)
    {
        var subtype = font.GetName("Subtype", reader);
        var isType3 = subtype == "Type3";
        var baseFont = font.GetName("BaseFont", reader) ?? font.GetName("Name", reader) ?? "Unnamed";
        var descriptor = font.GetDictionary("FontDescriptor", reader);
        var standard = isType3 ? null : StandardFontMetrics.Find(baseFont);
        var flags = descriptor?.GetInt("Flags", reader, 0) ?? 0;
        var symbolic = standard?.IsSymbolic == true || ((flags & 4) != 0 && (flags & 32) == 0);
        var names = new string?[256];
        var unicode = ResolveEncoding(font, descriptor, reader, subtype, symbolic, standard, names);
        var scale = isType3 ? FontMatrixValue(font, reader, 0) : 0.001;
        var advances = ReadAdvances(font, descriptor, reader, standard, names, unicode, scale);
        var result = new SimpleFont(baseFont, toUnicode, unicode, advances);
        result.InitializeMetrics(font, descriptor, reader, standard, isType3);
        return result;
    }

    /// <summary>
    /// A named glyph whose name is unknown yields U+FFFD rather than the raw code: guessing a Latin-1 character from
    /// a name such as <c>/g21</c> would produce wrong text and false search hits. <paramref name="zapfDingbats"/> adds
    /// the names of the ZapfDingbats font, for that font only.
    /// </summary>
    private static string? UnicodeForName(string? glyphName, bool zapfDingbats) =>
        glyphName is null ? null : (zapfDingbats ? GlyphList.ZapfDingbatsToUnicode(glyphName) : GlyphList.ToUnicode(glyphName)) ?? "\uFFFD";

    /// <summary>
    /// The last-resort font used when a font dictionary is missing or unreadable. It is immutable, so one instance,
    /// built on first use, serves every page and every document.
    /// </summary>
    public static SimpleFont Fallback => SharedFallback.Value;

    private static SimpleFont CreateFallback() =>
        new("Fallback", null, [.. SimpleEncodings.Standard], Enumerable.Repeat(UnknownAdvance, 256).ToArray());

    public override void ReadCodes(ReadOnlySpan<byte> bytes, List<CharCode> codes)
    {
        foreach (var b in bytes)
        {
            codes.Add(new CharCode(b, 1));
        }
    }

    public override double GetAdvance(CharCode code) => _advances[code.Value & 0xFF];

    protected override string GetEncodedUnicode(CharCode code) =>
        _unicode[code.Value & 0xFF] ?? (code.Value >= 0x20 ? ((char)code.Value).ToString() : "\uFFFD");

    private void InitializeMetrics(PdfDictionary font, PdfDictionary? descriptor, PdfFileReader reader, StandardFontMetrics? standard, bool isType3)
    {
        if (isType3)
        {
            var box = font.GetArray("FontBBox", reader).ToNumbers(reader);
            var yScale = FontMatrixValue(font, reader, 3);
            if (box is { Length: 4 })
            {
                SetVerticalMetrics(box[3] * yScale, box[1] * yScale);
            }
        }
        else
        {
            var ascent = descriptor?.GetNumber("Ascent", reader) ?? standard?.Ascender;
            var descent = descriptor?.GetNumber("Descent", reader) ?? standard?.Descender;
            SetVerticalMetrics((ascent ?? 0) / 1000, (descent ?? 0) / 1000);
        }

        for (var code = 0; code < 256; code++)
        {
            // The advance first: looking up the text of every code cost more than the rest of the loop (OPT-25).
            if (_advances[code] > 0 && (ToUnicodeMap?.ToUnicode(code) ?? _unicode[code]) == " ")
            {
                SpaceAdvance = _advances[code];
                if (code == 32)
                {
                    break;
                }
            }
        }
    }

    private static string?[] ResolveEncoding(PdfDictionary font, PdfDictionary? descriptor, PdfFileReader reader, string? subtype, bool symbolic, StandardFontMetrics? standard, string?[] names)
    {
        IReadOnlyList<string?>? baseUnicode = null;
        PdfArray? differences = null;
        switch (reader.Resolve(font.Get("Encoding")))
        {
            case PdfName name:
                baseUnicode = SimpleEncodings.Get(name.Value);
                break;
            case PdfDictionary dictionary:
                baseUnicode = SimpleEncodings.Get(dictionary.GetName("BaseEncoding", reader));
                differences = dictionary.GetArray("Differences", reader);
                break;
        }

        IReadOnlyList<string?>? baseNames = null;
        if (baseUnicode is null)
        {
            // Read here only: decompressing the font program for an encoding a base encoding overrides is wasted (OPT-19).
            var builtIn = ReadBuiltInEncoding(descriptor, reader) ?? standard?.BuiltInEncoding;
            if (builtIn is not null)
            {
                baseNames = builtIn;
            }
            else if (!symbolic)
            {
                baseUnicode = subtype == "TrueType" ? SimpleEncodings.WinAnsi : SimpleEncodings.Standard;
            }
        }

        var zapfDingbats = standard?.Name == "ZapfDingbats";
        var unicode = new string?[256];
        for (var code = 0; code < 256; code++)
        {
            if (baseNames is not null)
            {
                names[code] = baseNames[code];
                unicode[code] = UnicodeForName(baseNames[code], zapfDingbats);
            }
            else if (baseUnicode is not null)
            {
                unicode[code] = baseUnicode[code];
            }
        }

        ApplyDifferences(differences, reader, zapfDingbats, names, unicode);
        if (subtype == "Type3")
        {
            TexEncodings.Apply(names, unicode);
        }

        return unicode;
    }

    private static void ApplyDifferences(PdfArray? differences, PdfFileReader reader, bool zapfDingbats, string?[] names, string?[] unicode)
    {
        if (differences is null)
        {
            return;
        }

        var code = 0;
        foreach (var item in differences)
        {
            switch (reader.Resolve(item))
            {
                case PdfNumber number:
                    code = number.IntValue;
                    break;
                case PdfName name:
                    if (code is >= 0 and < 256)
                    {
                        names[code] = name.Value;
                        unicode[code] = UnicodeForName(name.Value, zapfDingbats);
                    }

                    code++;
                    break;
            }
        }
    }

    private static double[] ReadAdvances(PdfDictionary font, PdfDictionary? descriptor, PdfFileReader reader, StandardFontMetrics? standard, string?[] names, string?[] unicode, double scale)
    {
        var advances = new double[256];
        var first = font.GetInt("FirstChar", reader, 0);
        var widths = font.GetArray("Widths", reader);
        var missing = descriptor?.GetNumber("MissingWidth", reader) ?? 0;
        for (var code = 0; code < 256; code++)
        {
            var index = code - first;
            if (widths is not null)
            {
                advances[code] = index >= 0 && index < widths.Count && reader.Resolve(widths[index]) is PdfNumber width
                    ? width.Value * scale
                    : missing * scale;
            }
            else if (standard?.GetWidth(names[code], unicode[code]) is { } standardWidth)
            {
                advances[code] = standardWidth / 1000;
            }
            else
            {
                advances[code] = missing > 0 ? missing * scale : UnknownAdvance;
            }
        }

        return advances;
    }

    private static string?[]? ReadBuiltInEncoding(PdfDictionary? descriptor, PdfFileReader reader)
    {
        if (descriptor?.GetStream("FontFile", reader) is not { } fontFile)
        {
            return null;
        }

        try
        {
            var clearTextLength = fontFile.Dictionary.GetInt("Length1", reader, 0);
            return Type1Encoding.Read(reader.DecodeStream(fontFile, Type1Encoding.ScanLength(clearTextLength)), clearTextLength);
        }
        catch (PdfException)
        {
            // The font program is only consulted for its encoding; the font dictionary still provides the rest.
            return null;
        }
    }

    private static double FontMatrixValue(PdfDictionary font, PdfFileReader reader, int index)
    {
        var matrix = font.GetArray("FontMatrix", reader).ToNumbers(reader);
        return matrix is { Length: 6 } && matrix[index] != 0 ? Math.Abs(matrix[index]) : 0.001;
    }
}
