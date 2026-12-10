// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Diagnostics;
using System.Text;
using Thor.Pdf.Drawing;
using Thor.Pdf.Html;

namespace Thor.Pdf.Tests.Html;

/// <summary>Style sheets read, selectors matched and the cascade computed as a browser would for print.</summary>
public sealed class CssStyleTests
{
    private static readonly PdfColor Black = PdfColor.Rgb(0, 0, 0);
    private static readonly PdfColor Red = PdfColor.Rgb(1, 0, 0);
    private static readonly PdfColor Blue = PdfColor.Rgb(0, 0, 1);

    // The style of the element whose id is "x".
    private static CssComputedStyle Style(string html, string id = "x")
    {
        var document = HtmlDocument.Parse(html);
        var styles = HtmlStyles.Compute(document);
        return styles[document.Root.Descendants().First(e => e.GetAttribute("id") == id)];
    }

    private static CssComputedStyle Styled(string css, string body, string id = "x") =>
        Style($"<style>{css}</style>{body}", id);

    [Fact]
    public void FloatPositionFlexAndGrid_ComputeWhetherSetOrLeftInitial()
    {
        var plain = Styled("div { position: absolute }", "<div><p id=x>a");
        Assert.Equal("static", plain.Position);
        Assert.Equal("none", plain.Float);
        Assert.Equal(CssUnit.Auto, plain.FlexBasis.Unit);

        var set = Styled("p { position: absolute; top: 2em; font-size: 10pt; float: initial }", "<div><p id=x>a");
        Assert.Equal("absolute", set.Position);
        Assert.Equal(20, set.Inset.Top.Value, 6);
        Assert.Equal("none", set.Float);

        Assert.Equal("absolute", Styled("div { position: absolute } p { position: inherit }", "<div><p id=x>a").Position);
    }

    [Fact]
    public void TypeClassAndIdSelectors_Match()
    {
        Assert.Equal(Red, Styled("p { color: red }", "<p id=x>a").Color);
        Assert.Equal(Red, Styled(".a { color: red }", "<span class='b a' id=x>a").Color);
        Assert.Equal(Red, Styled("#x { color: red }", "<span id=x>a").Color);
        Assert.Equal(Red, Styled("p.a.b#x { color: red }", "<p class='a b' id=x>a").Color);
        Assert.Equal(Black, Styled("p.a.c { color: red }", "<p class='a b' id=x>a").Color);
        Assert.Equal(Red, Styled("* { color: red }", "<p id=x>a").Color);
    }

    [Fact]
    public void Classes_AndIds_AreCaseSensitive_ButTypesAndPropertiesAreNot()
    {
        Assert.Equal(Black, Styled(".A { color: red }", "<p class=a id=x>a").Color);
        Assert.Equal(Black, Styled("#X { color: red }", "<p id=x>a").Color);
        Assert.Equal(Red, Styled("P { COLOR: RED }", "<p id=x>a").Color);
    }

    [Fact]
    public void DescendantAndChildCombinators_Match()
    {
        const string Body = "<div class=a><section><p id=x>t</p></section></div>";
        Assert.Equal(Red, Styled(".a p { color: red }", Body).Color);
        Assert.Equal(Black, Styled(".a > p { color: red }", Body).Color);
        Assert.Equal(Red, Styled(".a>section>p { color: red }", Body).Color);
        Assert.Equal(Red, Styled("div section > p { color: red }", Body).Color);
        Assert.Equal(Black, Styled("ul p { color: red }", Body).Color);
    }

    [Fact]
    public void ChildCombinator_AfterDescendant_RetriesHigherAncestors()
    {
        // The nearest div is not the child of a section; the farther one is.
        const string Body = "<section><div><article><div><p id=x>t</p></div></article></div></section>";
        Assert.Equal(Red, Styled("section > div p { color: red }", Body).Color);
        Assert.Equal(Black, Styled("article > div > div p { color: red }", Body).Color);
    }

