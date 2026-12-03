// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Text;

namespace Thor.Pdf.Parsing;

/// <summary>
/// Shares one string instance per common keyword (content operators, object syntax, CMap syntax), so that lexing a
/// page does not allocate a new string for every operator.
/// </summary>
internal static class KeywordPool
{
    private const int MaxPooledLength = 32;

    private static readonly Dictionary<string, string> Pool = Create(
        "obj", "endobj", "stream", "endstream", "R", "xref", "trailer", "startxref", "n", "f", "true", "false", "null",
        "b", "B", "b*", "B*", "BDC", "BI", "BMC", "BT", "BX", "c", "cm", "CS", "cs", "d", "d0", "d1", "Do", "DP", "EI",
        "EMC", "ET", "EX", "F", "f*", "G", "g", "gs", "h", "i", "ID", "j", "J", "K", "k", "l", "m", "M", "MP", "q", "Q",
        "re", "RG", "rg", "ri", "s", "S", "SC", "sc", "SCN", "scn", "sh", "T*", "Tc", "Td", "TD", "Tf", "Tj", "TJ", "TL",
        "Tm", "Tr", "Ts", "Tw", "Tz", "v", "w", "W", "W*", "y", "'", "\"",
        "begincodespacerange", "endcodespacerange", "beginbfchar", "endbfchar", "beginbfrange", "endbfrange",
        "begincidchar", "endcidchar", "begincidrange", "endcidrange", "usecmap", "def", "begin", "end", "dict",
        "findresource", "defineresource", "pop", "currentdict", "begincmap", "endcmap");

    private static readonly Dictionary<string, string>.AlternateLookup<ReadOnlySpan<char>> Lookup = Pool.GetAlternateLookup<ReadOnlySpan<char>>();

    public static string Get(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length <= MaxPooledLength)
        {
            Span<char> chars = stackalloc char[bytes.Length];
            for (var i = 0; i < bytes.Length; i++)
            {
                chars[i] = (char)bytes[i];
            }

            if (Lookup.TryGetValue(chars, out var pooled))
            {
                return pooled;
            }
        }

        return Encoding.Latin1.GetString(bytes);
    }

    private static Dictionary<string, string> Create(params string[] keywords) =>
        keywords.Distinct(StringComparer.Ordinal).ToDictionary(k => k, k => k, StringComparer.Ordinal);
}
