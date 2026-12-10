// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Text;

namespace Thor.Pdf.Html;

/// <summary>A node of a parsed HTML tree: an element or a run of text.</summary>
internal abstract class HtmlNode
{
    /// <summary>The element holding this node; null for the root.</summary>
    public HtmlElement? Parent { get; internal set; }
}

/// <summary>A run of text, its character references already decoded.</summary>
internal sealed class HtmlText(string text) : HtmlNode
{
    private readonly StringBuilder _text = new(text);
    private string? _value;

    /// <summary>The text, white space kept as written (collapsing it is for the layout).</summary>
    public string Text => _value ??= _text.ToString();

    // Texts split by skipped markup grow in place: concatenating would be quadratic on hostile input.
    internal void Append(string text)
    {
        _text.Append(text);
        _value = null;
    }
}

/// <summary>An attribute of an element.</summary>
/// <param name="Name">The name, in ASCII lower case.</param>
/// <param name="Value">The value, decoded; empty for an attribute written without one.</param>
internal readonly record struct HtmlAttribute(string Name, string Value);

/// <summary>An element: its name, attributes and children in document order.</summary>
internal sealed class HtmlElement : HtmlNode
{
    private readonly List<HtmlNode> _children = [];
    private readonly List<HtmlAttribute> _attributes;
    private HtmlElement[]? _elementChildren;

    internal HtmlElement(string name, IEnumerable<HtmlAttribute> attributes)
    {
        Name = name;
        _attributes = [.. attributes];
    }

    /// <summary>The tag name, in ASCII lower case.</summary>
    public string Name { get; }

    /// <summary>Whether the element is in the SVG namespace: <c>svg</c> and what is written inside it.</summary>
    public bool IsSvg { get; init; }

    /// <summary>The attributes in the order written; a repeated name keeps its first value.</summary>
    public IReadOnlyList<HtmlAttribute> Attributes => _attributes;

    /// <summary>The child elements and texts in document order.</summary>
    public IReadOnlyList<HtmlNode> Children => _children;

    /// <summary>The child elements in document order, each told its place (<see cref="ElementIndex"/>); made once, until a child is added.</summary>
    internal HtmlElement[] ElementChildren
    {
        get
        {
            if (_elementChildren is null)
            {
                var elements = _children.OfType<HtmlElement>().ToArray();
                for (var i = 0; i < elements.Length; i++)
                {
                    elements[i].ElementIndex = i;
                }

                _elementChildren = elements;
            }

            return _elementChildren;
        }
    }

    /// <summary>The place of this element among its parent's child elements, from 0; set by the parent's <see cref="ElementChildren"/>.</summary>
    internal int ElementIndex { get; private set; }

    /// <summary>The text of every descendant text node, concatenated in document order.</summary>
    public string TextContent
    {
        get
        {
            var text = new StringBuilder();
            foreach (var node in DescendantNodes())
            {
                if (node is HtmlText run)
                {
                    text.Append(run.Text);
                }
            }

            return text.ToString();
        }
    }

    /// <summary>The value of an attribute.</summary>
    /// <param name="name">The attribute name, in any case.</param>
    /// <returns>The value, or null when the element has no such attribute.</returns>
    public string? GetAttribute(string name)
    {
        foreach (var attribute in _attributes)
        {
            if (string.Equals(attribute.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return attribute.Value;
            }
        }

        return null;
    }

    /// <summary>The descendant elements in document order, this one excluded.</summary>
    /// <returns>The elements.</returns>
    public IEnumerable<HtmlElement> Descendants() => DescendantNodes().OfType<HtmlElement>();

    internal void Append(HtmlNode node)
    {
        node.Parent = this;
        _children.Add(node);
        _elementChildren = null;
    }

    // A comment or a dropped tag between two texts leaves one text node, as in a browser.
    internal void AppendText(string text)
    {
        if (_children.Count > 0 && _children[^1] is HtmlText last)
        {
            last.Append(text);
        }
        else
        {
            Append(new HtmlText(text));
        }
    }

    internal void MergeAttributes(IEnumerable<HtmlAttribute> attributes)
    {
        var names = _attributes.Select(a => a.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var attribute in attributes)
        {
            if (names.Add(attribute.Name))
            {
                _attributes.Add(attribute);
            }
        }
    }

    // Iterative: a deep tree must not overflow the stack of whoever walks it.
    private IEnumerable<HtmlNode> DescendantNodes()
    {
        var pending = new Stack<HtmlNode>();
        for (var i = _children.Count - 1; i >= 0; i--)
        {
            pending.Push(_children[i]);
        }

        while (pending.Count > 0)
        {
            var node = pending.Pop();
            yield return node;
            if (node is HtmlElement element)
            {
                for (var i = element._children.Count - 1; i >= 0; i--)
                {
                    pending.Push(element._children[i]);
                }
            }
        }
    }
}
