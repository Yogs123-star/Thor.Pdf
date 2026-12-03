// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Text;
using Thor.Pdf.Html;

namespace Thor.Pdf.Tests.Html;

/// <summary>HTML parsed into a tree as a browser would: tokens, character references, implied and stray tags.</summary>
public sealed class HtmlParsingTests
{
    // A compact form of a tree: name[attr=value]{children}, texts in quotes.
    private static string Dump(HtmlNode node)
    {
        var text = new StringBuilder();
        Write(node, text);
        return text.ToString();
    }

    private static void Write(HtmlNode node, StringBuilder text)
    {
        if (node is HtmlText run)
        {
            text.Append('"').Append(run.Text).Append('"');
            return;
        }

        var element = (HtmlElement)node;
        text.Append(element.Name);
        foreach (var attribute in element.Attributes)
        {
            text.Append('[').Append(attribute.Name).Append('=').Append(attribute.Value).Append(']');
        }

        if (element.Children.Count > 0)
        {
            text.Append('{');
            foreach (var child in element.Children)
            {
                Write(child, text);
            }

            text.Append('}');
        }
    }

    private static string Body(string html) => Dump(HtmlDocument.Parse(html).Body);

    [Fact]
    public void Elements_AndText_FormATree()
    {
        Assert.Equal("""body{p{"Hello "b{"world"}"!"}}""", Body("<p>Hello <b>world</b>!</p>"));
    }

    [Fact]
    public void HtmlHeadAndBody_AreImplied()
    {
        var document = HtmlDocument.Parse("<title>Titre</title>\n<meta charset=utf-8>\n<p>Texte");
        Assert.Equal("""html{head{title{"Titre"}meta[charset=utf-8]}body{p{"Texte"}}}""", Dump(document.Root));
        Assert.Same(document.Root, document.Body.Parent);
    }

    [Fact]
    public void FullDocument_KeepsItsStructure_AndAttributesOfHtmlAndBody()
    {
        var document = HtmlDocument.Parse(
            "<!DOCTYPE html>\n<html lang=fr>\n<head>\n<style>p{}</style>\n</head>\n<body class=x>\n<p>a</p>\n</body>\n</html>\n");
        Assert.Equal("html[lang=fr]{head{style{\"p{}\"}}body[class=x]{\"\n\"p{\"a\"}\"\n\n\n\"}}", Dump(document.Root));
    }

    [Fact]
    public void TagAndAttributeNames_AreLowerCased_AndValuesTakeEveryForm()
    {
        Assert.Equal(
            "body{div[id=a][class=b c][title=it's][hidden=][data-x=1/2]}",
            Body("<DIV ID=\"a\" Class='b c' title=\"it's\" hidden data-x=1/2 id=ignored></DIV>"));
    }

    [Fact]
    public void SelfClosingSlash_IsIgnoredOnOrdinaryElements()
    {
        Assert.Equal("""body{div{"x"}}""", Body("<div/>x"));
    }

    [Theory]
    [InlineData("a &amp; b &lt;c&gt; &quot;d&quot; &apos;e&apos;", "a & b <c> \"d\" 'e'")]
    [InlineData("&eacute;t&eacute; &Agrave; &yuml; &nbsp;", "été À ÿ  ")]
    [InlineData("&mdash;&hellip;&euro;&trade;&rsquo;&alpha;&Omega;&sigmaf;&hearts;", "—…€™’αΩς♥")]
    [InlineData("&#233;&#xE9;&#XE9;&#x1F600;", "ééé😀")]
    [InlineData("&#150;&#128;&#x81;", "–€\u0081")]
    [InlineData("&#0;&#xD800;&#x110000;&#99999999999;", "����")]
    [InlineData("&copy2 &amp &lt3 &AMP; &COPY", "©2 & <3 & ©")]
    [InlineData("&unknown; & &; &# &#x; &eacute", "&unknown; & &; &# &#x; é")]
    [InlineData("&notit;", "¬it;")]
    public void CharacterReferences_InText_AreDecoded(string html, string expected)
    {
        Assert.Equal(expected, HtmlDocument.Parse(html).Body.TextContent);
    }

