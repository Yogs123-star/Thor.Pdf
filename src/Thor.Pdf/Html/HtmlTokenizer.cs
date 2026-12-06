// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

namespace Thor.Pdf.Html;

internal enum HtmlTokenKind
{
    StartTag,
    EndTag,
    Text,
    EndOfFile,
}

/// <summary>A token: a start or end tag (its name in <see cref="Value"/>), or a run of decoded text.</summary>
internal readonly record struct HtmlToken(HtmlTokenKind Kind, string Value, IReadOnlyList<HtmlAttribute> Attributes, bool SelfClosing);

/// <summary>
/// Splits HTML into tags and texts the way a browser does (HTML Living Standard, 13.2.5), never failing: comments,
/// doctypes and processing instructions are skipped, a <c>&lt;</c> that starts no tag is text, a tag cut by the end
/// of the input is dropped. The contents of <c>script</c>, <c>style</c> and the like are kept raw, those of
/// <c>title</c> and <c>textarea</c> with their references decoded.
/// </summary>
internal sealed class HtmlTokenizer(string html)
{
    private static readonly IReadOnlyList<HtmlAttribute> NoAttributes = [];

    // Line breaks normalised (13.2.3.5); a NUL is replaced as in every state that does not drop it.
    private readonly string _html = html.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Replace('\0', '�');
    private int _position;
    private string? _rawTextElement;

    // The current tag's attributes and their names, cleared for each tag rather than allocated for it: a start tag's
    // attributes are only valid until the next call to Next, and the tree builder copies them into the element.
    private readonly List<HtmlAttribute> _attributes = [];
    private readonly HashSet<string> _attributeNames = new(StringComparer.Ordinal);
    private bool _rawTextDecoded;

    /// <summary>
    /// Whether the tree builder is inside an <c>svg</c>: no element's contents are raw text there, and a
    /// <c>&lt;![CDATA[</c> section is text.
    /// </summary>
    public bool InForeignContent { get; set; }

    /// <summary>The next token; <see cref="HtmlTokenKind.EndOfFile"/> once the input is consumed, and after.</summary>
    /// <returns>The token.</returns>
    public HtmlToken Next()
    {
        while (_position < _html.Length)
        {
            if (_rawTextElement is not null)
            {
                var raw = RawText();
                if (raw.Length > 0)
                {
                    return Text(raw);
                }

                continue;
            }

            var start = _position;
            if (_html[start] == '<')
            {
                var markup = Markup();
                if (markup is { } token)
                {
                    return token;
                }

                if (_position > start)
                {
                    continue; // a comment, doctype or dropped tag
                }
            }

            // Text up to the next '<', a '<' that starts nothing included.
            var end = _html.IndexOf('<', start + 1);
            _position = end < 0 ? _html.Length : end;
            return Text(HtmlEntities.Decode(_html[start.._position], inAttribute: false));
        }

        return new HtmlToken(HtmlTokenKind.EndOfFile, string.Empty, NoAttributes, false);
    }

    private static HtmlToken Text(string text) => new(HtmlTokenKind.Text, text, NoAttributes, false);

    private static bool IsSpace(char c) => c is ' ' or '\t' or '\n' or '\f';

    // ASCII only, as the standard says: a Kelvin sign must not turn into a 'k'.
    internal static string AsciiLower(string name) =>
        name.AsSpan().ContainsAnyInRange('A', 'Z') ? string.Create(name.Length, name, static (span, source) =>
        {
            for (var i = 0; i < span.Length; i++)
            {
                span[i] = char.IsAsciiLetterUpper(source[i]) ? (char)(source[i] | 0x20) : source[i];
            }
        }) : name;

    private char At(int index) => index < _html.Length ? _html[index] : '\0';

    // At a '<': a tag token, or null with the position moved past skipped markup, or unmoved for a literal '<'.
    private HtmlToken? Markup()
    {
        var next = At(_position + 1);
        if (char.IsAsciiLetter(next))
        {
            return Tag(_position + 1, end: false);
        }

        switch (next)
        {
            case '/' when char.IsAsciiLetter(At(_position + 2)):
                return Tag(_position + 2, end: true);
            case '/' when At(_position + 2) == '>':
                _position += 3;
                return null;
            case '/' when _position + 2 < _html.Length:
            case '?':
                SkipPast(">", _position + 2);
                return null;
            case '!' when InForeignContent && string.CompareOrdinal(_html, _position, "<![CDATA[", 0, 9) == 0:
                var end = _html.IndexOf("]]>", _position + 9, StringComparison.Ordinal);
                var text = _html[(_position + 9)..(end < 0 ? _html.Length : end)];
                _position = end < 0 ? _html.Length : end + 3;
                return Text(text);
            case '!' when string.CompareOrdinal(_html, _position, "<!--", 0, 4) == 0:
                SkipComment();
                return null;
            case '!':
                SkipPast(">", _position + 2);
                return null;
            default:
                return null;
        }
    }

