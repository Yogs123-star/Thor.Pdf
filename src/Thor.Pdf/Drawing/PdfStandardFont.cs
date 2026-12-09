// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using System.Text;
using Thor.Pdf.Fonts;
using Thor.Pdf.Model;

namespace Thor.Pdf.Drawing;

/// <summary>
/// One of the 14 standard Type 1 fonts every PDF reader provides (ISO 32000-1, 9.6.2.2), drawn without embedding. The
/// Latin fonts take the characters of WinAnsiEncoding (Annex D); Symbol and ZapfDingbats take those of their built-in
/// encoding. Widths come from the Adobe Core 14 AFM metrics. Kerning is not applied. Text is read back as the
/// reader's encodings give it: a no-break space as a space, a soft hyphen as a hyphen, Symbol's Δ, Ω and μ as the
/// increment, ohm and micro signs of the Adobe glyph list. Give text in composed form (NFC): a letter followed by a
/// combining accent is refused.
/// </summary>
public sealed class PdfStandardFont : PdfDrawingFont
{
    private readonly Lazy<Dictionary<char, (byte Code, double Width)>> _characters;

    private PdfStandardFont(string name)
    {
        Name = name;
        _characters = new(BuildCharacters);
    }

    /// <summary>Helvetica.</summary>
    public static PdfStandardFont Helvetica { get; } = new("Helvetica");

    /// <summary>Helvetica bold.</summary>
    public static PdfStandardFont HelveticaBold { get; } = new("Helvetica-Bold");

    /// <summary>Helvetica oblique.</summary>
    public static PdfStandardFont HelveticaOblique { get; } = new("Helvetica-Oblique");

    /// <summary>Helvetica bold oblique.</summary>
    public static PdfStandardFont HelveticaBoldOblique { get; } = new("Helvetica-BoldOblique");

    /// <summary>Times roman.</summary>
    public static PdfStandardFont TimesRoman { get; } = new("Times-Roman");

    /// <summary>Times bold.</summary>
    public static PdfStandardFont TimesBold { get; } = new("Times-Bold");

    /// <summary>Times italic.</summary>
    public static PdfStandardFont TimesItalic { get; } = new("Times-Italic");

    /// <summary>Times bold italic.</summary>
    public static PdfStandardFont TimesBoldItalic { get; } = new("Times-BoldItalic");

    /// <summary>Courier, every glyph 600 units wide.</summary>
    public static PdfStandardFont Courier { get; } = new("Courier");

    /// <summary>Courier bold.</summary>
    public static PdfStandardFont CourierBold { get; } = new("Courier-Bold");

    /// <summary>Courier oblique.</summary>
    public static PdfStandardFont CourierOblique { get; } = new("Courier-Oblique");

    /// <summary>Courier bold oblique.</summary>
    public static PdfStandardFont CourierBoldOblique { get; } = new("Courier-BoldOblique");

    /// <summary>Symbol: Greek letters and mathematical signs.</summary>
    public static PdfStandardFont Symbol { get; } = new("Symbol");

    /// <summary>ZapfDingbats: ornaments, arrows and check marks.</summary>
    public static PdfStandardFont ZapfDingbats { get; } = new("ZapfDingbats");

    /// <summary>The 14 fonts, Helvetica, Times and Courier styles first, then Symbol and ZapfDingbats.</summary>
    public static IReadOnlyList<PdfStandardFont> All { get; } =
    [
        Helvetica, HelveticaBold, HelveticaOblique, HelveticaBoldOblique,
        TimesRoman, TimesBold, TimesItalic, TimesBoldItalic,
        Courier, CourierBold, CourierOblique, CourierBoldOblique,
        Symbol, ZapfDingbats,
    ];

    /// <summary>The PostScript name, written as <c>/BaseFont</c>.</summary>
    public override string Name { get; }

    /// <inheritdoc/>
    public override double Ascent => Metrics.Ascender;

    /// <inheritdoc/>
    public override double Descent => Metrics.Descender;

    private StandardFontMetrics Metrics =>
        StandardFontMetrics.Find(Name) ?? throw new InvalidOperationException("No metrics for " + Name + ".");

    private bool IsSymbolic => Name is "Symbol" or "ZapfDingbats";

    /// <inheritdoc/>
    public override double MeasureText(string text, double size)
    {
        ArgumentNullException.ThrowIfNull(text);
        var units = 0.0;
        foreach (var character in text)
        {
            units += Character(text, character).Width;
        }

        return units * size / 1000;
    }

    internal override (string Codes, PdfReference Font) Show(string text, Document.PdfDocument document) =>
        (Convert.ToHexString(Encode(text)), document.FontObject(this));

    internal override bool CanShow(int codePoint) => codePoint <= char.MaxValue && _characters.Value.ContainsKey((char)codePoint);

