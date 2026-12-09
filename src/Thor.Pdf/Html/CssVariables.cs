// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Text;

namespace Thor.Pdf.Html;

/// <summary>A custom property declaration (<c>--name: value</c>, CSS Variables 1), its value kept as written.</summary>
/// <param name="Name">The name, with its two dashes, case kept.</param>
/// <param name="Raw">The value as written.</param>
internal sealed record CssCustom(string Name, string Raw);

/// <summary>A declaration whose value uses <c>var()</c>: read once the element's custom properties are known.</summary>
/// <param name="Name">The property, a longhand or a shorthand, lower case.</param>
/// <param name="Raw">The value as written.</param>
internal sealed record CssUnresolved(string Name, string Raw);

/// <summary>Substitutes <c>var()</c> references (CSS Variables 1, 3).</summary>
internal static class CssVariables
{
    /// <summary>Deepest substitution followed: a custom property that refers to itself, directly or not, stops there.</summary>
    private const int MaxDepth = 16;

    public static bool UsesVariables(string value) => value.Contains("var(", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// <paramref name="value"/> with each <c>var(--name)</c> replaced by the custom property's value, or by its fallback
    /// (<c>var(--name, fallback)</c>); null when a reference has neither, or the references loop, which makes the
    /// declaration invalid where it is used.
    /// </summary>
    public static string? Substitute(string value, IReadOnlyDictionary<string, string> properties, int depth = 0)
    {
        if (depth > MaxDepth)
        {
            return null;
        }

        var output = new StringBuilder(value.Length);
        var i = 0;
        while (i < value.Length)
        {
            var at = value.IndexOf("var(", i, StringComparison.OrdinalIgnoreCase);
            if (at < 0 || (at > 0 && (char.IsLetterOrDigit(value[at - 1]) || value[at - 1] is '-' or '_')))
            {
                var stop = at < 0 ? value.Length : at + 4;
                output.Append(value, i, stop - i);
                i = stop;
                continue;
            }

            output.Append(value, i, at - i);
            var close = Closing(value, at + 3);
            if (close < 0)
            {
                return null;
            }

            var inside = value[(at + 4)..close];
            var comma = TopLevelComma(inside);
            var name = (comma < 0 ? inside : inside[..comma]).Trim();
            string? replacement = properties.TryGetValue(name, out var defined) ? defined
                : comma >= 0 ? inside[(comma + 1)..].Trim() : null;
            if (replacement is null || Substitute(replacement, properties, depth + 1) is not { } resolved)
            {
                return null;
            }

            output.Append(resolved);
            i = close + 1;
        }

        return output.ToString();
    }

    private static int Closing(string text, int open)
    {
        var depth = 0;
        for (var i = open; i < text.Length; i++)
        {
            if (text[i] == '(')
            {
                depth++;
            }
            else if (text[i] == ')' && --depth == 0)
            {
                return i;
            }
        }

        return -1;
    }

    private static int TopLevelComma(string text)
    {
        var depth = 0;
        for (var i = 0; i < text.Length; i++)
        {
            switch (text[i])
            {
                case '(':
                    depth++;
                    break;
                case ')':
                    depth--;
                    break;
                case ',' when depth == 0:
                    return i;
            }
        }

        return -1;
    }
}