    private void SkipPast(string terminator, int from)
    {
        var end = _html.IndexOf(terminator, from, StringComparison.Ordinal);
        _position = end < 0 ? _html.Length : end + terminator.Length;
    }

    private void SkipComment()
    {
        var body = _position + 4;
        if (At(body) == '>')
        {
            _position = body + 1; // <!-->
            return;
        }

        if (At(body) == '-' && At(body + 1) == '>')
        {
            _position = body + 2; // <!--->
            return;
        }

        var end = _html.IndexOf("--", body, StringComparison.Ordinal);
        while (end >= 0)
        {
            if (At(end + 2) == '>')
            {
                _position = end + 3;
                return;
            }

            if (At(end + 2) == '!' && At(end + 3) == '>')
            {
                _position = end + 4;
                return;
            }

            end = _html.IndexOf("--", end + 1, StringComparison.Ordinal);
        }

        _position = _html.Length;
    }

    private HtmlToken? Tag(int nameStart, bool end)
    {
        var position = nameStart;
        while (position < _html.Length && !IsSpace(_html[position]) && _html[position] is not '/' and not '>')
        {
            position++;
        }

        var name = AsciiLower(_html[nameStart..position]);
        var attributes = _attributes;
        attributes.Clear();
        _attributeNames.Clear();
        var selfClosing = false;
        while (true)
        {
            while (position < _html.Length && IsSpace(_html[position]))
            {
                position++;
            }

            if (position >= _html.Length)
            {
                _position = _html.Length; // a tag cut by the end of the input is dropped
                return null;
            }

            var c = _html[position];
            if (c == '>')
            {
                position++;
                break;
            }

            if (c == '/')
            {
                position++;
                if (At(position) == '>')
                {
                    selfClosing = true;
                    position++;
                    break;
                }

                continue;
            }

            if (!Attribute(ref position, attributes, _attributeNames))
            {
                _position = _html.Length;
                return null;
            }
        }

        _position = position;
        if (end)
        {
            return new HtmlToken(HtmlTokenKind.EndTag, name, NoAttributes, false);
        }

        switch (InForeignContent ? null : name)
        {
            case "script" or "style" or "xmp" or "iframe" or "noembed" or "noframes":
                _rawTextElement = name;
                _rawTextDecoded = false;
                break;
            case "title" or "textarea":
                _rawTextElement = name;
                _rawTextDecoded = true;
                break;
        }

        return new HtmlToken(HtmlTokenKind.StartTag, name, attributes, selfClosing);
    }

    // Reads one attribute; false when the input ends inside a quoted value.
    private bool Attribute(ref int position, List<HtmlAttribute> attributes, HashSet<string> names)
    {
        var nameStart = position;
        position++; // the first character may be '=' (13.2.5.32)
        while (position < _html.Length && !IsSpace(_html[position]) && _html[position] is not '/' and not '>' and not '=')
        {
            position++;
        }

        var name = AsciiLower(_html[nameStart..position]);
        var afterName = position;
        while (position < _html.Length && IsSpace(_html[position]))
        {
            position++;
        }

        var value = string.Empty;
        if (At(position) == '=')
        {
            position++;
            while (position < _html.Length && IsSpace(_html[position]))
            {
                position++;
            }

            var quote = At(position);
            if (quote is '"' or '\'')
            {
                var close = _html.IndexOf(quote, position + 1);
                if (close < 0)
                {
                    return false;
                }

                value = HtmlEntities.Decode(_html[(position + 1)..close], inAttribute: true);
                position = close + 1;
            }
            else
            {
                var valueStart = position;
                while (position < _html.Length && !IsSpace(_html[position]) && _html[position] != '>')
                {
                    position++;
                }

                value = HtmlEntities.Decode(_html[valueStart..position], inAttribute: true);
            }
        }
        else
        {
            position = afterName; // the next attribute starts after the spaces, read again by the caller
        }

        if (names.Add(name))
        {
            attributes.Add(new HtmlAttribute(name, value));
        }

        return true;
    }

    // The contents of a raw text element up to its end tag, which is left for Next to read.
    private string RawText()
    {
        var element = _rawTextElement!;
        var start = _position;
        var end = _html.IndexOf("</", start, StringComparison.Ordinal);
        while (end >= 0)
        {
            var after = end + 2 + element.Length;
            if (after <= _html.Length
                && string.Compare(_html, end + 2, element, 0, element.Length, StringComparison.OrdinalIgnoreCase) == 0
                && (IsSpace(At(after)) || At(after) is '/' or '>'))
            {
                break;
            }

            end = _html.IndexOf("</", end + 2, StringComparison.Ordinal);
        }

        _position = end < 0 ? _html.Length : end;
        _rawTextElement = null;
        var text = _html[start.._position];
        return _rawTextDecoded ? HtmlEntities.Decode(text, inAttribute: false) : text;
    }
}