    [Fact]
    public void CharacterReferences_InAttributes_KeepUrlsIntact()
    {
        var link = HtmlDocument.Parse("<a href=\"?a=1&copy=2&amp;b=&lt3&eacute;\" title=&copy;x>").Body.Descendants().Single();
        Assert.Equal("?a=1&copy=2&b=&lt3é", link.GetAttribute("href"));
        Assert.Equal("©x", link.GetAttribute("TITLE"));
        Assert.Null(link.GetAttribute("rel"));
    }

    [Fact]
    public void Latin1Names_CoverCodePointsA0ToFF()
    {
        Assert.Equal(96, HtmlEntities.Latin1Names.Length);
        Assert.Equal("ÿ", HtmlEntities.Decode("&yuml;", inAttribute: false));
        Assert.Equal("÷", HtmlEntities.Decode("&divide;", inAttribute: false));
    }

    [Fact]
    public void VoidElements_HaveNoChildren()
    {
        Assert.Equal("""body{p{"a"br"b"img[src=x.png]"c"}hr}""", Body("<p>a<br>b<img src=x.png>c<hr>"));
    }

    [Fact]
    public void Paragraphs_AreClosedByBlocks()
    {
        Assert.Equal("""body{p{"one"}p{"two"}div{"three"}p{"four"span{"five"}}}""",
            Body("<p>one<p>two<div>three</div><p>four<span>five"));
    }

    [Fact]
    public void ListItems_CloseEachOther_ButNotAcrossNestedLists()
    {
        Assert.Equal("""body{ul{li{"a"ul{li{"b"}}}li{"c"}}}""", Body("<ul><li>a<ul><li>b</ul><li>c</ul>"));
    }

    [Fact]
    public void DefinitionTermsAndDescriptions_CloseEachOther()
    {
        Assert.Equal("""body{dl{dt{"t"}dd{"d"}dt{"u"}}}""", Body("<dl><dt>t<dd>d<dt>u</dl>"));
    }

    [Fact]
    public void Headings_CloseEachOther_AndAnyHeadingEndTagClosesThem()
    {
        Assert.Equal("""body{h1{"a"}h2{"b"}"c"}""", Body("<h1>a<h2>b</h3>c"));
    }

    [Fact]
    public void Tables_GetTbodyAndRows_AndLoseWhitespaceBetweenCells()
    {
        Assert.Equal(
            "body{table{tbody{tr{td{\"a\"}td{\"b\n \"}}tr{td{\"c\"}th{\"d\n\"}}}}\"e\"}",
            Body("<table>\n <tr>\n  <td>a<td>b\n <tr><td>c<th>d\n</table>e"));
    }

    [Fact]
    public void TableSections_CloseEachOther_AndCellsWithoutRowsGetOne()
    {
        Assert.Equal("""body{table{thead{tr{th{"h"}}}tbody{tr{td{"a"}}}}}""",
            Body("<table><thead><th>h<tbody><td>a</table>"));
    }

    [Fact]
    public void EndTags_StayWithinTheirCell()
    {
        Assert.Equal("""body{div{table{tbody{tr{td{"a"}td{"b"}}}}"c"}}""",
            Body("<div><table><tr><td>a</div><td>b</table>c</div>"));
    }

    [Fact]
    public void NestedTable_ClosesInsideItsCell()
    {
        Assert.Equal("""body{table{tbody{tr{td{table{tbody{tr{td{"in"}}}}"out"}}}}}""",
            Body("<table><tr><td><table><tr><td>in</table>out</table>"));
    }

    [Fact]
    public void RawText_OfScriptAndStyle_IsKeptAsWritten()
    {
        var document = HtmlDocument.Parse(
            "<style>p > b { content: \"&amp;\" }</style><script>if (a<b) x = \"</p>\";</script ><p>t</p>");
        Assert.Equal("p > b { content: \"&amp;\" }", document.Head.Children[0] is HtmlElement style ? style.TextContent : null);
        Assert.Equal("if (a<b) x = \"</p>\";", ((HtmlElement)document.Head.Children[1]).TextContent);
        Assert.Equal("""body{p{"t"}}""", Dump(document.Body));
    }