    [Fact]
    public void Specificity_Wins_ThenOrder()
    {
        Assert.Equal(Red, Styled("#x { color: red } .a { color: blue } p { color: blue }", "<p class=a id=x>t").Color);
        Assert.Equal(Red, Styled("p.a { color: red } .a { color: blue }", "<p class=a id=x>t").Color);
        Assert.Equal(Blue, Styled(".a { color: red } .a { color: blue }", "<p class=a id=x>t").Color);
        Assert.Equal(Blue, Styled("p { color: red; color: blue }", "<p id=x>t").Color);
    }

    [Fact]
    public void InlineStyle_BeatsSheets_AndImportantBeatsInline()
    {
        Assert.Equal(Blue, Styled("#x { color: red }", "<p id=x style='color: blue'>t").Color);
        Assert.Equal(Red, Styled("p { color: red !important }", "<p id=x style='color: blue'>t").Color);
        Assert.Equal(Blue, Styled("#x { color: red !important }", "<p id=x style='color: blue ! IMPORTANT'>t").Color);
        Assert.Equal(Red, Styled("#x { color: red !important } #x { color: blue }", "<p id=x>t").Color);
    }

    [Fact]
    public void InheritedProperties_Pass_ToChildren_OthersDoNot()
    {
        var style = Styled("div { color: red; font-size: 20pt; margin-left: 10pt; background: blue }", "<div><span id=x>t</span></div>");
        Assert.Equal(Red, style.Color);
        Assert.Equal(20, style.FontSize);
        Assert.Equal(CssLength.Points(0), style.Margin.Left);
        Assert.Null(style.BackgroundColor);
    }

    [Fact]
    public void WideKeywords_InheritInitialAndUnset()
    {
        Assert.Equal(CssLength.Points(10), Styled("div { margin-left: 10pt } span { margin-left: inherit }", "<div><span id=x>t").Margin.Left);
        Assert.Equal(Black, Styled("div { color: red } span { color: initial }", "<div><span id=x>t").Color);
        Assert.Equal(Red, Styled("div { color: red } span { color: blue; color: unset }", "<div><span id=x>t").Color);
        Assert.Equal(CssLength.Points(0), Styled("div { margin: 5pt } p { margin: unset }", "<div><p id=x>t").Margin.Top);
    }

    [Fact]
    public void Lengths_AreConvertedToPoints()
    {
        var style = Styled(
            "p { font-size: 10pt; margin: 16px 1in 2.54cm 2em; padding: 25.4mm 1pc 1rem 50%; text-indent: -1.5em }",
            "<p id=x>t");
        Assert.Equal(new CssSides<CssLength>(CssLength.Points(12), CssLength.Points(72), CssLength.Points(72), CssLength.Points(20)), style.Margin);
        Assert.Equal(new CssSides<CssLength>(CssLength.Points(72), CssLength.Points(12), CssLength.Points(12), new(50, CssUnit.Percent)), style.Padding);
        Assert.Equal(CssLength.Points(-15), style.TextIndent);
        Assert.Equal(CssLength.Auto, style.Width);
    }

    [Fact]
    public void FontSize_IsRelativeToTheParent_AndRemToTheRoot()
    {
        Assert.Equal(30, Styled("div { font-size: 20pt } p { font-size: 1.5em }", "<div><p id=x>t").FontSize);
        Assert.Equal(10, Styled("div { font-size: 20pt } p { font-size: 50% }", "<div><p id=x>t").FontSize);
        Assert.Equal(30, Styled("html { font-size: 15pt } div { font-size: 20pt } p { font-size: 2rem }", "<div><p id=x>t").FontSize);
        Assert.Equal(24, Styled("div { font-size: 20pt } p { font-size: larger }", "<div><p id=x>t").FontSize, 9);
        Assert.Equal(12, Style("<p id=x>t").FontSize);
        Assert.Equal(18, Styled("p { font-size: x-large }", "<p id=x>t").FontSize);
    }

    [Fact]
    public void Em_InOtherProperties_IsRelativeToTheElementsOwnFontSize()
    {
        Assert.Equal(CssLength.Points(40), Styled("div { font-size: 10pt } p { font-size: 20pt; margin-top: 2em }", "<div><p id=x>t").Margin.Top);
    }

