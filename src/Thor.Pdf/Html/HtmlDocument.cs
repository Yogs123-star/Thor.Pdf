// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

namespace Thor.Pdf.Html;

/// <summary>
/// An HTML document parsed into a tree, as tolerant as a browser: any input gives a tree with <c>html</c>,
/// <c>head</c> and <c>body</c>, the end tags a browser implies are implied, and stray end tags are ignored.
/// </summary>
internal sealed class HtmlDocument
{
    /// <summary>
    /// The deepest an element is nested; deeper elements become siblings at that depth, as browsers do, so that whoever
    /// walks the tree recursively stays within its stack.
    /// </summary>
    internal const int MaxDepth = 512;

    private HtmlDocument(HtmlElement root, HtmlElement head, HtmlElement body)
    {
        Root = root;
        Head = head;
        Body = body;
    }

    /// <summary>The <c>html</c> element.</summary>
    public HtmlElement Root { get; }

    /// <summary>The <c>head</c> element: title, styles, metadata.</summary>
    public HtmlElement Head { get; }

    /// <summary>The <c>body</c> element: everything to lay out.</summary>
    public HtmlElement Body { get; }

    /// <summary>Parses HTML.</summary>
    /// <param name="html">The markup; never rejected.</param>
    /// <returns>The document.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="html"/> is null.</exception>
    public static HtmlDocument Parse(string html)
    {
        ArgumentNullException.ThrowIfNull(html);
        var builder = new HtmlTreeBuilder(new HtmlTokenizer(html));
        builder.Build();
        return new HtmlDocument(builder.Root, builder.Head, builder.Body);
    }
}
