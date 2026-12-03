// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Text;
using Thor.Pdf.Document;
using Thor.Pdf.Search;

namespace Thor.Pdf.Tests.Integration;

/// <summary>
/// Files produced by real tools: pdfLaTeX (embedded Type 1 fonts, T1 encoding through /Differences, ligatures,
/// hyphenation; for latex-annotations, form fields and FreeText annotations whose text is only in their appearance;
/// for latex-bitmap, Metafont bitmaps in Type 3 fonts named /a&lt;code&gt;)
/// and Microsoft Edge (Type 3 fonts for the CFF fonts of edge-invoice, Type 0 TrueType fonts for
/// edge-truetype, both with ToUnicode CMaps). Sources and the build script are in Fixtures/src and
/// scripts/build_fixtures.py; only freely licensed fonts are embedded.
/// </summary>
public sealed class RealWorldFixtureTests
{
    /// <summary>The text of edge-truetype.pdf, printed by Edge with DejaVu Sans embedded as Type 0 TrueType fonts.</summary>
    private static readonly string[] EdgeTrueTypeLines =
    [
        "Relevé de compte n° 2026-12",
        "Virement reçu de « Société Générale » : 1 250,00 € le 3 décembre.",
        "Référence FR76-3000-4000, œuvre, naïve, Ærø, ½ et ‰.",
        "Ελληνικά : αβγδ — Кириллица : абвгд — Tiếng Việt.",
    ];

