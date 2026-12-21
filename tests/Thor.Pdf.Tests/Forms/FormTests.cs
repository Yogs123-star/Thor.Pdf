// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Text;
using Thor.Pdf.Document;
using Thor.Pdf.Drawing;
using Thor.Pdf.Forms;
using Thor.Pdf.Model;

namespace Thor.Pdf.Tests.Forms;

/// <summary>The fields of latex-form.pdf are read, filled with appearances made for them, and flattened.</summary>
public sealed class FormTests
{
    private static string FixturePath => Path.Combine(AppContext.BaseDirectory, "Fixtures", "latex-form.pdf");

    private static PdfDocument OpenForm() => PdfDocument.Open(FixturePath);

    private static PdfDocument SavedAndOpened(PdfDocument document, PdfSaveOptions? options = null)
    {
        using var output = new MemoryStream();
        document.Save(output, options);
        return PdfDocument.Open(output.ToArray());
    }

    private static PdfFormField Field(PdfDocument document, string name) =>
        document.Form.Find(name) ?? throw new KeyNotFoundException(name);

    private static PdfDictionary Widget(PdfDocument document, string name, int index = 0) =>
        (PdfDictionary)document.Resolve(Field(document, name).Widgets[index]);

    private static string NormalAppearance(PdfDocument document, PdfDictionary widget)
    {
        var normal = document.Resolve(((PdfDictionary)document.Resolve(widget["AP"]))["N"]);
        return Encoding.Latin1.GetString(((PdfStream)normal).GetData());
    }

    [Fact]
    public void Fields_AreListedWithTheirFullNamesKindsAndValues()
    {
        using var document = OpenForm();

        var fields = document.Form.Fields;
        Assert.Equal(
            ["personne.nom", "personne.prenom", "taille", "ville", "notes", "code", "fige", "accord", "pays", "langue"],
            fields.Select(field => field.Name));
        Assert.Equal(
            [PdfFieldKind.Text, PdfFieldKind.Text, PdfFieldKind.RadioButton, PdfFieldKind.Text, PdfFieldKind.Text,
             PdfFieldKind.Text, PdfFieldKind.Text, PdfFieldKind.CheckBox, PdfFieldKind.ComboBox, PdfFieldKind.ListBox],
            fields.Select(field => field.Kind));
        Assert.Equal([null, "Jean", "M", "Lyon", null, null, "Fixe", "Off", "France", null], fields.Select(field => field.Value));
    }

    [Fact]
    public void Fields_GiveTheirOptionsAndFlags()
    {
        using var document = OpenForm();

        Assert.Equal(["S", "M", "L"], Field(document, "taille").Options);
        Assert.Equal(["Yes"], Field(document, "accord").Options);
        Assert.Equal(["France", "Belgique", "Suisse"], Field(document, "pays").Options);
        Assert.Equal(["fr", "en", "de"], Field(document, "langue").Options);
        Assert.Empty(Field(document, "ville").Options);
        Assert.True(Field(document, "fige").IsReadOnly);
        Assert.False(Field(document, "ville").IsReadOnly);
        Assert.True(Field(document, "notes").IsMultiline);
        Assert.Equal(5, Field(document, "code").MaxLength);
        Assert.Null(Field(document, "ville").MaxLength);
        Assert.Equal(3, Field(document, "taille").Widgets.Count);
        Assert.Single(Field(document, "ville").Widgets);
        Assert.Null(document.Form.Find("personne"));
        Assert.Null(document.Form.Find("absent"));
    }

    [Fact]
    public void ADocumentWithoutForm_HasNoFields()
    {
        using var document = PdfDocument.Create();

        Assert.Empty(document.Form.Fields);
    }

    [Fact]
    public void AFilledTextField_GetsItsValueAndAnAppearanceShowingIt()
    {
        using var document = OpenForm();
        Field(document, "personne.nom").SetValue("Dupont-Lefèvre");
        Field(document, "ville").SetValue("Besançon");

        using var reread = SavedAndOpened(document);
        Assert.Equal("Dupont-Lefèvre", Field(reread, "personne.nom").Value);
        var appearance = NormalAppearance(reread, Widget(reread, "personne.nom"));
        Assert.Contains("/Tx BMC\nq\n", appearance, StringComparison.Ordinal);
        Assert.EndsWith("Q\nEMC\n", appearance, StringComparison.Ordinal);
        var text = reread.Pages[0].ExtractText();
        Assert.Contains("Dupont-Lefèvre", text, StringComparison.Ordinal);
        Assert.Contains("Besançon", text, StringComparison.Ordinal);
    }

