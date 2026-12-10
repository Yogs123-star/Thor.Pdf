// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

namespace Thor.Pdf.Html;

/// <summary>
/// A compound selector: a type or <c>*</c>, then ids, classes, attribute selectors and pseudo-classes, all to be
/// matched by one element.
/// </summary>
/// <param name="Type">The element name in ASCII lower case, or null for any element.</param>
/// <param name="Ids">The ids, matched case-sensitively.</param>
/// <param name="Classes">The classes, matched case-sensitively.</param>
/// <param name="Conditions">The attribute selectors and pseudo-classes.</param>
/// <param name="Weight">What the conditions add to the specificity: ids, classes, types.</param>
internal sealed record CssCompound(string? Type, string[] Ids, string[] Classes, Func<HtmlElement, bool>[] Conditions, (int Ids, int Classes, int Types) Weight)
{
    public bool Matches(HtmlElement element)
    {
        if (Type is not null && Type != element.Name)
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
                if (!Classes.All(set.Contains))
                {
                    return false;
                }
            }
            else if (!HasClass(classes, Classes[0]))
            {
                return false;
            }
        }

        foreach (var condition in Conditions)
        {
            if (!condition(element))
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
/// A complex selector (Selectors 4): compounds joined by the descendant (white space), child (<c>&gt;</c>), next-sibling
/// (<c>+</c>) and subsequent-sibling (<c>~</c>) combinators. Attribute selectors and the structural and state
/// pseudo-classes are read (<c>:hover</c>, <c>:focus</c> and the like never match a printed page); pseudo-elements and
/// escapes are not: a selector holding one is invalid, and so is the rule holding it, as in a browser that does not
/// know them.
/// </summary>
internal sealed class CssSelector
{
    // Rightmost compound first: matching starts at the element and walks up its ancestors.
    private readonly CssCompound[] _compounds;

    // _combinators[i] joins _compounds[i] to _compounds[i + 1], which is left of it: ' ', '>', '+' or '~'.
    private readonly char[] _combinators;
    private readonly bool _hasSiblings;

    private CssSelector(CssCompound[] compounds, char[] combinators)
    {
        _compounds = compounds;
        _combinators = combinators;
        _hasSiblings = combinators.Any(c => c is '+' or '~');
        int ids = 0, classes = 0, types = 0;
        foreach (var compound in compounds)
        {
            ids += compound.Ids.Length + compound.Weight.Ids;
            classes += compound.Classes.Length + compound.Weight.Classes;
            types += (compound.Type is null ? 0 : 1) + compound.Weight.Types;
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
        foreach (var part in SplitTopLevel(text, ',').Select(p => p.Trim()).Distinct(StringComparer.Ordinal))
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

        return _hasSiblings ? MatchesFrom(0, element, null) : MatchesUpward(element);
    }

    /// <summary>
    /// Descendant and child combinators only. Right to left; when a child combinator fails, only the last descendant
    /// combinator is retried, higher up: an earlier one cannot help, so matching stays linear in depth.
    /// </summary>
    private bool MatchesUpward(HtmlElement element)
    {
        var current = element;
        var retryIndex = -1;
        HtmlElement? retryFrom = null;
        var i = 0;
        while (i < _compounds.Length - 1)
        {
            HtmlElement? next;
            if (_combinators[i] == '>')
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

    /// <summary>
    /// Any combinators: whether the compounds left of <paramref name="index"/> match from <paramref name="element"/>,
    /// which matched it. Each (compound, element) pair that failed is remembered, so the search stays polynomial.
    /// </summary>
    private bool MatchesFrom(int index, HtmlElement element, HashSet<(int, HtmlElement)>? failed)
    {
        if (index == _compounds.Length - 1)
        {
            return true;
        }

        if (failed?.Contains((index, element)) == true)
        {
            return false;
        }

        var next = _compounds[index + 1];
        var found = false;
        switch (_combinators[index])
        {
            case '>':
                found = element.Parent is { } parent && next.Matches(parent) && MatchesFrom(index + 1, parent, failed ??= []);
                break;
            case ' ':
                for (var ancestor = element.Parent; ancestor is not null && !found; ancestor = ancestor.Parent)
                {
                    found = next.Matches(ancestor) && MatchesFrom(index + 1, ancestor, failed ??= []);
                }

                break;
            case '+':
                found = Previous(element) is { } previous && next.Matches(previous) && MatchesFrom(index + 1, previous, failed ??= []);
                break;
            default:
                for (var sibling = Previous(element); sibling is not null && !found; sibling = Previous(sibling))
                {
                    found = next.Matches(sibling) && MatchesFrom(index + 1, sibling, failed ??= []);
                }

                break;
        }

        if (!found)
        {
            (failed ??= []).Add((index, element));
        }

        return found;
    }

    private static HtmlElement? Previous(HtmlElement element)
    {
        if (element.Parent is not { } parent)
        {
            return null;
        }

        var siblings = parent.ElementChildren;
        return element.ElementIndex > 0 ? siblings[element.ElementIndex - 1] : null;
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
        var combinators = new List<char>();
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

            if (text[i] is '>' or '+' or '~')
            {
                combinators.Add(text[i]);
                i = SkipSpace(text, i + 1);
            }
            else if (i > afterCompound)
            {
                combinators.Add(' ');
            }
            else
            {
                return null;
            }
        }

        compounds.Reverse();
        combinators.Reverse();
        return new CssSelector([.. compounds], [.. combinators]);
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
        var conditions = new List<Func<HtmlElement, bool>>();
        var weight = (Ids: 0, Classes: 0, Types: 0);
        while (i < text.Length && text[i] is '#' or '.' or ':' or '[')
        {
            if (text[i] == '[')
            {
                if (ParseAttribute(text, ref i) is not { } attribute)
                {
                    return null;
                }

                conditions.Add(attribute);
                weight.Classes++;
                continue;
            }

            if (text[i] == ':')
            {
                if (ParsePseudoClass(text, ref i) is not { } pseudo)
                {
                    return null;
                }

                conditions.Add(pseudo.Condition);
                weight = (weight.Ids + pseudo.Weight.Ids, weight.Classes + pseudo.Weight.Classes, weight.Types + pseudo.Weight.Types);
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

        return type is null && !any && conditions.Count == 0 && ids.Count == 0 && classes.Count == 0
            ? null
            : new CssCompound(type, [.. ids], [.. classes], [.. conditions], weight);
    }

    /// <summary>
    /// Reads <c>[name]</c>, or <c>[name op value]</c> with op one of <c>= ~= |= ^= $= *=</c> and an optional <c>i</c>
    /// or <c>s</c> flag (Selectors 4, 6).
    /// </summary>
    private static Func<HtmlElement, bool>? ParseAttribute(string text, ref int i)
    {
        var j = SkipSpace(text, i + 1);
        if (ReadIdent(text, ref j) is not { } name)
        {
            return null;
        }

        j = SkipSpace(text, j);
        if (j < text.Length && text[j] == ']')
        {
            i = j + 1;
            return element => element.GetAttribute(name) is not null;
        }

        var op = j < text.Length && text[j] is '~' or '|' or '^' or '$' or '*' ? text[j++] : '=';
        if (j >= text.Length || text[j] != '=')
        {
            return null;
        }

        j = SkipSpace(text, j + 1);
        string? value;
        if (j < text.Length && text[j] is '"' or '\'')
        {
            var close = text.IndexOf(text[j], j + 1);
            if (close < 0)
            {
                return null;
            }

            value = text[(j + 1)..close];
            j = close + 1;
        }
        else
        {
            value = ReadIdent(text, ref j);
        }

        j = SkipSpace(text, j);
        var comparison = StringComparison.Ordinal;
        if (j < text.Length && text[j] is 'i' or 'I' or 's' or 'S')
        {
            comparison = text[j] is 'i' or 'I' ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            j = SkipSpace(text, j + 1);
        }

        if (value is null || j >= text.Length || text[j] != ']')
        {
            return null;
        }

        i = j + 1;
        return element => element.GetAttribute(name) is { } actual && op switch
        {
            '~' => value.Length > 0 && actual.Split((char[])[' ', '\t', '\n', '\r', '\f'], StringSplitOptions.RemoveEmptyEntries).Any(word => string.Equals(word, value, comparison)),
            '|' => string.Equals(actual, value, comparison) || actual.StartsWith(value + "-", comparison),
            '^' => value.Length > 0 && actual.StartsWith(value, comparison),
            '$' => value.Length > 0 && actual.EndsWith(value, comparison),
            '*' => value.Length > 0 && actual.Contains(value, comparison),
            _ => string.Equals(actual, value, comparison),
        };
    }

    /// <summary>Reads a pseudo-class, with its argument when it takes one; null for one not known, or a pseudo-element.</summary>
    private static (Func<HtmlElement, bool> Condition, (int Ids, int Classes, int Types) Weight)? ParsePseudoClass(string text, ref int i)
    {
        var at = i + 1;
        if (ReadIdent(text, ref at) is not { } raw)
        {
            return null; // A pseudo-element (::before) or nothing.
        }

        var name = CssValues.Lower(raw);
        var one = (0, 1, 0);
        if (at < text.Length && text[at] == '(')
        {
            var close = Closing(text, at);
            if (close < 0)
            {
                return null;
            }

            var argument = text[(at + 1)..close].Trim();
            i = close + 1;
            switch (name)
            {
                case "nth-child" or "nth-last-child" or "nth-of-type" or "nth-last-of-type":
                    if (Nth(argument) is not { } nth)
                    {
                        return null;
                    }

                    var last = name.Contains("last", StringComparison.Ordinal);
                    var ofType = name.EndsWith("of-type", StringComparison.Ordinal);
                    return (element => nth.Matches(Position(element, last, ofType)), one);
                case "not" or "is" or "where":
                    var compounds = SplitTopLevel(argument, ',').Select(part =>
                    {
                        var k = 0;
                        var trimmed = part.Trim();
                        var compound = ParseCompound(trimmed, ref k);
                        return compound is not null && k == trimmed.Length ? compound : null;
                    }).ToList();
                    if (compounds.Count == 0 || compounds.Any(c => c is null))
                    {
                        return null; // Complex selectors inside are not read.
                    }

                    // :not and :is weigh as their most specific argument, :where nothing.
                    var weight = name == "where" ? (0, 0, 0) : compounds.Select(c => Weigh(c!)).Max();
                    return name == "not"
                        ? (element => !compounds.Any(c => c!.Matches(element)), weight)
                        : (element => compounds.Any(c => c!.Matches(element)), weight);
                case "lang":
                    var language = argument.Trim('"', '\'');
                    return (element => Language(element) is { } lang
                        && (string.Equals(lang, language, StringComparison.OrdinalIgnoreCase) || lang.StartsWith(language + "-", StringComparison.OrdinalIgnoreCase)), one);
                default:
                    return null;
            }
        }

        i = at;
        Func<HtmlElement, bool>? condition = name switch
        {
            "root" => element => element.Parent is null,
            "first-child" => element => Position(element, last: false, ofType: false) == 1,
            "last-child" => element => Position(element, last: true, ofType: false) == 1,
            "only-child" => element => element.Parent is null || element.Parent.ElementChildren.Length == 1,
            "first-of-type" => element => Position(element, last: false, ofType: true) == 1,
            "last-of-type" => element => Position(element, last: true, ofType: true) == 1,
            "only-of-type" => element => Position(element, last: false, ofType: true) == 1 && Position(element, last: true, ofType: true) == 1,
            "empty" => element => element.Children.All(child => child is HtmlText { Text.Length: 0 }),
            "link" or "any-link" => element => element.Name is "a" or "area" && element.GetAttribute("href") is not null,
            "checked" => element => (element.Name == "input" && element.GetAttribute("checked") is not null) || (element.Name == "option" && element.GetAttribute("selected") is not null),
            "disabled" => element => IsFormControl(element) && element.GetAttribute("disabled") is not null,
            "enabled" => element => IsFormControl(element) && element.GetAttribute("disabled") is null,
            "required" => element => IsFormControl(element) && element.GetAttribute("required") is not null,
            "optional" => element => IsFormControl(element) && element.GetAttribute("required") is null,
            "read-only" => element => !(IsFormControl(element) && element.GetAttribute("readonly") is null && element.GetAttribute("disabled") is null),
            "read-write" => element => IsFormControl(element) && element.GetAttribute("readonly") is null && element.GetAttribute("disabled") is null,
            // States of an interactive page: a printed page is never hovered, focused, visited or targeted.
            "hover" or "focus" or "active" or "visited" or "focus-within" or "focus-visible" or "target" or "placeholder-shown" => _ => false,
            _ => null,
        };
        return condition is null ? null : (condition, one);
    }

    private static (int Ids, int Classes, int Types) Weigh(CssCompound compound) =>
        (compound.Ids.Length + compound.Weight.Ids, compound.Classes.Length + compound.Weight.Classes, (compound.Type is null ? 0 : 1) + compound.Weight.Types);

    private static bool IsFormControl(HtmlElement element) => element.Name is "input" or "select" or "textarea" or "button" or "option" or "fieldset";

    /// <summary>The <c>lang</c> of the element or its nearest ancestor that has one.</summary>
    private static string? Language(HtmlElement element)
    {
        for (var e = element; e is not null; e = e.Parent)
        {
            if (e.GetAttribute("lang") is { } lang)
            {
                return lang;
            }
        }

        return null;
    }

    /// <summary>The place of the element among its siblings (of its type when <paramref name="ofType"/>), from 1, counted from the end when <paramref name="last"/>.</summary>
    private static int Position(HtmlElement element, bool last, bool ofType)
    {
        if (element.Parent is not { } parent)
        {
            return 1;
        }

        var siblings = parent.ElementChildren;
        var index = element.ElementIndex;
        if (!ofType)
        {
            return last ? siblings.Length - index : index + 1;
        }

        var count = 1;
        if (last)
        {
            for (var k = index + 1; k < siblings.Length; k++)
            {
                count += siblings[k].Name == element.Name ? 1 : 0;
            }
        }
        else
        {
            for (var k = 0; k < index; k++)
            {
                count += siblings[k].Name == element.Name ? 1 : 0;
            }
        }

        return count;
    }

    /// <summary>An+B (CSS Syntax 3, 6): whether some n ≥ 0 gives the position.</summary>
    private readonly record struct NthPattern(int A, int B)
    {
        public bool Matches(int position) => A == 0 ? position == B : (position - B) % A == 0 && (position - B) / A >= 0;
    }

    private static NthPattern? Nth(string argument)
    {
        var text = string.Concat(argument.Where(c => !CssValues.IsSpace(c))).ToLowerInvariant();
        if (text == "odd")
        {
            return new NthPattern(2, 1);
        }

        if (text == "even")
        {
            return new NthPattern(2, 0);
        }

        var n = text.IndexOf('n', StringComparison.Ordinal);
        if (n < 0)
        {
            return int.TryParse(text, System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out var b) ? new NthPattern(0, b) : null;
        }

        var aText = text[..n];
        var a = aText switch
        {
            "" or "+" => 1,
            "-" => -1,
            _ => int.TryParse(aText, System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : (int?)null,
        };
        var rest = text[(n + 1)..];
        var offset = rest.Length == 0 ? 0
            : rest[0] is '+' or '-' && int.TryParse(rest, System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out var parsed) ? parsed
            : (int?)null;
        return a is { } slope && offset is { } start ? new NthPattern(slope, start) : null;
    }

    /// <summary>The index of the parenthesis closing the one at <paramref name="open"/>; -1 when there is none.</summary>
    private static int Closing(string text, int open)
    {
        var depth = 0;
        for (var k = open; k < text.Length; k++)
        {
            depth += text[k] switch { '(' => 1, ')' => -1, _ => 0 };
            if (depth == 0)
            {
                return k;
            }
        }

        return -1;
    }

    /// <summary>Splits on <paramref name="separator"/> outside parentheses, brackets and quotes.</summary>
    private static List<string> SplitTopLevel(string text, char separator)
    {
        var parts = new List<string>();
        var depth = 0;
        char? quote = null;
        var start = 0;
        for (var k = 0; k < text.Length; k++)
        {
            var c = text[k];
            if (quote is not null)
            {
                quote = c == quote ? null : quote;
            }
            else if (c is '"' or '\'')
            {
                quote = c;
            }
            else if (c is '(' or '[')
            {
                depth++;
            }
            else if (c is ')' or ']')
            {
                depth--;
            }
            else if (c == separator && depth == 0)
            {
                parts.Add(text[start..k]);
                start = k + 1;
            }
        }

        parts.Add(text[start..]);
        return parts;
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
