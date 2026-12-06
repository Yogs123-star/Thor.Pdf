// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

namespace Thor.Pdf.Html;

/// <summary>
/// Builds the tree from the tokens, with the rules of the HTML Living Standard (13.2.6) that shape ordinary pages:
/// implied <c>html</c>, <c>head</c> and <c>body</c>; void elements; paragraphs, list items, definitions, headings,
/// options and table parts closed by what follows them; <c>tbody</c> and <c>tr</c> implied in tables; end tags that
/// close what is open inside them, within their scope. Inside <c>svg</c> (13.2.6.5), elements are kept as written,
/// <c>/&gt;</c> closing them, until an HTML element such as <c>p</c> or <c>div</c> breaks out of it.
/// </summary>
/// <remarks>
/// shortcut: no adoption agency (misnested formatting such as <c>&lt;b&gt;&lt;i&gt;&lt;/b&gt;</c> just closes both,
/// later text is no longer bold or italic), no foster parenting (text or a <c>div</c> written straight in a table stays
/// in it), no MathML, no HTML inside <c>foreignObject</c>, no templates; upgrade when real pages need them.
/// </remarks>
internal sealed class HtmlTreeBuilder(HtmlTokenizer tokenizer)
{
    private static readonly HashSet<string> Void =
    [
        "area", "base", "basefont", "bgsound", "br", "col", "embed", "frame", "hr", "img", "input", "keygen", "link",
        "meta", "param", "source", "track", "wbr",
    ];

    private static readonly HashSet<string> HeadElements =
        ["base", "basefont", "bgsound", "link", "meta", "noframes", "script", "style", "title"];

    private static readonly HashSet<string> ClosesParagraph =
    [
        "address", "article", "aside", "blockquote", "center", "details", "dialog", "dir", "div", "dl", "dd", "dt",
        "fieldset", "figcaption", "figure", "footer", "form", "h1", "h2", "h3", "h4", "h5", "h6", "header", "hgroup",
        "hr", "li", "listing", "main", "menu", "nav", "ol", "p", "pre", "section", "summary", "table", "ul", "xmp",
    ];

    // The special elements (13.2.4.2): an end tag of another name gives up when it meets one (13.2.6.4.7, any other end
    // tag), so </span> never closes the div it is written in.
    private static readonly HashSet<string> Special =
    [
        "address", "applet", "area", "article", "aside", "base", "basefont", "bgsound", "blockquote", "body", "br",
        "button", "caption", "center", "col", "colgroup", "dd", "details", "dir", "div", "dl", "dt", "embed", "fieldset",
        "figcaption", "figure", "footer", "form", "frame", "frameset", "h1", "h2", "h3", "h4", "h5", "h6", "head",
        "header", "hgroup", "hr", "html", "iframe", "img", "input", "keygen", "li", "link", "listing", "main", "marquee",
        "menu", "meta", "nav", "noembed", "noframes", "noscript", "object", "ol", "p", "param", "plaintext", "pre",
        "script", "search", "section", "select", "source", "style", "summary", "table", "tbody", "td", "template",
        "textarea", "tfoot", "th", "thead", "title", "tr", "track", "ul", "wbr", "xmp",
    ];

    private static readonly HashSet<string> Headings = ["h1", "h2", "h3", "h4", "h5", "h6"];

    private static readonly HashSet<string> TableStructure = ["table", "thead", "tbody", "tfoot", "tr"];

    // The HTML start tags that end foreign content (13.2.6.5), font only with a color, face or size.
    private static readonly HashSet<string> BreaksOutOfSvg =
    [
        "b", "big", "blockquote", "body", "br", "center", "code", "dd", "div", "dl", "dt", "em", "embed", "h1", "h2",
        "h3", "h4", "h5", "h6", "head", "hr", "i", "img", "li", "listing", "menu", "meta", "nobr", "ol", "p", "pre",
        "ruby", "s", "small", "span", "strong", "strike", "sub", "sup", "table", "tt", "u", "ul", "var",
    ];

    // Scopes (13.2.4.2): the search for an open element to close stops at these.
    // foreignobject, desc and title: the SVG elements whose contents are HTML, title harmless for HTML's own.
    private static readonly HashSet<string> DefaultScope =
        ["applet", "caption", "marquee", "object", "table", "td", "template", "th", "foreignobject", "desc", "title"];