    [Fact]
    public void TitleAndTextarea_DecodeReferences_ButHoldNoTags()
    {
        var document = HtmlDocument.Parse("<title>A &amp; <b>B</b></title><textarea>\n<i>x</i></textarea>");
        Assert.Equal("A & <b>B</b>", document.Head.TextContent);
        Assert.Equal("""body{textarea{"<i>x</i>"}}""", Dump(document.Body));
    }

    [Fact]
    public void RawText_WithoutEndTag_RunsToTheEnd()
    {
        Assert.Equal("a</styles>b", HtmlDocument.Parse("<style>a</styles>b").Head.TextContent);
    }

    [Theory]
    [InlineData("a<!-- x -->b", "ab")]
    [InlineData("a<!---->b<!-->c<!--->d", "abcd")]
    [InlineData("a<!-- -- --!>b", "ab")]
    [InlineData("a<!-- never closed", "a")]
    [InlineData("a<?php echo 1 ?>b<!DOCTYPE x>c<![CDATA[d]]>e", "abce")]
    [InlineData("a</>b</ x>c</3>d", "abcd")]
    public void CommentsAndOtherMarkup_AreSkipped(string html, string expected)
    {
        Assert.Equal(expected, HtmlDocument.Parse(html).Body.TextContent);
    }

    [Theory]
    [InlineData("1 < 2 <3 a<", "1 < 2 <3 a<")]
    [InlineData("a</", "a</")]
    public void LessThan_ThatStartsNoTag_IsText(string html, string expected)
    {
        Assert.Equal(expected, HtmlDocument.Parse(html).Body.TextContent);
    }

    [Fact]
    public void TagCutByTheEnd_IsDropped()
    {
        Assert.Equal("""body{p{"a"}}""", Body("<p>a<b class=\"x"));
        Assert.Equal("""body{p{"a"}}""", Body("<p>a<b class=x"));
    }

    [Fact]
    public void StrayEndTags_AreIgnored_ExceptBrAndP()
    {
        Assert.Equal("""body{"a"br"b"p"c"}""", Body("</div>a</br>b</p>c</span>"));
    }

    [Fact]
    public void MisnestedFormatting_ClosesBoth()
    {
        Assert.Equal("""body{b{i{"x"}}"y"}""", Body("<b><i>x</b>y</i>"));
    }

    [Fact]
    public void NestedLinks_CloseThePreviousOne()
    {
        Assert.Equal("""body{a[href=1]{"a"}a[href=2]{"b"}}""", Body("<a href=1>a<a href=2>b</a>"));
    }

    [Fact]
    public void PreformattedText_LosesOnlyItsFirstNewline()
    {
        Assert.Equal("body{pre{\"  x\n\"}}", Body("<pre>\n  x\n</pre>"));
    }

    [Fact]
    public void LineBreaks_AreNormalised_AndNulReplaced()
    {
        Assert.Equal("a\nb\nc�d", HtmlDocument.Parse("a\r\nb\rc\0d").Body.TextContent);
    }

    [Fact]
    public void Options_CloseEachOther()
    {
        Assert.Equal("""body{select{option{"a"}option{"b"}}}""", Body("<select><option>a<option>b</select>"));
    }

    [Fact]
    public void DeepNesting_IsFlattenedAtTheLimit()
    {
        var html = string.Concat(Enumerable.Repeat("<div>", 100_000)) + "x";
        var document = HtmlDocument.Parse(html);
        var deepest = 0;
        foreach (var element in document.Root.Descendants())
        {
            var depth = 0;
            for (var parent = element.Parent; parent is not null; parent = parent.Parent)
            {
                depth++;
            }

            deepest = Math.Max(deepest, depth);
        }

        Assert.Equal(HtmlDocument.MaxDepth, deepest);
        Assert.Equal("x", document.Body.TextContent);
        Assert.Equal(100_000, document.Body.Descendants().Count());
    }