    [Fact]
    public void LineHeight_NumberInherits_AsANumber_PercentageAsALength()
    {
        Assert.Equal(new CssLength(1.5, CssUnit.Number), Styled("div { line-height: 1.5 } p { font-size: 20pt }", "<div><p id=x>t").LineHeight);
        Assert.Equal(CssLength.Points(15), Styled("div { font-size: 10pt; line-height: 150% } p { font-size: 20pt }", "<div><p id=x>t").LineHeight);
        Assert.Equal(new CssLength(1.2, CssUnit.Number), Style("<p id=x>t").LineHeight);
    }

    [Theory]
    [InlineData("#f00", 1, 0, 0)]
    [InlineData("#FF0000", 1, 0, 0)]
    [InlineData("#0f08", 0, 1, 0)]
    [InlineData("#00ff0080", 0, 1, 0)]
    [InlineData("rgb(255, 0, 0)", 1, 0, 0)]
    [InlineData("rgba(0,0,255,0.5)", 0, 0, 1)]
    [InlineData("rgb(100% 0% 0% / 50%)", 1, 0, 0)]
    [InlineData("rgb(300 -5 0)", 1, 0, 0)]
    [InlineData("hsl(120, 100%, 50%)", 0, 1, 0)]
    [InlineData("hsl(240deg 100% 50%)", 0, 0, 1)]
    [InlineData("hsl(0.5turn 0% 100%)", 1, 1, 1)]
    [InlineData("Navy", 0, 0, 128 / 255.0)]
    [InlineData("rebeccapurple", 0x66 / 255.0, 0x33 / 255.0, 0x99 / 255.0)]
    public void Colors_AreRead(string css, double red, double green, double blue)
    {
        var color = Styled($"p {{ color: {css} }}", "<p id=x>t").Color;
        Assert.Equal(new[] { red, green, blue }.Select(c => Math.Round(c, 9)), color.Components.Select(c => Math.Round(c, 9)).ToArray());
    }

    [Theory]
    [InlineData("#ff")]
    [InlineData("#ggg")]
    [InlineData("rgb(1, 2)")]
    [InlineData("rgb(1 2, 3)")]
    [InlineData("rgb(1, 2, 3) red")]
    [InlineData("nocolor")]
    [InlineData("transparent")]
    [InlineData("rgb(1 2 3 / 0.5 / 1)")]
    public void InvalidColors_AreDropped(string css)
    {
        Assert.Equal(Red, Styled($"p {{ color: red; color: {css} }}", "<p id=x>t").Color);
    }

    [Fact]
    public void AllNamedColors_AreKnown()
    {
        Assert.Equal(148, CssValues.NamedColorCount);
    }

    [Fact]
    public void Transparent_AndCurrentColor_InOtherColourProperties()
    {
        var style = Styled("p { color: blue; background-color: red; background-color: rgba(0,0,0,0); border: solid }", "<p id=x>t");
        Assert.Null(style.BackgroundColor);
        Assert.Equal(Blue, style.BorderColor.Top);
        Assert.Equal(Blue, style.BorderColor.Left);
    }

    [Fact]
    public void InvalidDeclarations_DoNotOverrideValidOnes()
    {
        var style = Styled(
            "p { margin-top: 4pt; margin-top: 3; padding-left: 2pt; padding-left: -1pt; font-size: 10pt; font-size: big; display: block; display: flexible; width: 1pt; width: 5px 3px; nothing: 1pt; color }",
            "<p id=x>t");
        Assert.Equal(CssLength.Points(4), style.Margin.Top);
        Assert.Equal(CssLength.Points(2), style.Padding.Left);
        Assert.Equal(10, style.FontSize);
        Assert.Equal("block", style.Display);
        Assert.Equal(CssLength.Points(1), style.Width);
    }

