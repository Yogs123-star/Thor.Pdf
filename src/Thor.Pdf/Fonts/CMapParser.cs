// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Text;
using Thor.Pdf.Objects;
using Thor.Pdf.Parsing;

namespace Thor.Pdf.Fonts;

/// <summary>Parses embedded CMap and ToUnicode streams (Adobe Technical Note 5014, ISO 32000-1, 9.10.3).</summary>
internal static class CMapParser
{
    private const int MaxCodeBytes = 4;

    /// <summary>
    /// Parses a CMap. <paramref name="resolveBase"/> finds the CMap that <c>usecmap</c> names: its codespaces then
    /// serve as well, and its mappings apply wherever this CMap has none. Without it, or when it finds nothing, a CMap
    /// that declares no codespace gets one inferred from its longest code.
    /// </summary>
    public static CMap Parse(byte[] data, Func<string, CMap?>? resolveBase = null)
    {
        var lexer = new PdfLexer(data);
        var content = new CMapContent();
        PdfToken previous = default;
        while (lexer.Next() is { Kind: not PdfTokenKind.EndOfInput } token)
        {
            if (token.Kind == PdfTokenKind.Name && token.Text == "WMode")
            {
                var mode = lexer.Next();
                content.Vertical = mode.Kind == PdfTokenKind.Integer && mode.Number == 1;
            }
            else if (token.Kind == PdfTokenKind.Keyword)
            {
                ReadSection(lexer, token.Text!, previous, content);
            }

            previous = token;
        }

        var baseCMap = content.UseCMap is { } baseName ? resolveBase?.Invoke(baseName) : null;
        if (baseCMap is not null)
        {
            content.Codespaces.AddRange(baseCMap.Codespaces);
        }
        else if (content.Codespaces.Count == 0)
        {
            var length = Math.Max(1, content.LongestCode);
            content.Codespaces.Add(new CodespaceRange(new byte[length], Enumerable.Repeat((byte)0xFF, length).ToArray()));
        }

        return new CMap(content.Codespaces, content.UnicodeChars, content.UnicodeRanges, content.CidChars, content.CidRanges, content.Vertical, content.UseCMap, baseCMap);
    }

    private static void ReadSection(PdfLexer lexer, string keyword, PdfToken previous, CMapContent content)
    {
        switch (keyword)
        {
            case "begincodespacerange":
                ReadCodespaces(lexer, content.Codespaces);
                break;
            case "beginbfchar":
                content.LongestCode = Math.Max(content.LongestCode, ReadBfChars(lexer, content.UnicodeChars));
                break;
            case "beginbfrange":
                content.LongestCode = Math.Max(content.LongestCode, ReadBfRanges(lexer, content.UnicodeRanges));
                break;
            case "begincidchar":
                content.LongestCode = Math.Max(content.LongestCode, ReadCidChars(lexer, content.CidChars));
                break;
            case "begincidrange":
                content.LongestCode = Math.Max(content.LongestCode, ReadCidRanges(lexer, content.CidRanges));
                break;
            case "usecmap" when previous.Kind == PdfTokenKind.Name:
                content.UseCMap = previous.Text;
                break;
        }
    }

    /// <summary>What a CMap stream declares, gathered while parsing.</summary>
    private sealed class CMapContent
    {
        public List<CodespaceRange> Codespaces { get; } = [];

        public Dictionary<int, string> UnicodeChars { get; } = [];

        public List<UnicodeRange> UnicodeRanges { get; } = [];

        public Dictionary<int, int> CidChars { get; } = [];

        public List<CidRange> CidRanges { get; } = [];

        public bool Vertical { get; set; }

        public int LongestCode { get; set; }

        public string? UseCMap { get; set; }
    }

    private static void ReadCodespaces(PdfLexer lexer, List<CodespaceRange> codespaces)
    {
        while (true)
        {
            var low = lexer.Next();
            if (!IsCode(low))
            {
                return;
            }

            var high = lexer.Next();
            if (IsCode(high) && low.Bytes!.Length == high.Bytes!.Length)
            {
                codespaces.Add(new CodespaceRange(low.Bytes, high.Bytes));
            }
        }
    }

