// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

namespace Thor.Pdf.Html;

/// <summary>A compound selector: a type or <c>*</c>, then ids and classes, all to be matched by one element.</summary>
/// <param name="Type">The element name in ASCII lower case, or null for any element.</param>
/// <param name="Ids">The ids, matched case-sensitively.</param>
/// <param name="Classes">The classes, matched case-sensitively.</param>
/// <param name="IsRoot">Whether it holds <c>:root</c>, the one pseudo-class read: the document's root element.</param>
internal sealed record CssCompound(string? Type, string[] Ids, string[] Classes, bool IsRoot = false)
{
    public bool Matches(HtmlElement element)
    {
        if ((Type is not null && Type != element.Name) || (IsRoot && element.Parent is not null))
        {
            return false;
        }

        if (Ids.Length > 0)
        {
            var id = element.GetAttribute("id");
            if (Ids.Any(i => i != id))
            {
                return false;
            }
        }

        if (Classes.Length > 0)
        {
            var classes = element.GetAttribute("class");
            if (classes is null)
            {
                return false;
            }

            // Many classes against a long attribute: one split, not one scan of the attribute per class.
            if (Classes.Length > 1)
            {
                var set = classes.Split((char[])[' ', '\t', '\n', '\r', '\f'], StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
                return Classes.All(set.Contains);
            }

            if (!HasClass(classes, Classes[0]))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Whether a <c>class</c> attribute, a list split by ASCII white space, holds a class.</summary>
    public static bool HasClass(string attribute, string name)
    {
        var span = attribute.AsSpan();
        while (true)
        {
            span = span.TrimStart(" \t\n\r\f");
            if (span.IsEmpty)
            {
                return false;
            }

            var end = span.IndexOfAny(" \t\n\r\f");
            var word = end < 0 ? span : span[..end];
            if (word.SequenceEqual(name))
            {
                return true;
            }

            span = span[word.Length..];
        }
    }
}

/// <summary>
/// A complex selector (Selectors 4): compounds joined by the descendant combinator (white space) or the child
/// combinator (<c>&gt;</c>). Pseudo-classes but <c>:root</c>, attribute selectors, the sibling combinators and escapes are not read:
/// a selector holding one is invalid, and so is the rule holding it, as in a browser that does not know them.
/// </summary>
internal sealed class CssSelector
{
    // Rightmost compound first: matching starts at the element and walks up its ancestors.
    private readonly CssCompound[] _compounds;

    // _childCombinator[i] joins _compounds[i] to _compounds[i + 1], its parent (true) or any ancestor (false).
    private readonly bool[] _childCombinator;

    private CssSelector(CssCompound[] compounds, bool[] childCombinator)
    {
        _compounds = compounds;
        _childCombinator = childCombinator;
        int ids = 0, classes = 0, types = 0;
        foreach (var compound in compounds)
        {
            ids += compound.Ids.Length;
            classes += compound.Classes.Length + (compound.IsRoot ? 1 : 0);
            types += compound.Type is null ? 0 : 1;
        }

        Specificity = (Math.Min(ids, 1023) << 20) | (Math.Min(classes, 1023) << 10) | Math.Min(types, 1023);
    }

    /// <summary>The specificity: ids, then classes, then types, ten bits each, comparable as a number.</summary>
    public int Specificity { get; }

    /// <summary>The compound the element itself must match.</summary>
    public CssCompound Subject => _compounds[0];

    /// <summary>Reads a selector list.</summary>
    /// <param name="text">The prelude of a style rule.</param>
    /// <returns>The selectors, or null when any of them is invalid.</returns>
    public static List<CssSelector>? ParseList(string text)
    {
        var selectors = new List<CssSelector>();
        // A selector repeated in a list matches the same elements: once is enough (a,a,a… must not cost more).
        foreach (var part in text.Split(',').Select(p => p.Trim()).Distinct(StringComparer.Ordinal))
        {
            var selector = Parse(part);
            if (selector is null)
            {
                return null;
            }

            selectors.Add(selector);
        }

        return selectors;
    }

    /// <summary>Whether an element matches.</summary>
    /// <param name="element">The element.</param>
    /// <returns>True when it does.</returns>
    public bool Matches(HtmlElement element)
    {
        if (!_compounds[0].Matches(element))
        {
            return false;
        }

        // Right to left; when a child combinator fails, only the last descendant combinator is retried, higher up:
        // an earlier one cannot help, so matching stays linear in depth instead of exponential.
        var current = element;
        var retryIndex = -1;
        HtmlElement? retryFrom = null;
        var i = 0;
        while (i < _compounds.Length - 1)
        {
            HtmlElement? next;
            if (_childCombinator[i])
            {
                next = current.Parent is { } parent && _compounds[i + 1].Matches(parent) ? parent : null;
                if (next is null)
                {
                    if (retryIndex < 0)
                    {
                        return false;
                    }

                    i = retryIndex;
                    next = FindAncestor(retryFrom, _compounds[i + 1]);
                    if (next is null)
                    {
                        return false;
                    }

                    retryFrom = next.Parent;
                }
            }
            else
            {
                next = FindAncestor(current.Parent, _compounds[i + 1]);
                if (next is null)
                {
                    return false;
                }

                retryIndex = i;
                retryFrom = next.Parent;
            }

            current = next;
            i++;
        }

        return true;
    }

    private static HtmlElement? FindAncestor(HtmlElement? from, CssCompound compound)
    {
        for (var ancestor = from; ancestor is not null; ancestor = ancestor.Parent)
        {
            if (compound.Matches(ancestor))
            {
                return ancestor;
            }
        }

        return null;
    }

    private static CssSelector? Parse(string text)
    {
        var compounds = new List<CssCompound>();
        var child = new List<bool>();
        var i = SkipSpace(text, 0);
        while (true)
        {
            var compound = ParseCompound(text, ref i);
            if (compound is null)
            {
                return null;
            }

            compounds.Add(compound);
            var afterCompound = i;
            i = SkipSpace(text, i);
            if (i == text.Length)
            {
                break;
            }

            if (text[i] == '>')
            {
                child.Add(true);
                i = SkipSpace(text, i + 1);
            }
            else if (i > afterCompound)
            {
                child.Add(false);
            }
            else
            {
                return null;
            }
        }

        compounds.Reverse();
        child.Reverse();
        return new CssSelector([.. compounds], [.. child]);
    }

    private static CssCompound? ParseCompound(string text, ref int i)
    {
        string? type = null;
        var any = false;
        if (i < text.Length && text[i] == '*')
        {
            any = true;
            i++;
        }
        else if (ReadIdent(text, ref i) is { } name)
        {
            type = CssValues.Lower(name);
        }

        var ids = new List<string>();
        var classes = new List<string>();
        var root = false;
        while (i < text.Length && text[i] is '#' or '.' or ':')
        {
            if (text[i] == ':')
            {
                var at = i + 1;
                if (ReadIdent(text, ref at) is not { } pseudo || !string.Equals(pseudo, "root", StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }

                root = true;
                i = at;
                continue;
            }

            var list = text[i] == '#' ? ids : classes;
            i++;
            if (ReadIdent(text, ref i) is not { } value)
            {
                return null;
            }

            list.Add(value);
        }

        return type is null && !any && !root && ids.Count == 0 && classes.Count == 0
            ? null
            : new CssCompound(type, [.. ids], [.. classes], root);
    }

    // An identifier without escapes (CSS Syntax 3, 4.3.9).
    private static string? ReadIdent(string text, ref int i)
    {
        var start = i;
        var j = i;
        if (j < text.Length && text[j] == '-')
        {
            j++;
        }

        if (j >= text.Length || !(IsNameStart(text[j]) || (j > start && text[j] == '-')))
        {
            return null;
        }

        while (j < text.Length && (IsNameStart(text[j]) || char.IsAsciiDigit(text[j]) || text[j] == '-'))
        {
            j++;
        }

        i = j;
        return text[start..j];
    }

    private static bool IsNameStart(char c) => char.IsAsciiLetter(c) || c == '_' || c >= 0x80;

    private static int SkipSpace(string text, int i)
    {
        while (i < text.Length && CssValues.IsSpace(text[i]))
        {
            i++;
        }

        return i;
    }
}