    [Fact]
    public void InvalidSelector_DropsTheWholeRule()
    {
        Assert.Equal(Black, Styled("p, a::before { color: red }", "<p id=x>t").Color);
        Assert.Equal(Black, Styled("p, p:unknown { color: red }", "<p id=x>t").Color);
        Assert.Equal(Black, Styled("p[title { color: red }", "<p id=x title=a>t").Color);
        Assert.Equal(Black, Styled("p:not(div p) { color: red }", "<p id=x>t").Color); // Complex selectors in :not are not read.
        Assert.Equal(Black, Styled("p > { color: red }", "<p id=x>t").Color);
        Assert.Equal(Red, Styled("p::after { color: blue } p { color: red }", "<p id=x>t").Color);
    }

    [Theory]
    [InlineData("p[title]", "<p id=x title>t")]
    [InlineData("p[lang=fr]", "<p id=x lang=fr>t")]
    [InlineData("p[lang|=fr]", "<p id=x lang=fr-CA>t")]
    [InlineData("p[data-k~=b]", "<p id=x data-k='a b c'>t")]
    [InlineData("a[href^='https:']", "<a id=x href='https://x'>t</a>")]
    [InlineData("a[href$=\".pdf\"]", "<a id=x href='f.pdf'>t</a>")]
    [InlineData("a[href*=ample]", "<a id=x href='example'>t</a>")]
    [InlineData("p[title=OUI i]", "<p id=x title=oui>t")]
    [InlineData("li:first-child", "<ul><li id=x>a<li>b</ul>")]
    [InlineData("li:last-child", "<ul><li>a<li id=x>b</ul>")]
    [InlineData("li:nth-child(2n+1)", "<ul><li>a<li>b<li id=x>c</ul>")]
    [InlineData("li:nth-child(even)", "<ul><li>a<li id=x>b<li>c</ul>")]
    [InlineData("li:nth-child(-n+2)", "<ul><li>a<li id=x>b<li>c</ul>")]
    [InlineData("li:nth-last-child(1)", "<ul><li>a<li id=x>b</ul>")]
    [InlineData("p:first-of-type", "<div><h1>t</h1><p id=x>a<p>b</div>")]
    [InlineData("p:nth-of-type(2)", "<div><p>a<span></span><p id=x>b</div>")]
    [InlineData("p:only-of-type", "<div><h1>t</h1><p id=x>a</div>")]
    [InlineData("span:only-child", "<p><span id=x>a</span></p>")]
    [InlineData("p:empty", "<p id=x></p>")]
    [InlineData("p:not(.a, .b)", "<p id=x class=c>t")]
    [InlineData("p:is(.a, .c)", "<p id=x class=c>t")]
    [InlineData("a:link", "<a id=x href=y>t</a>")]
    [InlineData("input:checked", "<input id=x type=checkbox checked>")]
    [InlineData("p:lang(fr)", "<div lang=fr-FR><p id=x>t</div>")]
    [InlineData("h1 + p", "<h1>t</h1><p id=x>a")]
    [InlineData("h1 ~ p", "<h1>t</h1><div></div><p id=x>a")]
    [InlineData("div > h1 ~ p span", "<div><h1>t</h1><p>a <span id=x>b</span></p></div>")]
    public void AttributeSelectors_PseudoClassesAndSiblings_Match(string selector, string body) =>
        Assert.Equal(Red, Styled(selector + " { color: red }", body).Color);

    [Theory]
    [InlineData("p[lang=fr]", "<p id=x lang=fr-CA>t")]
    [InlineData("p[title=OUI]", "<p id=x title=oui>t")]
    [InlineData("li:first-child", "<ul><li>a<li id=x>b</ul>")]
    [InlineData("li:nth-child(2n+1)", "<ul><li>a<li id=x>b</ul>")]
    [InlineData("p:empty", "<p id=x> </p>")]
    [InlineData("p:not(.c)", "<p id=x class=c>t")]
    [InlineData("p:hover", "<p id=x>t")]
    [InlineData("h1 + p", "<h1>t</h1><div></div><p id=x>a")]
    [InlineData("p ~ h1", "<h1>t</h1><p id=x>a")]
    public void AttributeSelectors_PseudoClassesAndSiblings_DoNotMatch(string selector, string body) =>
        Assert.Equal(Black, Styled(selector + " { color: red }", body).Color);

