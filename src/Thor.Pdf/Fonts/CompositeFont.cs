// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Thor.Pdf.Objects;
using Thor.Pdf.Parsing;

namespace Thor.Pdf.Fonts;

/// <summary>Type 0 fonts: multi-byte codes mapped to CIDs by a CMap (ISO 32000-1, 9.7).</summary>
internal sealed class CompositeFont : PdfFont
{
    private readonly CMap? _encoding;
    private readonly bool _codeIsUnicode;
    private readonly bool _vertical;
    private readonly CidMetrics _horizontal;
    private readonly CidMetrics _verticalMetrics;

    /// <summary>The character of each CID, from the cmap of the embedded TrueType font; null when ToUnicode is there.</summary>
    private readonly string?[]? _cidCharacters;

    /// <summary>The character of each CID of the Adobe ordering the font declares; null when ToUnicode is there.</summary>
    private readonly string?[]? _orderingCharacters;

    private CompositeFont(string name, CMap? toUnicode, CMap? encoding, bool codeIsUnicode, bool vertical, CidMetrics horizontal, CidMetrics verticalMetrics, string?[]? cidCharacters, string?[]? orderingCharacters)
        : base(name, toUnicode)
    {
        _encoding = encoding;
        _codeIsUnicode = codeIsUnicode;
        _vertical = vertical;
        _horizontal = horizontal;
        _verticalMetrics = verticalMetrics;
        _cidCharacters = cidCharacters;
        _orderingCharacters = orderingCharacters;
    }

    public override bool IsVertical => _vertical;

    public static CompositeFont Create(PdfDictionary font, PdfFileReader reader, CMap? toUnicode)
    {
        var name = font.GetName("BaseFont", reader) ?? "Unnamed";
        CMap? encoding = null;
        var vertical = false;
        var codeIsUnicode = false;
        switch (reader.Resolve(font.Get("Encoding")))
        {
            case PdfName predefined:
                // Identity-H/V, and names outside the predefined data, are read as two-byte codes that are their CIDs.
                encoding = PredefinedCMaps.Get(predefined.Value);
                vertical = encoding?.IsVertical ?? predefined.Value.EndsWith("-V", StringComparison.Ordinal);
                codeIsUnicode = predefined.Value.Contains("UCS2", StringComparison.Ordinal) || predefined.Value.Contains("UTF16", StringComparison.Ordinal);
                break;
            case PdfStream embedded:
                encoding = CMapParser.Parse(reader.DecodeStream(embedded), PredefinedCMaps.Get);
                vertical = encoding.IsVertical;
                break;
        }

        var descendant = font.GetArray("DescendantFonts", reader) is { Count: > 0 } descendants
            ? reader.Resolve(descendants[0]) as PdfDictionary
            : null;
        var horizontal = CidMetrics.ReadHorizontal(descendant, reader);
        var verticalMetrics = CidMetrics.ReadVertical(descendant, reader);
        // A CMap read, or Identity, gives CIDs Thor.Pdf knows; other names are read as two-byte codes.
        var knownCids = encoding is not null || reader.Resolve(font.Get("Encoding")) is PdfName { Value: "Identity-H" or "Identity-V" };
        var cidCharacters = toUnicode is null && knownCids && descendant is not null ? ReadCidCharacters(descendant, reader) : null;
        var orderingCharacters = toUnicode is null && knownCids && !CidsAreGlyphs(descendant, reader) ? OrderingCharacters(descendant, reader) : null;
        var result = new CompositeFont(name, toUnicode, encoding, codeIsUnicode, vertical, horizontal, verticalMetrics, cidCharacters, orderingCharacters);
        result.InitializeMetrics(descendant, reader);
        return result;
    }

    /// <summary>
    /// An embedded TrueType CID font without a CIDToGIDMap stream draws the glyph whose number is the CID: its CIDs
    /// follow no ordering, whatever /CIDSystemInfo declares, and reading them through one would give wrong text.
    /// </summary>
    private static bool CidsAreGlyphs(PdfDictionary? descendant, PdfFileReader reader) =>
        descendant?.GetDictionary("FontDescriptor", reader)?.GetStream("FontFile2", reader) is not null
        && descendant.GetStream("CIDToGIDMap", reader) is null;

    /// <summary>The character of each CID of the ordering of /CIDSystemInfo, when it is Japan1, GB1, CNS1 or Korea1.</summary>
    private static string?[]? OrderingCharacters(PdfDictionary? descendant, PdfFileReader reader) =>
        descendant?.GetDictionary("CIDSystemInfo", reader) is { } system && reader.Resolve(system.Get("Ordering")) is PdfString ordering
            ? PredefinedCMaps.CidToUnicode(ordering.ToTextString())
            : null;

