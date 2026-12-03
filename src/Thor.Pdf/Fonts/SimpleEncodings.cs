// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Text;

namespace Thor.Pdf.Fonts;

/// <summary>Code-to-Unicode tables of the predefined simple font encodings (ISO 32000-1, Annex D).</summary>
internal static class SimpleEncodings
{
    private static readonly Lazy<string?[]> WinAnsiTable = new(BuildWinAnsi);
    private static readonly Lazy<string?[]> MacRomanTable = new(BuildMacRoman);
    private static readonly Lazy<string?[]> StandardTable = new(() => FromGlyphNames(StandardFontMetrics.Find("Helvetica")!.BuiltInEncoding));

    public static IReadOnlyList<string?> WinAnsi => WinAnsiTable.Value;

    public static IReadOnlyList<string?> MacRoman => MacRomanTable.Value;

    public static IReadOnlyList<string?> Standard => StandardTable.Value;

    /// <summary>Returns the table for an encoding name, or null when the name is not a predefined simple encoding.</summary>
    public static IReadOnlyList<string?>? Get(string? name) => name switch
    {
        "WinAnsiEncoding" => WinAnsi,
        "MacRomanEncoding" => MacRoman,
        "StandardEncoding" or "MacExpertEncoding" => Standard,
        _ => null,
    };

    public static string?[] FromGlyphNames(IReadOnlyList<string?> names)
    {
        var table = new string?[256];
        for (var code = 0; code < 256 && code < names.Count; code++)
        {
            table[code] = GlyphList.ToUnicode(names[code]);
        }

        return table;
    }

    private static string?[] BuildWinAnsi()
    {
        var table = Decode(GetCodePage(1252));
        foreach (var unused in new[] { 0x7F, 0x81, 0x8D, 0x8F, 0x90, 0x9D })
        {
            table[unused] = "\u2022";
        }

        table[0xA0] = " ";
        table[0xAD] = "-";
        return table;
    }

    private static string?[] BuildMacRoman()
    {
        var table = Decode(GetCodePage(10000));
        table[0xCA] = " ";
        return table;
    }

    private static Encoding GetCodePage(int codePage) =>
        CodePagesEncodingProvider.Instance.GetEncoding(codePage, EncoderFallback.ReplacementFallback, DecoderFallback.ReplacementFallback)
        ?? Encoding.Latin1;

    private static string?[] Decode(Encoding encoding)
    {
        var table = new string?[256];
        for (var code = 0x20; code < 256; code++)
        {
            var text = encoding.GetString([(byte)code]);
            table[code] = text is "\uFFFD" or "?" && code != '?' ? null : text;
        }

        return table;
    }
}
