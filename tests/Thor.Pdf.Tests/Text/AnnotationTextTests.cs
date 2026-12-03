// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using Thor.Pdf.Document;
using Thor.Pdf.Geometry;
using Thor.Pdf.Tests.TestSupport;
using static Thor.Pdf.Tests.TestSupport.TestDocuments;

namespace Thor.Pdf.Tests.Text;

/// <summary>The normal appearances of annotations are read with the page text (ISO 32000-1, 12.5.5).</summary>
public sealed class AnnotationTextTests
{
    private const string FieldRect = "[100 600 300 620]";

    [Fact]
    public void Appearances_AreReadWithThePageTextInTheirRectangle()
    {
        using var document = Open(TextAt(72, 700, "Page"), (b, f) => [Annotation("/Widget /FT /Tx /V (Jean)", FieldRect, Appearance(b, f, TextAt(2, 5, "Jean")))]);

        var text = document.Pages[0].GetText();
        Assert.Equal("Page\nJean", text.Text);
        Assert.Equal(102, text.Lines[1].Bounds.Left, 3);
        AssertInside(new PdfRectangle(100, 600, 300, 620), text.Lines[1].Bounds);
    }

    [Fact]
    public void FieldsDrawnOverPrintedText_AreReadOnALineOfTheirOwn()
    {
        // A comb field over the dot leaders of a printed form: its digits share the dots' baseline, between them.
        const string Digits = "BT /F1 10 Tf 2.5 5 Td (1) Tj 10 0 Td (2) Tj 10 0 Td (3) Tj ET";
        using var document = Open(TextAt(72, 605, "Tel") + TextAt(100, 605, "......"), (b, f) => [Annotation("/Widget /FT /Tx", "[100 600 130 620]", Appearance(b, f, Digits, bbox: "[0 0 30 20]"))]);

        var text = document.Pages[0].GetText();
        Assert.Equal(["Tel ......", "1 2 3"], text.Lines.Select(line => line.Text));
    }

    [Fact]
    public void FieldsBesideTheirLabel_StayOnTheLabelsLine()
    {
        using var document = Open(TextAt(72, 605, "Name"), (b, f) => [Annotation("/Widget /FT /Tx", FieldRect, Appearance(b, f, TextAt(2, 5, "Jean")))]);

        Assert.Equal("Name Jean", document.Pages[0].ExtractText());
    }

    [Fact]
    public void FieldsBesideTheirLabel_StayOnItsLineWhenAnotherAnnotationCoversPageText()
    {
        // The note's rectangle covers the page's X, but the note writes on a line of its own: Jean, beside its label, stays.
        using var document = Open(TextAt(72, 605, "Name") + TextAt(400, 605, "X"), (b, f) =>
        [
            Annotation("/Widget /FT /Tx", FieldRect, Appearance(b, f, TextAt(2, 5, "Jean"))),
            Annotation("/FreeText", "[390 600 450 660]", Appearance(b, f, TextAt(2, 45, "Note"), bbox: "[0 0 60 60]")),
        ]);

        Assert.Equal("Note\nName Jean X", document.Pages[0].ExtractText());
    }

    [Fact]
    public void FieldsWhoseRectangleTakesTheSpaceAfterTheirLabel_StayOnItsLine()
    {
        using var document = Open(TextAt(72, 605, "Name "), (b, f) => [Annotation("/Widget /FT /Tx", "[93 600 300 620]", Appearance(b, f, TextAt(4, 5, "Jean")))]);

        Assert.Single(document.Pages[0].GetText().Lines);
    }

    [Fact]
    public void FieldsOverPrintedText_AreLeftOnItsLinePastTheTestBudget()
    {
        // 1,000 one-digit fields over 1,100 dots on one line need 1.1 million rectangle tests, over the 1 million allowed.
        using var document = Open(TextAt(0, 605, new string('.', 1100)), (b, f) =>
        {
            var appearance = Appearance(b, f, TextAt(1, 5, "1"), bbox: "[0 0 5 20]");
            return [.. Enumerable.Range(0, 1000).Select(i => Annotation("/Widget /FT /Tx", string.Create(CultureInfo.InvariantCulture, $"[{i * 5} 600 {(i * 5) + 5} 620]"), appearance))];
        });

        Assert.Single(document.Pages[0].GetText().Lines);
    }