    [Fact]
    public void TextThatTheFormFontCannotShow_NeedsAFont()
    {
        using var document = OpenForm();
        var field = Field(document, "personne.nom");

        Assert.Throws<ArgumentException>(() => field.SetValue("Ω 中"));
        Assert.Null(field.Value);
        field.SetValue("Ω 中", PdfEmbeddedFont.FromFile(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Fonts", "test-glyf.ttf")));

        using var reread = SavedAndOpened(document);
        Assert.Equal("Ω 中", Field(reread, "personne.nom").Value);
        Assert.Contains("Ω 中", reread.Pages[0].ExtractText(), StringComparison.Ordinal);
    }

    [Fact]
    public void MultilineCombAndChoiceFields_GetAppearances()
    {
        using var document = OpenForm();
        Field(document, "notes").SetValue("Première ligne assez longue pour être coupée en deux dans le champ.\nSeconde.");
        Field(document, "code").SetValue("75001");
        Field(document, "pays").SetValue("Suisse");
        Field(document, "langue").SetValue("en");

        using var reread = SavedAndOpened(document);
        Assert.Equal("Suisse", Field(reread, "pays").Value);
        Assert.Equal("en", Field(reread, "langue").Value);
        Assert.Equal(new PdfArray([new PdfNumber(1)]), Widget(reread, "langue")["I"]);
        var text = reread.Pages[0].ExtractText();
        Assert.Contains("Seconde.", text, StringComparison.Ordinal);
        Assert.Contains("Suisse", text, StringComparison.Ordinal);
        Assert.Contains("Anglais", text, StringComparison.Ordinal);

        // Comb: one text object per character, each centred in its fifth of the field.
        var comb = NormalAppearance(reread, Widget(reread, "code"));
        Assert.Equal(5, comb.Split(" Tj").Length - 1);
    }

    [Fact]
    public void ACheckBox_IsCheckedAndUnchecked()
    {
        using var document = OpenForm();
        var accord = Field(document, "accord");
        accord.SetChecked(true);
        Assert.Equal("Yes", accord.Value);
        Assert.Equal(new PdfName("Yes"), Widget(document, "accord")["AS"]);

        using var reread = SavedAndOpened(document);
        Assert.Equal("Yes", Field(reread, "accord").Value);
        Field(reread, "accord").SetValue("Off");
        Assert.Equal(new PdfName("Off"), Widget(reread, "accord")["AS"]);
        Assert.Equal(new PdfName("Off"), ((PdfDictionary)reread.Resolve(Field(reread, "accord").Widgets[0]))["V"]);
    }

    [Fact]
    public void ARadioGroup_TurnsOnTheButtonOfItsValueOnly()
    {
        using var document = OpenForm();
        Field(document, "taille").SetValue("L");

        using var reread = SavedAndOpened(document);
        Assert.Equal("L", Field(reread, "taille").Value);
        Assert.Equal(
            [new PdfName("Off"), new PdfName("Off"), new PdfName("L")],
            Enumerable.Range(0, 3).Select(i => Widget(reread, "taille", i)["AS"]));
    }

    [Fact]
    public void ValuesAFieldCannotTake_AreRefusedBeforeAnyChange()
    {
        using var document = OpenForm();

        Assert.Throws<ArgumentException>(() => Field(document, "taille").SetValue("XL"));
        Assert.Throws<ArgumentException>(() => Field(document, "accord").SetValue("On"));
        Assert.Throws<ArgumentException>(() => Field(document, "pays").SetValue("Italie"));
        Assert.Throws<ArgumentException>(() => Field(document, "langue").SetValue("Anglais"));
        Assert.Throws<ArgumentException>(() => Field(document, "code").SetValue("123456"));
        Assert.Throws<InvalidOperationException>(() => Field(document, "ville").SetChecked(true));
        Assert.Throws<ArgumentNullException>(() => Field(document, "ville").SetValue(null!));
        Assert.Equal("M", Field(document, "taille").Value);
        Assert.Equal("France", Field(document, "pays").Value);
        Assert.False(Widget(document, "code").ContainsKey("AP"));
    }

    [Fact]
    public void AReadOnlyField_CanStillBeFilledByProgram()
    {
        using var document = OpenForm();
        Field(document, "fige").SetValue("Changé");

        using var reread = SavedAndOpened(document);
        Assert.Equal("Changé", Field(reread, "fige").Value);
    }

    [Fact]
    public void Flattening_DrawsTheFieldsOnTheirPageAndRemovesTheForm()
    {
        using var document = OpenForm();
        Field(document, "personne.nom").SetValue("Durand");
        Field(document, "accord").SetChecked(true);
        document.Form.Flatten();
        Assert.Empty(document.Form.Fields);

        using var reread = SavedAndOpened(document);
        Assert.False(reread.Catalog.ContainsKey("AcroForm"));
        Assert.Empty(reread.Form.Fields);
        var page = (PdfDictionary)reread.Resolve(((PdfArray)reread.Resolve(((PdfDictionary)reread.Resolve(reread.Catalog["Pages"]))["Kids"]))[0]);
        Assert.True(reread.Resolve(page["Annots"]) is not PdfArray annots
            || annots.All(annot => ((PdfDictionary)reread.Resolve(annot))["Subtype"] is not PdfName { Value: "Widget" }));
        var text = reread.Pages[0].ExtractText();
        Assert.Contains("Durand", text, StringComparison.Ordinal);
        Assert.Contains("Jean", text, StringComparison.Ordinal);
        Assert.Contains("Lyon", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Flattening_MapsTheAppearanceBoxOntoTheWidgetAndSkipsHiddenWidgets()
    {
        using var document = OpenForm();
        Field(document, "accord").SetChecked(true);
        var accord = Widget(document, "accord");
        var on = (PdfStream)document.Resolve(((PdfDictionary)document.Resolve(((PdfDictionary)accord["AP"]!)["N"]))["Yes"]);
        on.Dictionary["BBox"] = new PdfArray([new PdfNumber(10), new PdfNumber(10), new PdfNumber(34), new PdfNumber(22)]);
        on.Dictionary["Matrix"] = new PdfArray([new PdfNumber(0), new PdfNumber(1), new PdfNumber(-1), new PdfNumber(0), new PdfNumber(0), new PdfNumber(0)]);
        Widget(document, "code")["F"] = new PdfNumber(2);
        Field(document, "code").SetValue("12345");
        var rect = ((PdfArray)accord["Rect"]!).Select(n => ((PdfNumber)n).Value).ToArray();
        document.Form.Flatten();

        using var reread = SavedAndOpened(document);
        var text = reread.Pages[0].ExtractText();
        Assert.DoesNotContain("12345", text.Replace(" ", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);

        // BBox turned a quarter: x from -22 to -10, y from 10 to 34; scaled onto the 12-point square widget.
        var (sx, sy) = ((rect[2] - rect[0]) / 12, (rect[3] - rect[1]) / 24);
        var content = string.Concat(((PdfArray)reread.Resolve(((PdfDictionary)reread.Resolve(((PdfArray)reread.Resolve(((PdfDictionary)reread.Resolve(reread.Catalog["Pages"]))["Kids"]))[0]))["Contents"]))
            .Select(item => Encoding.ASCII.GetString(((PdfStream)reread.Resolve(item)).GetData())));
        var expected = string.Join(' ', new[] { sx, 0, 0, sy, rect[0] + (22 * sx), rect[1] - (10 * sy) }.Select(Format)) + " cm";
        Assert.Contains(expected, content, StringComparison.Ordinal);
    }

    [Fact]
    public void Flattening_AnAppearanceWithoutTypeOrSubtype_KeepsTheValueOnThePage()
    {
        // Made by Fixtures/src/untyped-appearance.cs: the field "name" holds "Hello", its appearance untyped.
        using var document = PdfDocument.Open(Path.Combine(AppContext.BaseDirectory, "Fixtures", "untyped-appearance.pdf"));
        var appearance = (PdfStream)document.Resolve(((PdfDictionary)Widget(document, "name")["AP"]!)["N"]);
        Assert.False(appearance.Dictionary.ContainsKey("Subtype"));
        Assert.Contains("Hello", document.Pages[0].ExtractText(), StringComparison.Ordinal);

        document.Form.Flatten();

        // Drawn with Do, the appearance becomes a form XObject of the page.
        Assert.Equal(new PdfName("XObject"), appearance.Dictionary["Type"]);
        Assert.Equal(new PdfName("Form"), appearance.Dictionary["Subtype"]);
        using (var reread = SavedAndOpened(document))
        {
            Assert.Contains("Hello", reread.Pages[0].ExtractText(), StringComparison.Ordinal);
        }

        // A page form whose /Subtype was left out is still read.
        appearance.Dictionary.Remove("Type");
        appearance.Dictionary.Remove("Subtype");
        using var untyped = SavedAndOpened(document);
        Assert.Contains("Hello", untyped.Pages[0].ExtractText(), StringComparison.Ordinal);
    }

    private static string Format(double value) =>
        Thor.Pdf.Writing.PdfObjectWriter.FormatNumber(new Thor.Pdf.Objects.PdfNumber(value == 0 ? 0 : value, isInteger: true));

    [Fact]
    public void AHostileDefaultAppearance_FallsBackToDefaults()
    {
        using var document = OpenForm();
        Widget(document, "ville")["DA"] = new PdfString("/Helv NaN Tf 1e999 g /Nowhere 1e400 Tf");

        Field(document, "ville").SetValue("Paris");

        Assert.Equal("Paris", Field(document, "ville").Value);
        Assert.Contains("/Tx BMC", NormalAppearance(document, Widget(document, "ville")), StringComparison.Ordinal);
    }

    [Fact]
    public void AFilledForm_IsSavedIncrementally()
    {
        using var document = PdfDocument.Open(FixturePath);
        Field(document, "personne.nom").SetValue("Martin");

        using var reread = SavedAndOpened(document, new PdfSaveOptions { Incremental = true });
        Assert.Equal("Martin", Field(reread, "personne.nom").Value);
        Assert.Equal("Jean", Field(reread, "personne.prenom").Value);
    }
}
