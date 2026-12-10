// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Thor.Pdf.Document;
using Thor.Pdf.Geometry;
using Thor.Pdf.Html;

namespace Thor.Pdf.Tests.Html;

/// <summary>Flex rows, CSS grids, floats and absolute positioning, checked by where their words land.</summary>
public sealed class HtmlLayoutModelTests
{
    // A4 width in points, the default half-inch margins: the content box spans 36 to 559.28.
    private const double PageWidth = 595.2756;

    private static PdfDocument Converted(string html)
    {
        using var document = HtmlConverter.Convert("<style>body{margin:0;font:10pt Helvetica}</style>" + html);
        using var output = new MemoryStream();
        document.Save(output);
        return PdfDocument.Open(output.ToArray());
    }

    /// <summary>The box of <paramref name="word"/>, found by a search on page <paramref name="page"/>.</summary>
    private static PdfRectangle Where(PdfDocument document, string word, int page = 0) =>
        document.Pages[page].Search(word, new Thor.Pdf.Search.PdfSearchOptions { CaseSensitive = true, WholeWord = true })[0].Rectangles[0];

    [Fact]
    public void FlexItems_SitSideBySide_GrowingIntoTheSpaceLeft()
    {
        using var document = Converted("<div style='display:flex;gap:10pt'><div style='flex:1'>UN</div><div style='flex:2'>DEUX</div><div style='width:50pt'>TROIS</div></div>");
        var (one, two, three) = (Where(document, "UN"), Where(document, "DEUX"), Where(document, "TROIS"));
        Assert.Equal(one.Bottom, two.Bottom, 1);
        Assert.Equal(one.Bottom, three.Bottom, 1);
        // 523.28 wide: 50 for TROIS, 20 of gaps, 453.28 shared 1 : 2.
        Assert.Equal(36, one.Left, 0);
        Assert.Equal(36 + 151.09 + 10, two.Left, 0);
        Assert.Equal(PageWidth - 36 - 50, three.Left, 0);
    }

    [Fact]
    public void FlexJustifyContent_AndWrap_PlaceTheLines()
    {
        using var centred = Converted("<div style='display:flex;justify-content:space-between'><span>GAUCHE</span><span>DROITE</span></div>");
        Assert.Equal(36, Where(centred, "GAUCHE").Left, 0);
        Assert.Equal(PageWidth - 36, Where(centred, "DROITE").Right, 0);

        using var wrapped = Converted("<div style='display:flex;flex-wrap:wrap'><div style='width:300pt'>PREMIER</div><div style='width:300pt'>SECOND</div></div>");
        Assert.True(Where(wrapped, "SECOND").Top < Where(wrapped, "PREMIER").Bottom, "the second item wraps below the first");
        Assert.Equal(36, Where(wrapped, "SECOND").Left, 0);
    }

    [Fact]
    public void GridTracks_SizeTheColumns_AndItemsFillTheRows()
    {
        using var document = Converted("<div style='display:grid;grid-template-columns:100pt 1fr repeat(2, 50pt);column-gap:10pt;row-gap:5pt'>" +
            "<div>A1</div><div>B1</div><div>C1</div><div>D1</div><div style='grid-column:span 2'>A2</div><div>C2</div></div>");
        Assert.Equal(36, Where(document, "A1").Left, 0);
        Assert.Equal(146, Where(document, "B1").Left, 0);
        Assert.Equal(PageWidth - 36 - 50, Where(document, "D1").Left, 0);
        Assert.Equal(Where(document, "A1").Bottom, Where(document, "D1").Bottom, 1);
        Assert.True(Where(document, "A2").Top < Where(document, "A1").Bottom - 5);
        Assert.Equal(Where(document, "C1").Left, Where(document, "C2").Left, 0);
    }