    [Theory]
    [InlineData("rgba(0,0,255,0.25)", 0.75)]
    [InlineData("#0000ff80", 1 - (128 / 255.0))]
    [InlineData("hsl(240 100% 50% / 40%)", 0.6)]
    [InlineData("blue", 0)]
    public void ColorsWithAlpha_KeepItAsTheirTransparency(string css, double transparency) =>
        Assert.Equal(transparency, Styled($"p {{ color: {css} }}", "<p id=x>t").Color.Transparency, 6);

    [Fact]
    public void PseudoClassesAndAttributes_WeighAsClasses_AndWhereWeighsNothing()
    {
        Assert.Equal(Red, Styled("p[title] { color: red } p { color: blue }", "<p id=x title>t").Color);
        Assert.Equal(Red, Styled("p:first-child { color: red } .c { color: blue }", "<div><p id=x class=c>t</div>").Color);
        Assert.Equal(Blue, Styled(".c { color: blue } p:where(.c) { color: red }", "<p id=x class=c>t").Color);
        Assert.Equal(Red, Styled("p:not(#y) { color: red } p.c { color: blue }", "<p id=x class=c>t").Color);
    }

    [Fact]
    public void CommentsStringsAndBrackets_DoNotBreakTheSheet()
    {
        var style = Styled(
            "/* p { color: blue } */ p { font-family: \"a}b;c\", 'd\\'e' } /* unclosed { */ <!-- p { color: red } -->",
            "<p id=x>t");
        Assert.Equal(new[] { "a}b;c", "d'e" }, style.FontFamily);
        Assert.Equal(Red, style.Color);
    }

    [Fact]
    public void AtRules_AreSkipped_AndMediaPrintIsRead()
    {
        const string Css = """
            @charset "utf-8";
            @import url("x.css");
            @font-face { font-family: X; src: url(x.ttf) }
            @page { margin: 1cm }
            @media screen { p { color: blue } }
            @media print { p { margin-top: 3pt } @media all { p { color: red } } }
            @media only print, screen and (min-width: 1px) { p { margin-left: 2pt } }
            @media print and (orientation: portrait) { p { margin-right: 9pt } }
            p { font-size: 9pt }
            """;
        var style = Styled(Css, "<p id=x>t");
        Assert.Equal(Red, style.Color);
        Assert.Equal(CssLength.Points(3), style.Margin.Top);
        Assert.Equal(CssLength.Points(2), style.Margin.Left);
        Assert.Equal(CssLength.Points(0), style.Margin.Right);
        Assert.Equal(9, style.FontSize);
    }

    [Fact]
    public void LayerSupportsAndBareMedia_KeepTheirRules()
    {
        var style = Styled("@layer base { p { color: red } } @supports (display: grid) { p { margin-top: 1pt } } @media { p { margin-left: 2pt } }", "<p id=x>t");
        Assert.Equal(Red, style.Color);
        Assert.Equal(CssLength.Points(1), style.Margin.Top);
        Assert.Equal(CssLength.Points(2), style.Margin.Left);
    }

    [Fact]
    public void ClosedDialogAndDetails_AreHidden()
    {
        Assert.Equal("none", Style("<dialog id=x>secret</dialog>").Display);
        Assert.Equal("block", Style("<dialog open id=x>shown</dialog>").Display);
        Assert.Equal("none", Style("<details><summary>s</summary><p id=x>hidden</p></details>").Display);
        Assert.Equal("block", Style("<details><summary id=x>s</summary><p>hidden</p></details>").Display);
        Assert.Equal("block", Style("<details open><summary>s</summary><p id=x>shown</p></details>").Display);
    }

    [Fact]
    public void StyleElements_ForScreenOrNotCss_AreSkipped()
    {
        Assert.Equal(Black, Style("<style media=screen>p { color: red }</style><p id=x>t").Color);
        Assert.Equal(Red, Style("<style media='print, screen'>p { color: red }</style><p id=x>t").Color);
        Assert.Equal(Black, Style("<style type=text/less>p { color: red }</style><p id=x>t").Color);
        Assert.Equal(Red, Style("<p id=x>t</p><style>p { color: red }</style>").Color);
    }