    /// <summary>The codes that show <paramref name="text"/> in this font.</summary>
    internal byte[] Encode(string text)
    {
        var codes = new byte[text.Length];
        for (var i = 0; i < text.Length; i++)
        {
            codes[i] = Character(text, text[i]).Code;
        }

        return codes;
    }

    /// <summary>The font dictionary, added to <paramref name="document"/>.</summary>
    internal PdfReference AddTo(Document.PdfDocument document)
    {
        var font = new PdfDictionary
        {
            ["Type"] = new PdfName("Font"),
            ["Subtype"] = new PdfName("Type1"),
            ["BaseFont"] = new PdfName(Name),
        };
        if (!IsSymbolic)
        {
            font["Encoding"] = new PdfName("WinAnsiEncoding");
        }
        else
        {
            // Readers without the ZapfDingbats glyph list (MuPDF) read its codes as letters: spell out each code (9.10.3).
            var cmap = new PdfStream();
            cmap.SetData(Encoding.ASCII.GetBytes(ToUnicode()), document.CompressionLevel);
            font["ToUnicode"] = document.AddObject(cmap);
        }

        // shortcut: no /Widths nor /FontDescriptor, allowed for these fonts up to PDF 1.7; add them for PDF 2.0 or PDF/A.
        return document.AddObject(font);
    }

    /// <summary>A ToUnicode CMap giving each code its glyph-list character: the sign, not the Greek letter, for Symbol's three.</summary>
    private string ToUnicode()
    {
        var codes = new SortedDictionary<byte, char>();
        // Δ, Ω and μ only share the codes of the increment, ohm and micro signs (see BuildCharacters).
        foreach (var (character, (code, _)) in _characters.Value.Where(entry => entry.Key is not ('Δ' or 'Ω' or 'μ')))
        {
            codes.Add(code, character);
        }

        var cmap = new StringBuilder(
            "/CIDInit /ProcSet findresource begin\n12 dict begin\nbegincmap\n" +
            "/CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def\n" +
            "/CMapName /Adobe-Identity-UCS def\n/CMapType 2 def\n" +
            "1 begincodespacerange\n<00> <FF>\nendcodespacerange\n");
        foreach (var block in codes.Chunk(100))
        {
            cmap.Append(CultureInfo.InvariantCulture, $"{block.Length} beginbfchar\n");
            foreach (var (code, character) in block)
            {
                cmap.Append(CultureInfo.InvariantCulture, $"<{code:X2}> <{(int)character:X4}>\n");
            }

            cmap.Append("endbfchar\n");
        }

        cmap.Append("endcmap\nCMapName currentdict /CMap defineresource pop\nend\nend\n");
        return cmap.ToString();
    }

    private (byte Code, double Width) Character(string text, char character) =>
        _characters.Value.TryGetValue(character, out var entry)
            ? entry
            : throw new ArgumentException(
                char.IsControl(character)
                    ? $"The text holds the control character U+{(int)character:X4}: draw each line with its own call."
                    : $"{Name} cannot show the character U+{(int)character:X4}; use another font for it.",
                nameof(text));

    private Dictionary<char, (byte Code, double Width)> BuildCharacters()
    {
        var metrics = Metrics;
        var characters = new Dictionary<char, (byte Code, double Width)>();
        if (IsSymbolic)
        {
            var encoding = metrics.BuiltInEncoding;
            for (var code = 0; code < encoding.Count && code < 256; code++)
            {
                var glyph = encoding[code];
                var unicode = Name == "ZapfDingbats" ? GlyphList.ZapfDingbatsToUnicode(glyph) : GlyphList.ToUnicode(glyph);
                if (unicode is { Length: 1 } && metrics.GetWidth(glyph, null) is { } width)
                {
                    characters.TryAdd(unicode[0], ((byte)code, width));
                }
            }

            // The glyph list maps these Symbol glyphs to the increment, ohm and micro signs: take the Greek letters too.
            foreach (var (greek, sign) in new[] { ('\u0394', '\u2206'), ('\u03A9', '\u2126'), ('\u03BC', '\u00B5') })
            {
                if (characters.TryGetValue(sign, out var entry))
                {
                    characters.TryAdd(greek, entry);
                }
            }

            return characters;
        }

        // The reader's WinAnsi table gives what each code reads back as; the code page gives the character it is written for.
        var codePage = CodePagesEncodingProvider.Instance.GetEncoding(1252) ?? throw new InvalidOperationException("Code page 1252 is missing.");
        var readBack = SimpleEncodings.WinAnsi;
        for (var code = 32; code < 256; code++)
        {
            var written = codePage.GetString([(byte)code]);
            if (readBack[code] is { } unicode && written.Length == 1 && written[0] != '\uFFFD' && !char.IsControl(written[0])
                && metrics.GetWidth(null, unicode) is { } width)
            {
                characters.TryAdd(written[0], ((byte)code, width));
            }
        }

        return characters;
    }
}