    [Fact]
    public void Appearances_AreScaledFromTheirBoundingBoxToTheRectangle()
    {
        using var document = Open("", (b, f) => [Annotation("/FreeText", FieldRect, Appearance(b, f, TextAt(0, 2, "AB", size: 5), bbox: "[0 0 100 10]"))]);

        var line = Assert.Single(document.Pages[0].GetText().Lines);
        Assert.Equal(100, line.Bounds.Left, 3);
        Assert.Equal(110, line.Bounds.Right, 3);
    }

    [Fact]
    public void Appearances_ApplyTheirMatrixBeforeTheRectangle()
    {
        // The matrix turns the box a quarter left, to [-20 0 0 100], which the rectangle then receives as it is.
        using var document = Open("", (b, f) => [Annotation("/FreeText", "[100 600 120 700]", Appearance(b, f, TextAt(5, 5, "AB"), bbox: "[0 0 100 20]", extra: "/Matrix [0 1 -1 0 0 0]"))]);

        var glyph = document.Pages[0].GetText().Glyphs[0];
        Assert.Equal("A", glyph.Text);
        Assert.Equal(107, glyph.Bounds.Left, 3);
        Assert.Equal(605, glyph.Bounds.Bottom, 3);
        Assert.Equal(117, glyph.Bounds.Right, 3);
        Assert.Equal(610, glyph.Bounds.Top, 3);
    }

    [Fact]
    public void Appearances_StartFromTheInitialGraphicsState()
    {
        // The page leaves a scaling in place: the appearance must not inherit it.
        using var document = Open("2 0 0 2 0 0 cm " + TextAt(10, 300, "Page"), (b, f) => [Annotation("/FreeText", "[100 100 300 120]", Appearance(b, f, TextAt(2, 5, "Note")))]);

        var text = document.Pages[0].GetText();
        Assert.Equal("Page\nNote", text.Text);
        Assert.Equal(102, text.Lines[1].Bounds.Left, 3);
    }

    [Theory]
    [InlineData("/Widget", 2)]
    [InlineData("/Widget", 32)]
    [InlineData("/Widget", 34)]
    [InlineData("/Unknown", 1)]
    public void HiddenAnnotations_AreSkipped(string subtype, int flags)
    {
        using var document = Open(TextAt(72, 700, "Page"), (b, f) => [Annotation(subtype + Flags(flags), FieldRect, Appearance(b, f, TextAt(2, 5, "Hidden")))]);

        Assert.Equal("Page", document.Pages[0].ExtractText());
    }

    [Theory]
    [InlineData("/FreeText", 1)]
    [InlineData("/Widget", 4)]
    [InlineData("/Unknown", 0)]
    public void VisibleAnnotations_AreRead(string subtype, int flags)
    {
        using var document = Open("", (b, f) => [Annotation(subtype + Flags(flags), FieldRect, Appearance(b, f, TextAt(2, 5, "Shown")))]);

        Assert.Equal("Shown", document.Pages[0].ExtractText());
    }

    [Fact]
    public void AppearanceStates_AreChosenByTheAppearanceState()
    {
        using var document = Open("", (b, f) => [Annotation("/Widget /FT /Btn /AS /On", FieldRect, $"<< /On {Appearance(b, f, TextAt(2, 5, "On"))} /Off {Appearance(b, f, TextAt(2, 5, "Off"))} >>")]);

        Assert.Equal("On", document.Pages[0].ExtractText());
    }

    [Fact]
    public void AppearanceStates_WithoutAStateDrawNothing()
    {
        using var document = Open(TextAt(72, 700, "Page"), (b, f) => [Annotation("/Widget /FT /Btn", FieldRect, $"<< /On {Appearance(b, f, TextAt(2, 5, "On"))} >>")]);

        Assert.Equal("Page", document.Pages[0].ExtractText());
    }

    [Fact]
    public void MalformedAnnotations_AreIgnored()
    {
        using var document = Open(TextAt(72, 700, "Page"), (b, f) =>
        [
            "42",
            "<< /Type /Annot /Subtype /Text /Rect [0 0 10 10] /Contents (No appearance) >>",
            "<< /Type /Annot /Subtype /FreeText /Rect [0 0 10 10] /AP << /N 7 >> >>",
            $"<< /Type /Annot /Subtype /FreeText /AP << /N {Appearance(b, f, TextAt(2, 5, "NoRect"))} >> >>",
            Annotation("/FreeText", "[0 0 10]", Appearance(b, f, TextAt(2, 5, "ShortRect"))),
            Annotation("/FreeText", "[100 600 100 620]", Appearance(b, f, TextAt(2, 5, "FlatRect"))),
            Annotation("/FreeText", FieldRect, Appearance(b, f, TextAt(2, 5, "FlatBox"), bbox: "[0 0 0 20]")),
            Annotation("/FreeText", FieldRect, Appearance(b, f, TextAt(2, 5, "NoBox"), bbox: "null")),
        ]);

        Assert.Equal("Page", document.Pages[0].ExtractText());
    }