    [Fact]
    public void BoxShorthands_TakeOneToFourValues()
    {
        Assert.Equal(new CssSides<CssLength>(CssLength.Points(1), CssLength.Points(1), CssLength.Points(1), CssLength.Points(1)), Styled("p { margin: 1pt }", "<p id=x>t").Margin);
        Assert.Equal(new CssSides<CssLength>(CssLength.Points(1), CssLength.Auto, CssLength.Points(1), CssLength.Auto), Styled("p { margin: 1pt auto }", "<p id=x>t").Margin);
        Assert.Equal(new CssSides<CssLength>(CssLength.Points(1), CssLength.Points(2), CssLength.Points(3), CssLength.Points(2)), Styled("p { padding: 1pt 2pt 3pt }", "<p id=x>t").Padding);
        Assert.Equal(new CssSides<CssLength>(CssLength.Points(1), CssLength.Points(2), CssLength.Points(3), CssLength.Points(4)), Styled("p { padding: 1pt 2pt 3pt 4pt }", "<p id=x>t").Padding);
        Assert.Equal(CssLength.Points(7), Styled("p { padding: 7pt; padding: 1pt 2pt 3pt 4pt 5pt }", "<p id=x>t").Padding.Right);
    }

    [Fact]
    public void BorderShorthands_SetWidthStyleAndColour_AndResetTheRest()
    {
        var style = Styled("p { border: 2pt dashed red; border-left: thick solid; border-bottom-style: none }", "<p id=x>t");
        Assert.Equal(new CssSides<double>(2, 2, 0, 3.75), style.BorderWidth);
        Assert.Equal(new CssSides<string>("dashed", "dashed", "none", "solid"), style.BorderStyle);
        Assert.Equal(Red, style.BorderColor.Top);
        Assert.Equal(Black, style.BorderColor.Left);
    }

    [Fact]
    public void BorderWidth_IsZero_WithoutAStyle()
    {
        var style = Styled("p { border-width: 5pt; border-top-style: hidden; border-right-style: solid }", "<p id=x>t");
        Assert.Equal(new CssSides<double>(0, 5, 0, 0), style.BorderWidth);
    }

    [Fact]
    public void FontShorthand_SetsEveryFontProperty()
    {
        var style = Styled("p { line-height: 3; font-weight: 100; font: italic bold 14pt/1.5 Times New Roman, \"Arial\", Sans-Serif }", "<p id=x>t");
        Assert.Equal("italic", style.FontStyle);
        Assert.Equal(700, style.FontWeight);
        Assert.Equal(14, style.FontSize);
        Assert.Equal(new CssLength(1.5, CssUnit.Number), style.LineHeight);
        Assert.Equal(new[] { "Times New Roman", "Arial", "sans-serif" }, style.FontFamily);

        var reset = Styled("p { font-style: italic; line-height: 3; font: small-caps 12px serif }", "<p id=x>t");
        Assert.Equal("normal", reset.FontStyle);
        Assert.Equal(400, reset.FontWeight);
        Assert.Equal(9, reset.FontSize);
        Assert.Equal(new CssLength(1.2, CssUnit.Number), reset.LineHeight);

        Assert.Equal(12, Styled("p { font-size: 12pt; font: bold 30pt }", "<p id=x>t").FontSize);
    }

    [Fact]
    public void FontWeight_KeywordsAndRelativeWeights()
    {
        Assert.Equal(700, Styled("p { font-weight: bolder }", "<p id=x>t").FontWeight);
        Assert.Equal(900, Styled("div { font-weight: 600 } p { font-weight: bolder }", "<div><p id=x>t").FontWeight);
        Assert.Equal(100, Styled("p { font-weight: lighter }", "<p id=x>t").FontWeight);
        Assert.Equal(700, Styled("div { font-weight: 800 } p { font-weight: lighter }", "<div><p id=x>t").FontWeight);
        Assert.Equal(350, Styled("p { font-weight: 350 }", "<p id=x>t").FontWeight);
        Assert.Equal(400, Styled("p { font-weight: 0 }", "<p id=x>t").FontWeight);
    }