    private static readonly HashSet<string> ButtonScope = [.. DefaultScope, "button"];
    private static readonly HashSet<string> ListScope = [.. DefaultScope, "ol", "ul"];
    private static readonly HashSet<string> DefinitionScope = [.. DefaultScope, "dl"];
    private static readonly HashSet<string> TableScope = ["table", "template"];
    private static readonly HashSet<string> RowScope = ["table", "template", "tr"];

    private readonly List<HtmlElement> _open = [];

    // Elements opened past the depth limit and not pushed: their own end tags must not close real ancestors.
    private readonly Stack<string> _flattened = new();
    private bool _inBody;
    private bool _skipNewline;

    public HtmlElement Root { get; } = new("html", []);

    public HtmlElement Head { get; } = new("head", []);

    public HtmlElement Body { get; } = new("body", []);

    private HtmlElement Current => _open[^1];

    public void Build()
    {
        Root.Append(Head);
        Root.Append(Body);
        _open.Add(Root);
        _open.Add(Head);
        for (var token = tokenizer.Next(); token.Kind != HtmlTokenKind.EndOfFile; token = tokenizer.Next())
        {
            var skipNewline = _skipNewline;
            _skipNewline = false;
            switch (token.Kind)
            {
                case HtmlTokenKind.Text:
                    // A newline right after <pre> or <textarea> is not content (13.2.6.4.7).
                    AddText(skipNewline && token.Value.StartsWith('\n') ? token.Value[1..] : token.Value);
                    break;
                case HtmlTokenKind.StartTag:
                    StartTag(token.Value, token.Attributes, token.SelfClosing);
                    break;
                default:
                    EndTag(token.Value);
                    break;
            }

            tokenizer.InForeignContent = InSvg;
        }
    }

    private static bool IsWhitespace(string text)
    {
        foreach (var c in text)
        {
            if (c is not (' ' or '\t' or '\n' or '\f'))
            {
                return false;
            }
        }

        return true;
    }

    private void AddText(string text)
    {
        if (text.Length == 0)
        {
            return;
        }

        if (!_inBody && Current == Head)
        {
            if (IsWhitespace(text))
            {
                return;
            }

            EnterBody();
        }

        // White space between rows and cells is layout of the source, not content.
        if (TableStructure.Contains(Current.Name) && IsWhitespace(text))
        {
            return;
        }

        Current.AppendText(text);
    }

    private void EnterBody()
    {
        if (_inBody)
        {
            return;
        }

        _inBody = true;
        _open.RemoveRange(1, _open.Count - 1);
        _open.Add(Body);
    }

    // Whether the current node is an SVG element whose contents are SVG: the HTML in a foreignObject, desc or title
    // (13.2.6.5, HTML integration points) is read as HTML, inside it.
    private bool InSvg => Current.IsSvg && Current.Name is not ("foreignobject" or "desc" or "title");

    // Where the run of open SVG elements at the top of the stack starts; SVG elements are only ever under other SVG
    // elements or an integration point, so the search stops at the first HTML element.
    private int SvgStart()
    {
        var i = _open.Count;
        while (i > 0 && _open[i - 1].IsSvg)
        {
            i--;
        }

        return i;
    }

    private void StartTag(string name, IReadOnlyList<HtmlAttribute> attributes, bool selfClosing = false)
    {
        if (InSvg)
        {
            var svg = SvgStart();
            if (!BreaksOutOfSvg.Contains(name) &&
                !(name == "font" && attributes.Any(a => a.Name is "color" or "face" or "size")))
            {
                InsertSvg(name, attributes, selfClosing);
                return;
            }

            _open.RemoveRange(svg, _open.Count - svg);
        }

        if (name == "svg")
        {
            if (!_inBody)
            {
                EnterBody();
            }

            InsertSvg(name, attributes, selfClosing);
            return;
        }

        switch (name)
        {
            case "html":
                Root.MergeAttributes(attributes);
                return;
            case "head":
                return;
            case "body":
                EnterBody();
                Body.MergeAttributes(attributes);
                return;
        }

        if (!_inBody && !HeadElements.Contains(name))
        {
            EnterBody();
        }

        CloseImplied(name);
        Insert(name, attributes);
        _skipNewline = name is "pre" or "listing" or "textarea";
    }