    [Fact]
    public void Annotations_ThatAreNotAnArrayAreIgnored()
    {
        var builder = new TestPdfBuilder();
        var font = builder.Add(MonoFont());
        using var document = PdfDocument.Open(SinglePage(builder, $"<< /Font << /F1 {font} 0 R >> >>", TextAt(72, 700, "Page"), "/Annots 5"));

        Assert.Equal("Page", document.Pages[0].ExtractText());
    }

    [Fact]
    public void Appearances_ThatDrawThemselvesAreSkippedWithAWarning()
    {
        var builder = new TestPdfBuilder();
        var font = builder.Add(MonoFont());
        var form = builder.Reserve();
        // Each level draws lower, so that a second level would not be removed as a duplicate of the first.
        var content = TextAt(2, 5, "Loop") + "1 0 0 1 0 -20 cm /Self Do";
        builder.Set(form, $"<< /Type /XObject /Subtype /Form /BBox [0 0 200 20] /Resources << /Font << /F1 {font} 0 R >> /XObject << /Self {form} 0 R >> >> /Length {content.Length} >>\nstream\n{content}\nendstream");
        var annotation = builder.Add(Annotation("/FreeText", FieldRect, $"{form} 0 R"));
        using var document = PdfDocument.Open(SinglePage(builder, "<< >>", "", $"/Annots [{annotation} 0 R]"));

        var text = document.Pages[0].GetText();
        Assert.Equal("Loop", text.Text);
        Assert.Contains(text.Warnings, w => w.Contains("Self", StringComparison.Ordinal));
    }

    [Fact]
    public void Search_FindsTheTextOfAFilledField()
    {
        using var document = Open(TextAt(72, 700, "Name:"), (b, f) => [Annotation("/Widget /FT /Tx /V (Jean Dupont)", FieldRect, Appearance(b, f, TextAt(2, 5, "Jean Dupont")))]);

        var hit = Assert.Single(document.Search("dupont"));
        AssertInside(new PdfRectangle(100, 600, 300, 620), Assert.Single(hit.Rectangles));
    }

    [Theory]
    [InlineData("[100 600 300 620]", "[10 10 110 20]")]
    [InlineData("[300 620 100 600]", "[110 20 10 10]")]
    public void Appearances_WhoseBoxIsNotAtTheOrigin_AreMovedThenScaled(string rect, string bbox)
    {
        // The box lands on a rectangle twice as wide and high: the glyph box [12 14 14.5 19] of the form goes to [104 608 109 618].
        using var document = Open("", (b, f) => [Annotation("/FreeText", rect, Appearance(b, f, TextAt(12, 15, "AB", size: 5), bbox: bbox))]);

        var glyph = document.Pages[0].GetText().Glyphs[0];
        Assert.Equal(104, glyph.Bounds.Left, 3);
        Assert.Equal(608, glyph.Bounds.Bottom, 3);
        Assert.Equal(109, glyph.Bounds.Right, 3);
        Assert.Equal(618, glyph.Bounds.Top, 3);
    }

    [Fact]
    public void Appearances_WithoutResources_UseThoseOfThePage()
    {
        using var document = Open("", (b, _) => [Annotation("/FreeText", FieldRect, string.Create(CultureInfo.InvariantCulture, $"{b.AddStream(TextAt(2, 5, "Note"), "/Type /XObject /Subtype /Form /BBox [0 0 200 20]")} 0 R"))]);

        Assert.Equal("Note", document.Pages[0].ExtractText());
    }

    [Fact]
    public void CheckBoxes_DrawnWithZapfDingbats_ShowTheirMark()
    {
        var builder = new TestPdfBuilder();
        var dingbats = builder.Add("<< /Type /Font /Subtype /Type1 /BaseFont /ZapfDingbats >>");
        var on = builder.AddStream("BT /ZaDb 10 Tf 2 5 Td (4) Tj ET", string.Create(CultureInfo.InvariantCulture, $"/Type /XObject /Subtype /Form /BBox [0 0 20 20] /Resources << /Font << /ZaDb {dingbats} 0 R >> >>"));
        var box = builder.Add(string.Create(CultureInfo.InvariantCulture, $"<< /Type /Annot /Subtype /Widget /FT /Btn /AS /Yes /Rect [100 600 120 620] /AP << /N << /Yes {on} 0 R >> >> >>"));
        using var document = PdfDocument.Open(SinglePage(builder, "<< >>", "", string.Create(CultureInfo.InvariantCulture, $"/Annots [{box} 0 R]")));

        Assert.Equal("✔", document.Pages[0].ExtractText());
    }