    [Fact]
    public void TextProperties_AreRead()
    {
        var style = Styled("p { text-align: end; text-decoration: underline line-through red wavy; white-space: PRE-wrap }", "<p id=x>t");
        Assert.Equal("right", style.TextAlign);
        Assert.Equal(CssTextDecoration.Underline | CssTextDecoration.LineThrough, style.TextDecoration);
        Assert.Equal("pre-wrap", style.WhiteSpace);
        Assert.Equal("left", Style("<p id=x>t").TextAlign);
        Assert.Equal(CssTextDecoration.None, Styled("p { text-decoration: none }", "<u><p id=x>t").TextDecoration);
    }

    [Fact]
    public void DefaultStyleSheet_GivesTheBrowserDefaults()
    {
        const string Html =
            "<title id=t>T</title><h1 id=h>H</h1><p id=p>P <span id=s>s</span> <b id=b>b</b> <em id=e>e</em>" +
            "<a id=a href=#>a</a><a id=n>n</a></p><pre id=pre>x</pre><ul><li id=li><ul id=ul2></ul></ul>" +
            "<table><tr id=tr><th id=th>h</th></tr></table><div hidden id=hid>x</div><small id=sm>s</small>";
        var document = HtmlDocument.Parse(Html);
        var styles = HtmlStyles.Compute(document);
        CssComputedStyle S(string id) => styles[document.Root.Descendants().First(e => e.GetAttribute("id") == id)];

        Assert.Equal("none", styles[document.Head].Display);
        Assert.Equal("none", S("t").Display);
        Assert.Equal("block", styles[document.Body].Display);
        Assert.Equal(CssLength.Points(6), styles[document.Body].Margin.Top);
        Assert.Equal(24, S("h").FontSize);
        Assert.Equal(700, S("h").FontWeight);
        Assert.Equal(CssLength.Points(24 * 0.67), S("h").Margin.Top);
        Assert.Equal(CssLength.Points(12), S("p").Margin.Bottom);
        Assert.Equal("inline", S("s").Display);
        Assert.Equal(700, S("b").FontWeight);
        Assert.Equal("italic", S("e").FontStyle);
        Assert.Equal(CssTextDecoration.Underline, S("a").TextDecoration);
        Assert.Equal(PdfColor.Rgb(0, 0, 0xee / 255.0), S("a").Color);
        Assert.Equal(CssTextDecoration.None, S("n").TextDecoration);
        Assert.Equal(new[] { "monospace" }, S("pre").FontFamily);
        Assert.Equal("pre", S("pre").WhiteSpace);
        Assert.Equal("list-item", S("li").Display);
        Assert.Equal(CssLength.Points(0), S("ul2").Margin.Top);
        Assert.Equal(CssLength.Points(30), S("ul2").Padding.Left);
        Assert.Equal("table-row", S("tr").Display);
        Assert.Equal("center", S("th").TextAlign);
        Assert.Equal("none", S("hid").Display);
        Assert.Equal(10, S("sm").FontSize, 9);
        Assert.Equal(new[] { "serif" }, S("p").FontFamily);
    }

    [Fact]
    public void AuthorStyles_BeatTheDefaults_EvenWithLowerSpecificity()
    {
        Assert.Equal("inline", Styled("* { display: inline }", "<div id=x>t").Display);
        Assert.Equal(Red, Styled("* { color: red }", "<a id=x href=#>t").Color);
        Assert.Equal("block", Styled("div { display: block }", "<div hidden id=x>t").Display);
    }