    [Fact]
    public void AFloat_SitsBesideTheTextThatFollows()
    {
        using var right = Converted("<div style='float:right;width:150pt'>FLOTTANT</div><p>DEBUT du texte qui coule à gauche.</p><div style='clear:both'>APRES</div>");
        var (box, text) = (Where(right, "FLOTTANT"), Where(right, "DEBUT"));
        Assert.Equal(PageWidth - 36 - 150, box.Left, 0);
        Assert.True(Math.Abs(box.Top - text.Top) < 15, $"float at {box.Top}, text at {text.Top}");
        Assert.True(Where(right, "APRES").Top < box.Bottom);

        using var left = Converted("<img src='data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVR4nGP4z8AAAAMBAQDJ/pLvAAAAAElFTkSuQmCC' style='float:left;width:60pt;height:40pt'><p>COTE de l'image.</p>");
        Assert.Equal(36 + 60, Where(left, "COTE").Left, 0);
    }

    [Fact]
    public void AbsoluteBoxes_ArePlacedInTheirContainingBlock()
    {
        using var page = Converted("<style>@page{margin:0}</style><p>Corps</p><div style='position:absolute;left:100pt;top:200pt'>TAMPON</div>");
        var stamp = Where(page, "TAMPON");
        Assert.Equal(100, stamp.Left, 0);
        Assert.InRange(page.Pages[0].MediaBox.Top - stamp.Top, 200, 212);

        using var inner = Converted("<div style='position:relative;margin-left:50pt;height:100pt'><div style='position:absolute;right:0;top:20pt;width:80pt'>COIN</div>Texte</div>");
        Assert.Equal(PageWidth - 36 - 80, Where(inner, "COIN").Left, 0);
        Assert.InRange(Where(inner, "Texte").Top - Where(inner, "COIN").Top, 15, 25);
    }

    [Fact]
    public void MinAndMaxSizes_BoundBlocks()
    {
        using var centred = Converted("<div style='max-width:200pt;margin:0 auto'>MILIEU</div>");
        Assert.Equal(36 + ((PageWidth - 72 - 200) / 2), Where(centred, "MILIEU").Left, 0);

        using var narrow = Converted("<div style='max-width:60pt'>ALPHA BETA</div>");
        Assert.True(Where(narrow, "BETA").Top < Where(narrow, "ALPHA").Bottom, "the words wrap within 60pt");

        using var wide = Converted("<div style='width:10pt;min-width:200pt'>ALPHA BETA</div>");
        Assert.Equal(Where(wide, "ALPHA").Bottom, Where(wide, "BETA").Bottom, 1);

        using var tall = Converted("<div style='min-height:100pt'>HAUT</div><div>BAS</div>");
        Assert.InRange(Where(tall, "HAUT").Top - Where(tall, "BAS").Top, 99, 102);

        using var capped = Converted("<div style='height:300pt;max-height:50pt'>HAUT</div><div>BAS</div>");
        Assert.InRange(Where(capped, "HAUT").Top - Where(capped, "BAS").Top, 49, 52);
    }

    [Fact]
    public void MaxWidth_ShrinksAnImage_InProportion()
    {
        // A 2 by 1 pixel PNG, drawn 1000 by 500 pixels, then held to the content width.
        const string Png = "iVBORw0KGgoAAAANSUhEUgAAAAIAAAABCAIAAAB7QOjdAAAADUlEQVR4nGP4zwAE/wEHAAH/4iOeWQAAAABJRU5ErkJggg==";
        using var document = Converted($"<img src='data:image/png;base64,{Png}' style='width:1000px;max-width:100%'>");
        var image = Assert.Single(document.Pages[0].GetImages());
        Assert.Equal(PageWidth - 72, image.Bounds.Width, 0);
        Assert.Equal(image.Bounds.Width / 2, image.Bounds.Height, 0);
    }

