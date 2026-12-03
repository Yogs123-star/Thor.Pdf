// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using Thor.Pdf.Objects;

namespace Thor.Pdf.Parsing;

/// <summary>Rebuilds cross-reference data by scanning the whole file, for documents whose xref is missing or wrong.</summary>
internal static class XrefRecovery
{
    private static readonly byte[] ObjKeyword = "obj"u8.ToArray();
    private static readonly byte[] TrailerKeyword = "trailer"u8.ToArray();

    /// <summary>Finds every <c>n g obj</c> header. A later definition of the same number wins, as in incremental updates.</summary>
    public static Dictionary<int, XrefEntry> ScanObjects(ReadOnlySpan<byte> span)
    {
        var result = new Dictionary<int, XrefEntry>();
        var i = 0;
        while ((i = PdfObjectParser.IndexOf(span, ObjKeyword, i)) >= 0)
        {
            var after = i + ObjKeyword.Length;
            if (TryReadHeaderBefore(span, i, out var number, out var generation, out var start)
                && (after >= span.Length || !PdfLexer.IsRegular(span[after])))
            {
                result[number] = new XrefEntry(XrefEntryKind.InUse, start, generation);
            }

            i = after;
        }

        return result;
    }

    /// <summary>Returns the last <c>trailer</c> dictionary of the file that names a catalog.</summary>
    public static PdfDictionary? FindTrailer(ReadOnlyMemory<byte> data)
    {
        var span = data.Span;
        var end = span.Length;
        while (end > 0)
        {
            var index = span[..end].LastIndexOf(TrailerKeyword);
            if (index < 0)
            {
                return null;
            }

            try
            {
                var lexer = new PdfLexer(data) { Position = index + TrailerKeyword.Length };
                if (new PdfObjectParser(lexer).ReadObject() is PdfDictionary trailer && trailer.ContainsKey("Root"))
                {
                    return trailer;
                }
            }
            catch (PdfException)
            {
                // A damaged trailer: keep looking for an earlier one.
            }

            end = index;
        }

        return null;
    }

    private static bool TryReadHeaderBefore(ReadOnlySpan<byte> span, int objIndex, out int number, out int generation, out int start)
    {
        number = generation = start = 0;
        var p = objIndex - 1;
        if (p < 0 || !PdfLexer.IsWhitespace(span[p]))
        {
            return false;
        }

        if (!TryReadDigitsBackwards(span, ref p, 5, out generation) || p < 0 || !PdfLexer.IsWhitespace(span[p]))
        {
            return false;
        }

        if (!TryReadDigitsBackwards(span, ref p, 10, out number))
        {
            return false;
        }

        start = p + 1;
        return p < 0 || !PdfLexer.IsRegular(span[p]);
    }

    private static bool TryReadDigitsBackwards(ReadOnlySpan<byte> span, ref int p, int maxDigits, out int value)
    {
        value = 0;
        while (p >= 0 && PdfLexer.IsWhitespace(span[p]))
        {
            p--;
        }

        var end = p + 1;
        while (p >= 0 && span[p] is >= (byte)'0' and <= (byte)'9' && end - p <= maxDigits)
        {
            p--;
        }

        var digits = span[(p + 1)..end];
        return digits.Length > 0 && int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }
}