    private static int ReadBfChars(PdfLexer lexer, Dictionary<int, string> map)
    {
        var longest = 0;
        while (true)
        {
            var source = lexer.Next();
            if (!IsCode(source))
            {
                return longest;
            }

            longest = Math.Max(longest, source.Bytes!.Length);

            var destination = lexer.Next();
            var text = destination.Kind switch
            {
                PdfTokenKind.HexString or PdfTokenKind.LiteralString => DecodeUtf16(destination.Bytes!),
                PdfTokenKind.Name => GlyphList.ToUnicode(destination.Text),
                _ => null,
            };
            if (text is not null)
            {
                map[CMap.ToInt(source.Bytes)] = text;
            }
        }
    }

    private static int ReadBfRanges(PdfLexer lexer, List<UnicodeRange> ranges)
    {
        var longest = 0;
        while (true)
        {
            var low = lexer.Next();
            if (!IsCode(low))
            {
                return longest;
            }

            longest = Math.Max(longest, low.Bytes!.Length);

            var high = lexer.Next();
            var destination = lexer.Next();
            if (!IsCode(high))
            {
                return longest;
            }

            var lowValue = CMap.ToInt(low.Bytes);
            var highValue = CMap.ToInt(high.Bytes);
            if (destination.Kind == PdfTokenKind.ArrayStart)
            {
                var values = ReadDestinationArray(lexer);
                if (highValue >= lowValue)
                {
                    ranges.Add(new UnicodeRange(lowValue, highValue, null, values));
                }
            }
            else if (destination.Kind is PdfTokenKind.HexString or PdfTokenKind.LiteralString && highValue >= lowValue)
            {
                ranges.Add(new UnicodeRange(lowValue, highValue, DecodeUtf16(destination.Bytes!), null));
            }
        }
    }

    private static string[] ReadDestinationArray(PdfLexer lexer)
    {
        var values = new List<string>();
        while (true)
        {
            var item = lexer.Next();
            if (item.Kind is PdfTokenKind.ArrayEnd or PdfTokenKind.EndOfInput)
            {
                return [.. values];
            }

            if (item.Kind is PdfTokenKind.HexString or PdfTokenKind.LiteralString)
            {
                values.Add(DecodeUtf16(item.Bytes!));
            }
            else if (item.Kind == PdfTokenKind.Name)
            {
                values.Add(GlyphList.ToUnicode(item.Text) ?? "\uFFFD");
            }
        }
    }

    private static int ReadCidChars(PdfLexer lexer, Dictionary<int, int> map)
    {
        var longest = 0;
        while (true)
        {
            var source = lexer.Next();
            if (!IsCode(source))
            {
                return longest;
            }

            longest = Math.Max(longest, source.Bytes!.Length);

            var cid = lexer.Next();
            if (cid.Kind == PdfTokenKind.Integer)
            {
                map[CMap.ToInt(source.Bytes)] = (int)cid.Number;
            }
        }
    }

    private static int ReadCidRanges(PdfLexer lexer, List<CidRange> ranges)
    {
        var longest = 0;
        while (true)
        {
            var low = lexer.Next();
            if (!IsCode(low))
            {
                return longest;
            }

            longest = Math.Max(longest, low.Bytes!.Length);

            var high = lexer.Next();
            var cid = lexer.Next();
            if (IsCode(high) && cid.Kind == PdfTokenKind.Integer)
            {
                ranges.Add(new CidRange(CMap.ToInt(low.Bytes), CMap.ToInt(high.Bytes), (int)cid.Number));
            }
        }
    }

    private static bool IsCode(PdfToken token) =>
        token.Kind is PdfTokenKind.HexString or PdfTokenKind.LiteralString && token.Bytes is { Length: > 0 and <= MaxCodeBytes };

    /// <summary>Destination strings are UTF-16BE (ISO 32000-1, 9.10.3). A lone byte is taken as a Latin-1 character.</summary>
    internal static string DecodeUtf16(byte[] bytes)
    {
        if (bytes.Length == 1)
        {
            return ((char)bytes[0]).ToString();
        }

        var even = bytes.Length - (bytes.Length % 2);
        return TextStrings.ReplaceLoneSurrogates(Encoding.BigEndianUnicode.GetString(bytes, 0, even));
    }
}
