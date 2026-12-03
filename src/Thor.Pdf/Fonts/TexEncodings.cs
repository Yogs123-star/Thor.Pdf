// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Diagnostics;
using System.Globalization;

namespace Thor.Pdf.Fonts;

/// <summary>
/// The text encodings of TeX, for the Metafont bitmaps (PK fonts) that pdfTeX embeds as Type 3 fonts: their glyphs are
/// named <c>/a</c> plus their code and they have no ToUnicode, so only the encoding says what each code is. OT1 is
/// Knuth's layout of Computer Modern, T1 the Cork encoding of the EC fonts; both layouts are public, these tables were
/// written from their description (see docs/PROVENANCE.md).
/// </summary>
internal static class TexEncodings
{
    private const char None = '\0';

    private static readonly string?[] T1 = Build(
        "`´ˆ˜¨˝˚ˇ˘¯˙¸˛‚‹›" +
        "“”„«»–—‌‰ıȷﬀﬁﬂﬃﬄ" + // 0x17 breaks ligatures; 0x18 is drawn after % to make ‰.
        "␣!\"#$%&’()*+,-./" +
        "0123456789:;<=>?" +
        "@ABCDEFGHIJKLMNO" +
        "PQRSTUVWXYZ[\\]^_" +
        "‘abcdefghijklmno" +
        "pqrstuvwxyz{|}~-" +
        "ĂĄĆČĎĚĘĞĹĽŁŃŇŊŐŔ" +
        "ŘŚŠŞŤŢŰŮŸŹŽŻĲİđ§" +
        "ăąćčďěęğĺľłńňŋőŕ" +
        "řśšşťţűůÿźžżĳ¡¿£" +
        "ÀÁÂÃÄÅÆÇÈÉÊËÌÍÎÏ" +
        "ÐÑÒÓÔÕÖŒØÙÚÛÜÝÞ" + None +
        "àáâãäåæçèéêëìíîï" +
        "ðñòóôõöœøùúûüýþß",
        (0xDF, "SS"));

    // 0x20 is the bar that makes Ł and ł with L and l: no character of its own.
    private static readonly string?[] Ot1 = Build(
        "ΓΔΘΛΞΠΣΥΦΨΩﬀﬁﬂﬃﬄ" +
        "ıȷ`´ˇ˘¯˚¸ßæœøÆŒØ" +
        None + "!”#$%&’()*+,-./" +
        "0123456789:;¡=¿?" +
        "@ABCDEFGHIJKLMNO" +
        "PQRSTUVWXYZ[“]ˆ˙" +
        "‘abcdefghijklmno" +
        "pqrstuvwxyz–—˝˜¨");

    /// <summary>
    /// Gives the characters of a TeX encoding to a Type 3 font whose every named glyph is <c>/a</c> plus its code. A
    /// font that uses codes below 16, where OT1 has its ligatures and T1 only lone accents and single guillemets, or
    /// OT1's quotes and dashes and nothing from 16 to 31, and none above 127, which OT1 lacks, is read as OT1; any other as T1, since T1 fonts are the ones drawn as bitmaps
    /// when the cm-super fonts are not installed. A font with no letter may be TS1, the symbols of textcomp.
    /// </summary>
    public static void Apply(string?[] names, string?[] unicode)
    {
        bool letter = false, low = false, high = false, punctuation = false, middle = false;
        for (var code = 0; code < 256; code++)
        {
            if (names[code] is not { } name || name == ".notdef")
            {
                continue;
            }

            if (!IsCodeName(name, code))
            {
                return;
            }

            letter |= char.IsAsciiLetter((char)code);
            low |= code < 0x10;
            punctuation |= IsOt1Punctuation(code);
            middle |= code is >= 0x10 and < 0x20;
            high |= code >= 0x80;
        }

        // T1 fonts use ", \, { and | too (34 of 36 corpus T1 fonts with accents do), but then also their quotes, dashes and ligatures at 16 to 31.
        var table = (low || (punctuation && !middle)) && !high ? Ot1 : T1;
        for (var code = 0; code < 256; code++)
        {
            // shortcut: with no letter the font may be TS1 (its bullet at 0x88 would read Ĺ), so only what TS1 shares with T1 and OT1 is read; add TS1 if its symbols matter.
            if (names[code] is { } name && name != ".notdef" && table[code] is { } text && (letter || IsSharedWithTs1(code)))
            {
                unicode[code] = text;
            }
        }
    }

    /// <summary>
    /// The codes where OT1 draws the quotes and dashes TeX writes as <c>``</c>, <c>''</c>, <c>--</c> and <c>---</c>;
    /// T1 puts \, ", { and | there, rare in running text.
    /// </summary>
    private static bool IsOt1Punctuation(int code) => code is 0x22 or 0x5C or 0x7B or 0x7C;

    /// <summary>The digits (old style in TS1) and the punctuation that TS1 leaves empty or draws as T1 and OT1 do.</summary>
    private static bool IsSharedWithTs1(int code) => code is >= 0x21 and <= 0x3F && "\"'*-/<=>".IndexOf((char)code) < 0;

    private static bool IsCodeName(string name, int code) =>
        name.Length > 1 && name[0] == 'a' && int.TryParse(name.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number == code;

    private static string?[] Build(string layout, params (int Code, string Text)[] multiCharacter)
    {
        Debug.Assert(layout.Length is 128 or 256, "A layout lists 128 or 256 codes.");
        var table = new string?[256];
        for (var code = 0; code < layout.Length; code++)
        {
            table[code] = layout[code] == None ? null : layout[code].ToString();
        }

        foreach (var (code, text) in multiCharacter)
        {
            table[code] = text;
        }

        return table;
    }
}