    [Fact]
    public void Annotations_CountAgainstTheOperationsOfThePage()
    {
        // Annotations without an appearance run no operator, yet a page that lists millions of them must stop.
        var annotations = Enumerable.Repeat("<< /Type /Annot /Subtype /Link /Rect [0 0 10 10] >>", 10).ToList();
        using var document = Open("", (_, _) => annotations, new PdfOpenOptions { MaxOperationsPerPage = 5 });

        Assert.Throws<PdfLimitExceededException>(() => document.Pages[0].GetText());
    }

    [Fact]
    public void Appearances_DoNotRestoreAStateThePageLeftSaved()
    {
        // The page never restores its q; the stray Q of the appearance must not pop it and lose the placement.
        using var document = Open("q 2 0 0 2 0 0 cm " + TextAt(10, 300, "Page"), (b, f) => [Annotation("/FreeText", "[100 100 300 120]", Appearance(b, f, "Q " + TextAt(2, 5, "Note")))]);

        Assert.Equal(102, document.Pages[0].GetText().Lines[1].Bounds.Left, 3);
    }

    [Fact]
    public void Appearances_DoNotInheritTheSavesThePageCouldNotStack()
    {
        // 1100 unbalanced q overflow the stack of 1024: the Q of the appearance must undo its own q, not a skipped one.
        var content = string.Concat(Enumerable.Repeat("q ", 1100)) + TextAt(72, 700, "Page");
        using var document = Open(content, (b, f) => [Annotation("/FreeText", "[100 100 300 120]", Appearance(b, f, "q 1 0 0 1 50 0 cm Q " + TextAt(2, 5, "Note")))]);

        Assert.Equal(102, document.Pages[0].GetText().Lines[1].Bounds.Left, 3);
    }

    [Fact]
    public void Appearances_DoNotCloseMarkedContentThePageLeftOpen()
    {
        // A stray EMC in the appearance must not end the page's /ActualText span and replace the page text with it.
        using var document = Open("/Span << /ActualText (X) >> BDC " + TextAt(72, 700, "Page"), (b, f) => [Annotation("/FreeText", FieldRect, Appearance(b, f, TextAt(2, 5, "Note") + "EMC"))]);

        Assert.Equal("Page\nNote", document.Pages[0].ExtractText());
    }

    /// <summary>A one-page document that draws <paramref name="content"/> and lists the annotations <paramref name="annotations"/> returns.</summary>
    private static PdfDocument Open(string content, Func<TestPdfBuilder, int, IReadOnlyList<string>> annotations, PdfOpenOptions? options = null)
    {
        var builder = new TestPdfBuilder();
        var font = builder.Add(MonoFont());
        var references = annotations(builder, font).Select(body => string.Create(CultureInfo.InvariantCulture, $"{builder.Add(body)} 0 R")).ToList();
        return PdfDocument.Open(SinglePage(builder, $"<< /Font << /F1 {font} 0 R >> >>", content, $"/Annots [{string.Join(' ', references)}]"), options);
    }

    private static string Annotation(string subtypeAndEntries, string rect, string normalAppearance) =>
        $"<< /Type /Annot /Subtype {subtypeAndEntries} /Rect {rect} /AP << /N {normalAppearance} >> >>";

    /// <summary>Adds a form XObject that uses font F1 and returns a reference to it.</summary>
    private static string Appearance(TestPdfBuilder builder, int font, string content, string bbox = "[0 0 200 20]", string extra = "") =>
        string.Create(CultureInfo.InvariantCulture, $"{builder.AddStream(content, $"/Type /XObject /Subtype /Form /BBox {bbox} /Resources << /Font << /F1 {font} 0 R >> >> {extra}")} 0 R");

    private static string Flags(int flags) => string.Create(CultureInfo.InvariantCulture, $" /F {flags}");

    private static void AssertInside(PdfRectangle outer, PdfRectangle inner) =>
        Assert.True(inner.Left >= outer.Left && inner.Bottom >= outer.Bottom && inner.Right <= outer.Right && inner.Top <= outer.Top, $"{inner} is not inside {outer}.");
}
