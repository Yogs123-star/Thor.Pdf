// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Thor.Pdf.Fonts;

/// <summary>Reads the built-in encoding from the clear-text part of an embedded Type 1 font program (FontFile).</summary>
internal static partial class Type1Encoding
{
    /// <summary>How much of the program is scanned when <c>/Length1</c> does not give the clear-text length.</summary>
    public const int DefaultScanLength = 65536;

    /// <summary>The bytes of the program that <see cref="Read"/> looks at: the rest need not be decoded (OPT-19).</summary>
    public static int ScanLength(int clearTextLength) => clearTextLength > 0 ? clearTextLength : DefaultScanLength;

    public static string?[]? Read(byte[] fontProgram, int clearTextLength)
    {
        var length = clearTextLength > 0 && clearTextLength <= fontProgram.Length ? clearTextLength : Math.Min(fontProgram.Length, DefaultScanLength);
        var text = Encoding.Latin1.GetString(fontProgram, 0, length);
        if (text.Contains("/Encoding StandardEncoding def", StringComparison.Ordinal))
        {
            return null;
        }

        var names = new string?[256];
        var found = false;
        foreach (Match match in DupPattern().Matches(text))
        {
            var code = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            if (code is >= 0 and < 256)
            {
                names[code] = match.Groups[2].Value;
                found = true;
            }
        }

        return found ? names : null;
    }

    [GeneratedRegex(@"dup\s+(\d{1,3})\s*/([^\s/\[\]{}()<>%]+)\s+put", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 2000)]
    private static partial Regex DupPattern();
}