    [Fact]
    public void ColorsWithAlpha_PaintThroughAnOpacity()
    {
        using var document = Converted("<div style='background:rgba(255,0,0,.5);border:2pt solid #0000ff99'><span style='color:rgba(0,0,0,.25)'>VOILE</span></div>");
        var page = (Thor.Pdf.Model.PdfDictionary)document.GetObject(new Thor.Pdf.Model.PdfReference(document.PageObjectNumbers()[0], 0))!;
        var resources = (Thor.Pdf.Model.PdfDictionary)document.Resolve(page["Resources"])!;
        var states = ((Thor.Pdf.Model.PdfDictionary)document.Resolve(resources["ExtGState"])!)
            .Select(entry => (Thor.Pdf.Model.PdfDictionary)document.Resolve(entry.Value)!)
            .SelectMany(state => state.Where(e => e.Key is "ca" or "CA").Select(e => Math.Round(((Thor.Pdf.Model.PdfNumber)e.Value).Value, 2)))
            .ToHashSet();
        Assert.Contains(0.5, states);
        Assert.Contains(0.25, states);
        Assert.Contains(0.6, states); // The border's #0000ff99.
        Assert.Contains("VOILE", document.ExtractText(), StringComparison.Ordinal);
    }

    [Fact]
    public void RelativePositioning_MovesTheBox_AndLeavesItsPlaceInTheFlow()
    {
        using var still = Converted("<div style='position:relative'>DECALE</div><div>SUIVANT</div>");
        using var moved = Converted("<div style='position:relative;left:30pt;top:20pt'>DECALE<div style='position:absolute;left:0;top:40pt'>ANCRE</div></div><div>SUIVANT</div>");
        Assert.Equal(Where(still, "DECALE").Left + 30, Where(moved, "DECALE").Left, 0);
        Assert.Equal(Where(still, "DECALE").Top - 20, Where(moved, "DECALE").Top, 0);
        Assert.Equal(Where(still, "SUIVANT").Top, Where(moved, "SUIVANT").Top, 0);
        Assert.Equal(36 + 30, Where(moved, "ANCRE").Left, 0); // Its absolute content moves with it.

        using var fromRight = Converted("<div style='position:relative;right:10pt;bottom:5pt'>DECALE</div>");
        Assert.Equal(Where(still, "DECALE").Left - 10, Where(fromRight, "DECALE").Left, 0);
        Assert.Equal(Where(still, "DECALE").Top + 5, Where(fromRight, "DECALE").Top, 0);
    }

    [Fact]
    public void AColumnFlexContainer_StacksAlignsAndReverses()
    {
        using var centred = Converted("<div style='display:flex;flex-direction:column;align-items:center;row-gap:30pt'><div>MILIEU</div><div style='align-self:flex-end'>DROITE</div></div>");
        var middle = Where(centred, "MILIEU");
        Assert.Equal(PageWidth / 2, (middle.Left + middle.Right) / 2, 0);
        Assert.Equal(PageWidth - 36, Where(centred, "DROITE").Right, 0);
        Assert.InRange(middle.Bottom - Where(centred, "DROITE").Top, 30, 35); // The gap, and the lines' half-leading.

        using var reversed = Converted("<div style='display:flex;flex-direction:column-reverse'><div>PREMIER</div><div>SECOND</div></div>");
        Assert.True(Where(reversed, "SECOND").Bottom > Where(reversed, "PREMIER").Top, "the second item comes first");
    }

    [Fact]
    public void FlexAndGridItems_KeepTheirMargins_AndAlignSelf()
    {
        using var margins = Converted("<div style='display:flex'><div style='margin-left:20pt;margin-top:15pt'>MARGE</div><div>VOISIN</div></div>");
        Assert.Equal(56, Where(margins, "MARGE").Left, 0);
        Assert.InRange(Where(margins, "VOISIN").Top - Where(margins, "MARGE").Top, 14, 16);

        using var grid = Converted("<div style='display:grid;grid-template-columns:100pt 100pt'><div style='margin-left:10pt'>CASE</div><div>AUTRE</div></div>");
        Assert.Equal(46, Where(grid, "CASE").Left, 0);
        Assert.Equal(136, Where(grid, "AUTRE").Left, 0);

        using var self = Converted("<div style='display:flex;align-items:flex-start'><div style='height:100pt'>GRAND</div><div style='align-self:flex-end'>BAS</div><div>HAUT</div></div>");
        Assert.Equal(Where(self, "GRAND").Top, Where(self, "HAUT").Top, 0);
        Assert.True(Where(self, "GRAND").Top - Where(self, "BAS").Top > 80, "align-self puts the item at the line's end");
    }
}
