// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Thor.Pdf.Document;

/// <summary>How a document property is written in XMP (XMP Specification Part 1 and 2; ISO 32000-1, 14.3.2).</summary>
internal enum XmpKind
{
    /// <summary>A simple text value.</summary>
    Text,

    /// <summary>A language alternative, <c>rdf:Alt</c>, whose <c>x-default</c> item is the value.</summary>
    Alternative,

    /// <summary>An ordered array, <c>rdf:Seq</c>, written with one item.</summary>
    Sequence,

    /// <summary>A date, in the ISO 8601 form of XMP.</summary>
    Date,
}

/// <summary>An XMP property: its namespace, the prefix used when it is added, its name and its kind.</summary>
internal sealed record XmpProperty(string Namespace, string Prefix, string Name, XmpKind Kind)
{
    public const string DublinCore = "http://purl.org/dc/elements/1.1/";
    public const string Pdf = "http://ns.adobe.com/pdf/1.3/";
    public const string Basic = "http://ns.adobe.com/xap/1.0/";

    public XName XName => XName.Get(Name, Namespace);
}

/// <summary>Reads and changes properties of an XMP packet, the document's /Metadata stream (ISO 32000-1, 14.3.2).</summary>
internal static class XmpPacket
{
    private static readonly XNamespace Rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
    private static readonly XName XmlLang = XNamespace.Xml + "lang";

    /// <summary>
    /// Parses a packet, without any DTD or external entity; null when it is not well-formed XML.
    /// </summary>
    public static XDocument? Load(byte[] packet)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreComments = false };
        try
        {
            using var reader = XmlReader.Create(new MemoryStream(packet), settings);
            return XDocument.Load(reader, LoadOptions.PreserveWhitespace);
        }
        catch (XmlException)
        {
            return null;
        }
    }

    /// <summary>
    /// The value of <paramref name="property"/>, written as an attribute or as an element of a top-level description of
    /// the first <c>rdf:RDF</c> element; null when absent.
    /// </summary>
    public static string? Read(XDocument packet, XmpProperty property)
    {
        if (FirstHolding(Descriptions(packet), property) is not { } description)
        {
            return null;
        }

        return description.Attribute(property.XName)?.Value ?? ValueOf(description.Element(property.XName)!);
    }

    /// <summary>
    /// Sets <paramref name="property"/> to <paramref name="value"/>, or removes it for null. Every earlier occurrence goes,
    /// except the other languages of a language alternative. Returns false, leaving the packet as it was, when the packet
    /// has no <c>rdf:RDF</c> element to write into.
    /// </summary>
    public static bool Write(XDocument packet, XmpProperty property, string? value)
    {
        if (packet.Descendants(Rdf + "RDF").FirstOrDefault() is not { } rdf)
        {
            return false;
        }

        value = value is null ? null : XmlText(value);
        var descriptions = rdf.Elements(Rdf + "Description").ToList();
        if (value is not null && property.Kind == XmpKind.Alternative
            && FirstHolding(descriptions, property)?.Element(property.XName)?.Element(Rdf + "Alt") is { } alternative)
        {
            SetDefaultItem(alternative, value);
            foreach (var description in descriptions)
            {
                description.Attribute(property.XName)?.Remove();
                description.Elements(property.XName).Where(e => e != alternative.Parent).Remove();
            }

            return true;
        }

        foreach (var description in descriptions)
        {
            description.Attribute(property.XName)?.Remove();
            description.Elements(property.XName).Remove();
        }

        if (value is null)
        {
            return true;
        }

        var target = descriptions.FirstOrDefault(d => d.GetPrefixOfNamespace(property.Namespace) is not null) ?? descriptions.FirstOrDefault();
        if (target is null)
        {
            target = new XElement(Rdf + "Description", new XAttribute(Rdf + "about", string.Empty));
            rdf.Add(target);
        }

        if (target.GetPrefixOfNamespace(property.Namespace) is null)
        {
            // A prefix already bound to another namespace in scope cannot be reused.
            var prefix = property.Prefix;
            for (var i = 1; target.GetNamespaceOfPrefix(prefix) is not null; i++)
            {
                prefix = property.Prefix + i;
            }

            target.Add(new XAttribute(XNamespace.Xmlns + prefix, property.Namespace));
        }

        target.Add(Element(property, value));
        return true;
    }

    /// <summary>The packet as UTF-8 bytes, without byte order mark.</summary>
    public static byte[] Save(XDocument packet)
    {
        var settings = new XmlWriterSettings { Encoding = new UTF8Encoding(false), OmitXmlDeclaration = packet.Declaration is null };
        using var output = new MemoryStream();
        using (var writer = XmlWriter.Create(output, settings))
        {
            packet.Save(writer);
        }

        return output.ToArray();
    }

    /// <summary>The text without the characters XML cannot hold (controls, lone surrogates), which a PDF string may have.</summary>
    private static string XmlText(string value)
    {
        var text = new StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            if (i + 1 < value.Length && char.IsSurrogatePair(value[i], value[i + 1]))
            {
                text.Append(value, i++, 2);
            }
            else if (XmlConvert.IsXmlChar(value[i]))
            {
                text.Append(value[i]);
            }
        }

        return text.Length == value.Length ? value : text.ToString();
    }

    /// <summary>The top-level descriptions of the first <c>rdf:RDF</c> element, the ones <see cref="Write"/> changes.</summary>
    private static IEnumerable<XElement> Descriptions(XDocument packet) =>
        packet.Descendants(Rdf + "RDF").FirstOrDefault()?.Elements(Rdf + "Description") ?? [];

    /// <summary>The first description holding <paramref name="property"/>, as an attribute or an element.</summary>
    private static XElement? FirstHolding(IEnumerable<XElement> descriptions, XmpProperty property) =>
        descriptions.FirstOrDefault(d => d.Attribute(property.XName) is not null || d.Element(property.XName) is not null);

    /// <summary>Sets the x-default item of a language alternative, adding it first when there is none.</summary>
    private static void SetDefaultItem(XElement alternative, string value)
    {
        var item = alternative.Elements(Rdf + "li").FirstOrDefault(li => (string?)li.Attribute(XmlLang) == "x-default");
        if (item is null)
        {
            // The x-default item comes first (XMP Part 1, 8.2.2.4).
            alternative.AddFirst(new XElement(Rdf + "li", new XAttribute(XmlLang, "x-default"), value));
        }
        else
        {
            item.ReplaceNodes(value);
        }
    }

    private static XElement Element(XmpProperty property, string value) => property.Kind switch
    {
        XmpKind.Alternative => new XElement(property.XName, new XElement(Rdf + "Alt", new XElement(Rdf + "li", new XAttribute(XmlLang, "x-default"), value))),
        XmpKind.Sequence => new XElement(property.XName, new XElement(Rdf + "Seq", new XElement(Rdf + "li", value))),
        _ => new XElement(property.XName, value),
    };

    /// <summary>A property element's value: the x-default (or first) item of an alternative, the items of an array joined by commas, else its text.</summary>
    private static string ValueOf(XElement element)
    {
        var container = element.Elements().FirstOrDefault(e => e.Name.Namespace == Rdf && e.Name.LocalName is "Alt" or "Seq" or "Bag");
        if (container is null)
        {
            return element.Value;
        }

        var items = container.Elements(Rdf + "li").ToList();
        if (container.Name.LocalName == "Alt")
        {
            return (items.FirstOrDefault(li => (string?)li.Attribute(XmlLang) == "x-default") ?? items.FirstOrDefault())?.Value ?? string.Empty;
        }

        return string.Join(", ", items.Select(li => li.Value));
    }
}
