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
}