    private void Insert(string name, IReadOnlyList<HtmlAttribute> attributes)
    {
        var element = new HtmlElement(name, attributes);
        Current.Append(element);
        if (Void.Contains(name))
        {
            return;
        }

        if (_open.Count < HtmlDocument.MaxDepth)
        {
            _open.Add(element);
        }
        else
        {
            _flattened.Push(name);
        }
    }

    private void InsertSvg(string name, IReadOnlyList<HtmlAttribute> attributes, bool selfClosing)
    {
        var element = new HtmlElement(name, attributes) { IsSvg = true };
        Current.Append(element);
        if (selfClosing)
        {
            return;
        }

        if (_open.Count < HtmlDocument.MaxDepth)
        {
            _open.Add(element);
        }
        else
        {
            _flattened.Push(name);
        }
    }

    // The end tags a start tag implies (13.2.6.4.7, 13.2.6.4.9 to 13.2.6.4.15).
    private void CloseImplied(string name)
    {
        if (ClosesParagraph.Contains(name))
        {
            Close("p", ButtonScope);
        }

        switch (name)
        {
            case "li":
                Close("li", ListScope);
                break;
            case "dd" or "dt":
                Close("dd", DefinitionScope);
                Close("dt", DefinitionScope);
                break;
            case "h1" or "h2" or "h3" or "h4" or "h5" or "h6" when Headings.Contains(Current.Name):
                _open.RemoveAt(_open.Count - 1);
                break;
            case "a" or "button":
                Close(name, DefaultScope);
                break;
            case "option" when Current.Name == "option":
                _open.RemoveAt(_open.Count - 1);
                break;
            case "optgroup":
                Close("option", DefaultScope);
                Close("optgroup", DefaultScope);
                break;
            case "thead" or "tbody" or "tfoot":
                CloseTableSection();
                break;
            case "tr":
                Close("tr", TableScope);
                if (Current.Name == "table")
                {
                    Insert("tbody", []);
                }

                break;
            case "td" or "th":
                Close("td", RowScope);
                Close("th", RowScope);
                if (Current.Name == "table")
                {
                    Insert("tbody", []);
                }

                if (Current.Name is "tbody" or "thead" or "tfoot")
                {
                    Insert("tr", []);
                }

                break;
        }
    }

    private void CloseTableSection()
    {
        Close("thead", TableScope);
        Close("tbody", TableScope);
        Close("tfoot", TableScope);
    }

    private void EndTag(string name)
    {
        if (_flattened.Count > 0 && _flattened.Peek() == name)
        {
            _flattened.Pop();
            return;
        }

        // In svg, an end tag closes the nearest open svg element of its name; </p> and </br> leave the svg, and any other
        // end tag is read as in HTML.
        if (Current.IsSvg)
        {
            var svg = SvgStart();
            if (name is "p" or "br")
            {
                _open.RemoveRange(svg, _open.Count - svg);
            }

            for (var i = _open.Count - 1; i >= svg; i--)
            {
                if (_open[i].Name == name)
                {
                    _open.RemoveRange(i, _open.Count - i);
                    return;
                }
            }
        }

        switch (name)
        {
            case "html" or "body" or "head":
                return; // what follows still goes in the body, as in a browser
            case "br":
                StartTag("br", []);
                return;
            case "p":
                if (!Close("p", ButtonScope))
                {
                    EnterBody();
                    Current.Append(new HtmlElement("p", [])); // a lone </p> is an empty paragraph
                }

                return;
            case "h1" or "h2" or "h3" or "h4" or "h5" or "h6":
                // Any heading end tag closes the open heading, whatever its level.
                var heading = _open.FindLast(e => Headings.Contains(e.Name));
                if (heading is not null)
                {
                    Close(heading.Name, DefaultScope);
                }

                return;
            case "li":
                Close(name, ListScope);
                return;
            case "dd" or "dt":
                Close(name, DefinitionScope);
                return;
            default:
                Close(name, TableStructure.Contains(name) ? TableScope : Special.Contains(name) ? DefaultScope : Special);
                return;
        }
    }

    // Pops the stack up to and including the nearest open element of that name, unless a scope boundary comes first.
    // The html and body (or head) elements at the bottom are never closed.
    private bool Close(string name, HashSet<string> scope)
    {
        for (var i = _open.Count - 1; i >= 2; i--)
        {
            var open = _open[i].Name;
            if (open == name)
            {
                _open.RemoveRange(i, _open.Count - i);
                return true;
            }

            if (scope.Contains(open))
            {
                return false;
            }
        }

        return false;
    }
}