    [Fact]
    public void EmptyInput_GivesAnEmptyDocument()
    {
        Assert.Equal("html{headbody}", Dump(HtmlDocument.Parse(string.Empty).Root));
        Assert.Throws<ArgumentNullException>(() => HtmlDocument.Parse(null!));
    }

    [Fact]
    public void AnyInput_GivesATree()
    {
        // Pieces of markup in random order: every cut and misnesting must still parse.
        string[] pieces =
        [
            "<", ">", "/", "!", "-", "?", "=", "\"", "'", "&", "#", "x", ";", " ", "\n", "p", "td", "tr", "table", "li",
            "ul", "b", "h1", "<p>", "</p>", "<td>", "</table>", "<!--", "-->", "<script>", "</script>", "<title>", "&amp",
            "&#x", "<br/>", "<body>", "</html>", "<option>", "<dd>",
        ];
        var random = new Random(6);
        for (var round = 0; round < 3000; round++)
        {
            var html = string.Concat(Enumerable.Range(0, random.Next(1, 60)).Select(_ => pieces[random.Next(pieces.Length)]));
            var document = HtmlDocument.Parse(html);
            Assert.Equal(["head", "body"], document.Root.Children.OfType<HtmlElement>().Select(e => e.Name));
            Assert.All(document.Root.Descendants(), e => Assert.Contains(e, e.Parent!.Children));
        }
    }

    [Fact]
    public void EndTagOfAnOrdinaryElement_DoesNotCloseABlockInsideIt()
    {
        Assert.Equal("""body{span{div{"xy"}}}""", Body("<span><div>x</span>y</div>"));
        Assert.Equal("""body{ul{li{"a"ul{"b"}}}}""", Body("<ul><li>a<ul></li>b"));
    }

    [Fact]
    public void EndTags_PastTheDepthLimit_CloseOnlyTheirOwnElements()
    {
        var html = string.Concat(Enumerable.Repeat("<div>", 600)) + "x" + string.Concat(Enumerable.Repeat("</div>", 600)) + "<p>after";
        var body = HtmlDocument.Parse(html).Body;
        Assert.Equal("p", ((HtmlElement)body.Children[^1]).Name);
        Assert.Equal(2, body.Children.Count);
    }

    [Fact]
    public void HostileInputs_ParseInLinearTime()
    {
        var a = new string('a', 1_000_000);
        Assert.Equal(1_000_000, HtmlDocument.Parse(new string('<', 1_000_000)).Body.TextContent.Length);
        Assert.Equal("ab", HtmlDocument.Parse("a<!---->" + string.Concat(Enumerable.Repeat("</x>", 300_000)) + "b").Body.TextContent);
        Assert.Equal("&" + a, HtmlDocument.Parse("&" + a).Body.TextContent);
        Assert.Equal("&" + a, HtmlDocument.Parse("<p title=&" + a + ">").Body.Descendants().Single().GetAttribute("title"));
        var attributes = string.Join(' ', Enumerable.Range(0, 200_000).Select(i => "x" + i));
        Assert.Equal(200_000, HtmlDocument.Parse("<p " + attributes + "><body " + attributes + ">").Body.Attributes.Count);
    }

    [Fact]
    public void TagNames_AreLowerCasedInAsciiOnly()
    {
        // A Kelvin sign (U+212A) would become 'k' under ToLowerInvariant.
        Assert.Equal("a\u212A", HtmlDocument.Parse("<A\u212A>").Body.Descendants().Single().Name);
    }

    [Fact]
    public void AdjacentTexts_AroundSkippedMarkup_AreOneNode()
    {
        var body = HtmlDocument.Parse("a<!--x-->b</span>c").Body;
        Assert.Equal("abc", Assert.IsType<HtmlText>(Assert.Single(body.Children)).Text);
    }
}