    [Fact]
    public void HostileStyles_StayLinear_AndNeverThrow()
    {
        var deep = string.Concat(Enumerable.Repeat("<div>", 500)) + "<p id=x>t";
        var selector = string.Join(" ", Enumerable.Repeat("div", 200)) + " section p";
        var many = new StringBuilder();
        for (var i = 0; i < 20_000; i++)
        {
            many.Append(".c").Append(i).Append(" { color: red }");
        }

        var classes = string.Join(" ", Enumerable.Range(0, 50_000).Select(i => "c" + i));
        var compound = string.Concat(Enumerable.Range(0, 50_000).Select(i => ".c" + i));
        var repeated = string.Join(",", Enumerable.Repeat("p", 20_000));
        var paragraphs = string.Concat(Enumerable.Repeat("<p>t</p>", 20_000));

        var watch = Stopwatch.StartNew();
        Assert.Equal(Red, Styled($"{compound} {{ color: red }}", $"<p id=x class='{classes}'>t").Color);
        Assert.Equal(Red, Styled($"{repeated} {{ color: red }}", paragraphs + "<p id=x>t").Color);
        Assert.Equal(Black, Styled($"{selector} {{ color: red }} div > div > div > div p {{ margin: 1pt }}", deep).Color);
        Assert.Equal(Black, Styled(many.ToString(), "<p id=x>t").Color);
        Assert.Equal(Black, Styled(new string('(', 100_000) + new string('{', 100_000), "<p id=x>t").Color);
        Assert.Equal(Black, Styled(string.Concat(Enumerable.Repeat("@media print {", 10_000)) + "p { color: red }", "<p id=x>t").Color);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), watch.Elapsed.ToString());

        var huge = Styled("div { font-size: 1000em; margin-top: 1e300em }", deep.Replace("<p id=x>", "<p id=x style='margin-left: 1e400pt'>", StringComparison.Ordinal));
        Assert.True(double.IsFinite(huge.FontSize));

        var random = new Random(6);
        const string Alphabet = "ap#.x >{}():;!,\"'/*\\@-1%e ";
        for (var n = 0; n < 2_000; n++)
        {
            var css = new string([.. Enumerable.Range(0, random.Next(40)).Select(_ => Alphabet[random.Next(Alphabet.Length)])]);
            _ = Style($"<style>{css}</style><p id=x style='{css.Replace("'", "", StringComparison.Ordinal)}'>t");
        }
    }

    [Fact]
    public void CustomProperties_AreInherited_AndSubstitutedByVar()
    {
        Assert.Equal(Red, Styled(":root { --brand: red } p { color: var(--brand) }", "<p id=x>a").Color);
        Assert.Equal(Blue, Styled(":root { --brand: red } .b { --brand: blue } p { color: var(--brand) }", "<div class=b><p id=x>a</p></div>").Color);
        Assert.Equal(Red, Styled("p { color: var(--missing, red) }", "<p id=x>a").Color);
        Assert.Equal(Red, Styled("p { color: var(--a) } :root { --a: var(--b); --b: red }", "<p id=x>a").Color);
        Assert.Equal(Red, Styled("", "<div style='--c: red'><p id=x style='color: var(--c)'>a</p></div>").Color);
        // A reference to nothing makes the property unset, over what came before: inherited, or initial.
        Assert.Equal(Red, Styled("p { color: blue; color: var(--missing) }", "<div style='color: red'><p id=x>a</p></div>").Color);
        Assert.Equal(0, Styled("p { padding-top: 9px; padding-top: var(--missing) }", "<p id=x>a").Padding.Top.Value);
        Assert.Equal(Black, Styled(":root { --a: var(--a) } p { color: var(--a) }", "<p id=x>a").Color);
        Assert.Equal(Blue, Styled(":root { --Brand: blue; --brand: red } p { color: var(--Brand) }", "<p id=x>a").Color);
        Assert.Equal(Red, Styled(":root p { color: red }", "<p id=x>a").Color);
        Assert.Equal(Red, Styled("p { color: blue } :root p { color: red } html p { color: blue }", "<p id=x>a").Color); // :root weighs as a class
        Assert.Equal(Black, Styled("p:hover { color: red }", "<p id=x>a").Color);
        Assert.Equal(Black, Styled("p:root { color: red }", "<p id=x>a").Color);
    }

    [Fact]
    public void Var_InAShorthand_SetsEveryLonghand()
    {
        var style = Styled(":root { --edge: 1px solid red } p { border: var(--edge) }", "<p id=x>a");
        Assert.Equal(Red, style[CssProperty.BorderTopColor]);
        Assert.Equal(Red, style[CssProperty.BorderLeftColor]);
    }
}