    /// <summary>
    /// The character of each CID of a CIDFontType2 font: CID to glyph by /CIDToGIDMap (ISO 32000-1, 9.7.4.2), glyph
    /// to character by the cmap of the embedded TrueType font. Null when there is no such font or no Unicode cmap.
    /// </summary>
    private static string?[]? ReadCidCharacters(PdfDictionary descendant, PdfFileReader reader)
    {
        if (descendant.GetName("Subtype", reader) != "CIDFontType2"
            || descendant.GetDictionary("FontDescriptor", reader)?.GetStream("FontFile2", reader) is not { } fontFile)
        {
            return null;
        }

        try
        {
            if (TrueTypeCmap.ReadGlyphCharacters(reader.DecodeStream(fontFile)) is not { } glyphs)
            {
                return null;
            }

            if (descendant.GetStream("CIDToGIDMap", reader) is not { } map)
            {
                return glyphs; // /Identity, the default: the CID is the glyph id.
            }

            var gids = reader.DecodeStream(map);
            var characters = new string?[Math.Min(gids.Length / 2, 0x10000)]; // CIDs stop at 65535 (ISO 32000-1, 9.7.4.2).
            for (var cid = 0; cid < characters.Length; cid++)
            {
                var gid = (gids[2 * cid] << 8) | gids[(2 * cid) + 1];
                characters[cid] = gid < glyphs.Length ? glyphs[gid] : null;
            }

            return characters;
        }
        catch (PdfException)
        {
            // An unreadable font program leaves the text unknown, as without it, rather than failing the whole font.
            return null;
        }
    }

    public override void ReadCodes(ReadOnlySpan<byte> bytes, List<CharCode> codes)
    {
        var offset = 0;
        while (offset < bytes.Length)
        {
            var code = _encoding is null
                ? new CharCode(CMap.ToInt(bytes.Slice(offset, Math.Min(2, bytes.Length - offset))), Math.Min(2, bytes.Length - offset))
                : _encoding.ReadCode(bytes, offset);
            codes.Add(code);
            offset += code.Length;
        }
    }

    public override double GetAdvance(CharCode code) => _horizontal.Get(ToCid(code));

    public override double GetVerticalAdvance(CharCode code) => _verticalMetrics.Get(ToCid(code));

    /// <summary>
    /// The code itself under a Unicode CMap; otherwise the character of its CID in the embedded TrueType font, which
    /// tells what the glyph is even when a writer declares an ordering its CIDs do not follow, then in the Adobe
    /// ordering. A code the CMap does not map draws the .notdef CID 0 (ISO 32000-1, 9.7.6.3).
    /// </summary>
    protected override string GetEncodedUnicode(CharCode code)
    {
        if (_codeIsUnicode && CodeText(code) is { } text)
        {
            return text;
        }

        var cid = _encoding is null ? code.Value : _encoding.ToCid(code.Value) ?? 0;
        return CharacterOf(_cidCharacters, cid) ?? CharacterOf(_orderingCharacters, cid) ?? "\uFFFD";
    }

    private static string? CharacterOf(string?[]? characters, int cid) =>
        characters is not null && (uint)cid < (uint)characters.Length ? characters[cid] : null;

    /// <summary>The text of a UTF-16 code: one unit of two bytes, or a surrogate pair of four.</summary>
    private static string? CodeText(CharCode code)
    {
        if (code.Length == 4)
        {
            var (high, low) = ((char)((uint)code.Value >> 16), (char)(code.Value & 0xFFFF));
            return char.IsSurrogatePair(high, low) ? new string([high, low]) : null;
        }

        return code.Value is > 0 and < 0xD800 or > 0xDFFF and <= 0xFFFF ? ((char)code.Value).ToString() : null;
    }

    /// <summary>The CID whose width a code takes: .notdef, CID 0, for a code its CMap does not map (ISO 32000-1, 9.7.6.3).</summary>
    private int ToCid(CharCode code) => _encoding is null ? (_codeIsUnicode ? -1 : code.Value) : _encoding.ToCid(code.Value) ?? 0;

    private void InitializeMetrics(PdfDictionary? descendant, PdfFileReader reader)
    {
        var descriptor = descendant?.GetDictionary("FontDescriptor", reader);
        SetVerticalMetrics((descriptor?.GetNumber("Ascent", reader) ?? 0) / 1000, (descriptor?.GetNumber("Descent", reader) ?? 0) / 1000);
        // The font's space glyph may be one the text never draws, absent from /W: its /DW would be no space width.
        if (_cidCharacters is not null && Array.IndexOf(_cidCharacters, " ") is var space and >= 0 && _horizontal.Defines(space) && _horizontal.Get(space) > 0)
        {
            SpaceAdvance = _horizontal.Get(space);
            return;
        }

        if (ToUnicodeMap is null)
        {
            return;
        }

        foreach (var (code, text) in ToUnicodeMap.UnicodeChars)
        {
            if (text == " ")
            {
                var advance = GetAdvance(new CharCode(code, 2));
                if (advance > 0)
                {
                    SpaceAdvance = advance;
                    return;
                }
            }
        }
    }
}