    private static PdfDocument OpenFixture(string name) => PdfDocument.Open(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    [Fact]
    public void Latex_ExtractsAccentsLigaturesAndReadingOrder()
    {
        using var document = OpenFixture("latex-fr.pdf");
        Assert.Equal(2, document.Pages.Count);
        var text = document.Pages[0].ExtractText();
        Assert.StartsWith("Rapport de reconnaissance\nL’équipe a réalisé une étude", text, StringComparison.Ordinal);
        Assert.Contains("Besançon, où la société", text, StringComparison.Ordinal);
        Assert.Contains("Texte vertical", text, StringComparison.Ordinal);
        Assert.Empty(document.Pages[0].GetText().Warnings);
    }

    [Theory]
    [InlineData("efficace", 1)]
    [InlineData("fiabilité", 1)]
    [InlineData("réflexions", 1)]
    [InlineData("caractères", 1)]
    [InlineData("Texte vertical", 1)]
    [InlineData("Zéphyr", 2)]
    [InlineData("1234,56 euros", 2)]
    public void Latex_FindsWordsWithLigaturesHyphenationAndRotation(string query, int page)
    {
        using var document = OpenFixture("latex-fr.pdf");
        var hit = Assert.Single(document.Search(query));
        Assert.Equal(page, hit.PageNumber);
    }

    [Fact]
    public void Latex_HighlightsAHyphenatedWordOnBothLines()
    {
        using var document = OpenFixture("latex-fr.pdf");
        var hit = Assert.Single(document.Search("caractères"));
        Assert.Equal("carac-\ntères", hit.Text);
        Assert.Equal(2, hit.Rectangles.Count);
        Assert.True(hit.Rectangles[0].Bottom > hit.Rectangles[1].Top - 2);
    }

    [Fact]
    public void Latex_FindsRotatedTextWithAVerticalHighlight()
    {
        using var document = OpenFixture("latex-fr.pdf");
        var area = Assert.Single(Assert.Single(document.Search("texte vertical")).Rectangles);
        Assert.True(area.Height > 4 * area.Width);
    }

    [Fact]
    public void LatexColumns_ReadsOneColumnAfterTheOtherAndTheTableRowByRow()
    {
        using var document = OpenFixture("latex-columns.pdf");
        var lines = document.Pages[0].GetText().Lines.Select(line => line.Text).ToList();

        Assert.Equal("Lire une page en deux colonnes", lines[0]);
        Assert.StartsWith("Première colonne.", lines[1], StringComparison.Ordinal);
        Assert.Equal(["Ville Jours Prix", "Paris 12 3,50", "Lyon 8 2,75", "Nantes 5 1,90"], lines.Skip(lines.IndexOf("Ville Jours Prix")).Take(4));
        Assert.Equal(lines.IndexOf("Fin de la première colonne.") + 1, lines.FindIndex(line => line.StartsWith("Seconde colonne.", StringComparison.Ordinal)));
        Assert.EndsWith("Fin de la seconde colonne.", lines[^1], StringComparison.Ordinal);
    }

    [Fact]
    public void LatexBitmapFonts_ReadTheT1AndOt1EncodingsOfTex()
    {
        // pdfTeX draws Metafont bitmaps as Type 3 fonts named /a<code>, without ToUnicode: the TeX encoding gives the text.
        using var document = OpenFixture("latex-bitmap.pdf");
        var lines = document.Pages[0].GetText().Lines.Select(line => line.Text).ToList();

        Assert.Equal("Première ligne : « Œuvre » d’été, ﬁn et ﬂou, 1–2 et “guillemets”.", lines[0]);
        Assert.Equal("Second line: “oﬃce” – ﬂuﬀy aﬃnity.", lines[1]);

        // The TS1 bullet (code 136) has no letter to tell its encoding: unknown rather than the Ĺ of T1.
        Assert.Equal("Puce : � ﬁn.", lines[2]);
    }

    [Fact]
    public void LatexAnnotations_ReadsFilledFieldsAndFreeTextButNotHiddenOnes()
    {
        using var document = OpenFixture("latex-annotations.pdf");
        var text = document.Pages[0].GetText();
        Assert.Equal("Formulaire d’inscription\nNom : Jean Dupont\nVille : Lyon\nNote : vérifier l’adresse\nSignature du demandeur", text.Text);
        Assert.Empty(text.Warnings);
    }

    [Fact]
    public void LatexAnnotations_HighlightsAFieldValueInsideItsWidget()
    {
        using var document = OpenFixture("latex-annotations.pdf");
        var area = Assert.Single(Assert.Single(document.Search("jean dupont")).Rectangles);

        // The /Rect pdfTeX wrote for the widget: [90.94 501.15 152.75 510.79].
        Assert.True(area.Left >= 90.9 && area.Right <= 152.8 && area.Bottom >= 501.1 && area.Top <= 510.8, area.ToString());
    }

    [Fact]
    public void Edge_ExtractsTheInvoiceInReadingOrder()
    {
        using var document = OpenFixture("edge-invoice.pdf");
        var lines = document.Pages[0].GetText().Lines.Select(line => line.Text).ToArray();
        Assert.Equal(
            [
                "Facture n° 2026-0042",
                "Client : Société Générale de l’Électronique, Lyon",
                "Désignation Quantité Prix",
                "Licence annuelle « Thor.Pdf » 3 1 250,00 €",
                "Merci de régler avant le 30 novembre 2026. Référence de paiement : FR76-3000-4000.",
                "Texte incliné à trente degrés",
            ],
            lines);
    }

    [Theory]
    [InlineData("l'electronique", true)]
    [InlineData("1 250,00 €", false)]
    [InlineData("FR76-3000-4000", false)]
    [InlineData("incline a trente", true)]
    public void Edge_FindsTextInType0Fonts(string query, bool ignoreDiacritics)
    {
        using var document = OpenFixture("edge-invoice.pdf");
        Assert.Single(document.Search(query, new PdfSearchOptions { IgnoreDiacritics = ignoreDiacritics }));
    }

    [Fact]
    public void EdgeTrueType_ExtractsType0TrueTypeFonts()
    {
        using var document = OpenFixture("edge-truetype.pdf");
        Assert.Equal(EdgeTrueTypeLines, document.Pages[0].GetText().Lines.Select(line => line.Text));
    }

    /// <summary>Without ToUnicode, the Unicode cmap of each embedded TrueType font gives the same text, spaces included.</summary>
    [Fact]
    public void EdgeTrueType_WithoutToUnicode_ReadsTheCmapOfTheEmbeddedFonts()
    {
        var text = Encoding.Latin1.GetString(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "edge-truetype.pdf")));
        Assert.Equal(2, text.Split("/ToUnicode").Length - 1);

        // The renamed key keeps every offset of the file.
        using var document = PdfDocument.Open(Encoding.Latin1.GetBytes(text.Replace("/ToUnicode", "/ToUnicodX", StringComparison.Ordinal)));
        var page = document.Pages[0].GetText();
        Assert.Equal(EdgeTrueTypeLines, page.Lines.Select(line => line.Text));
        Assert.Empty(page.Warnings);
    }

    [Fact]
    public void Edge_FindsReferencesWithARegularExpression()
    {
        using var document = OpenFixture("edge-invoice.pdf");
        var hit = Assert.Single(document.Search(@"FR\d{2}(-\d{4}){2}", new PdfSearchOptions { UseRegex = true }));
        Assert.Equal("FR76-3000-4000", hit.Text);
    }
}
