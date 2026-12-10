// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Thor.Pdf.Document;
using Thor.Pdf.Drawing;
using Thor.Pdf.Forms;
using Thor.Pdf.Geometry;
using Thor.Pdf.Model;

namespace Thor.Pdf.Tests.Forms;

/// <summary>Fields added to pages, with appearances made for them, read back, filled and flattened.</summary>
public sealed class FormCreationTests
{
    private static readonly PdfRectangle Box = new(72, 700, 272, 720);

    private static PdfDocument NewDocument(int pages = 1)
    {
        var document = PdfDocument.Create();
        for (var i = 0; i < pages; i++)
        {
            document.AddBlankPage(595, 842);
        }

        return document;
    }

    private static PdfDocument SavedAndOpened(PdfDocument document)
    {
        using var output = new MemoryStream();
        document.Save(output);
        return PdfDocument.Open(output.ToArray());
    }

    private static PdfFormField Field(PdfDocument document, string name) =>
        document.Form.Find(name) ?? throw new KeyNotFoundException(name);

    private static PdfArray Annots(PdfDocument document, int page) =>
        (PdfArray)document.Resolve(((PdfDictionary)document.GetObject(new PdfReference(document.PageObjectNumbers()[page], 0)))["Annots"]);

    [Fact]
    public void AllKindsOfField_AreAddedAndReadBack()
    {
        using var document = NewDocument();
        var form = document.Form;
        form.AddTextField(0, "nom", Box, "Dupont");
        form.AddTextField(0, "notes", new PdfRectangle(72, 600, 272, 680), multiline: true, maxLength: 200);
        form.AddCheckBox(0, "accord", new PdfRectangle(72, 560, 86, 574), isChecked: true);
        form.AddRadioGroup(0, "taille", [("S", new PdfRectangle(72, 520, 86, 534)), ("M", new PdfRectangle(100, 520, 114, 534))], "M");
        form.AddComboBox(0, "pays", new PdfRectangle(72, 480, 272, 500), ["France", "Belgique"], "Belgique");
        form.AddListBox(0, "langue", new PdfRectangle(72, 400, 272, 460), ["fr", "en", "de"]);

        using var reread = SavedAndOpened(document);

        var fields = reread.Form.Fields;
        Assert.Equal(["nom", "notes", "accord", "taille", "pays", "langue"], fields.Select(field => field.Name));
        Assert.Equal(
            [PdfFieldKind.Text, PdfFieldKind.Text, PdfFieldKind.CheckBox, PdfFieldKind.RadioButton, PdfFieldKind.ComboBox, PdfFieldKind.ListBox],
            fields.Select(field => field.Kind));
        Assert.Equal(["Dupont", null, "Yes", "M", "Belgique", null], fields.Select(field => field.Value));
        Assert.True(Field(reread, "notes").IsMultiline);
        Assert.Equal(200, Field(reread, "notes").MaxLength);
        Assert.Equal(["S", "M"], Field(reread, "taille").Options);
        Assert.Equal(["fr", "en", "de"], Field(reread, "langue").Options);
        Assert.Equal(7, Annots(reread, 0).Count);
        Assert.All(fields.SelectMany(field => field.Widgets), widget =>
            Assert.IsType<PdfDictionary>(reread.Resolve(((PdfDictionary)reread.Resolve(widget))["AP"])));
    }

    [Fact]
    public void PushButtons_ShowTheirCaption_AndCarryTheirAction()
    {
        using var document = NewDocument();
        document.Form.AddPushButton(0, "aide", Box, "Aide en ligne", "https://example.org/aide");
        document.Form.AddResetButton(0, "effacer", new PdfRectangle(300, 700, 380, 720), "Effacer");
        document.Form.AddPushButton(0, "rien", new PdfRectangle(400, 700, 420, 720), "Un texte bien trop long pour la case");
        Assert.Throws<ArgumentException>(() => document.Form.AddPushButton(0, "zh", Box, "中"));
        Assert.Throws<ArgumentException>(() => document.Form.AddPushButton(0, "aide", Box, "x"));

        using var reread = SavedAndOpened(document);
        Assert.All(reread.Form.Fields, field => Assert.Equal(PdfFieldKind.PushButton, field.Kind));
        Assert.Null(Field(reread, "aide").Value);
        var aide = (PdfDictionary)reread.Resolve(Field(reread, "aide").Widgets[0]);
        var uri = Assert.IsType<PdfDictionary>(reread.Resolve(aide["A"]));
        Assert.Equal("https://example.org/aide", System.Text.Encoding.ASCII.GetString(Assert.IsType<PdfString>(uri["URI"]).Bytes.ToArray()));
        var reset = Assert.IsType<PdfDictionary>(reread.Resolve(((PdfDictionary)reread.Resolve(Field(reread, "effacer").Widgets[0]))["A"]));
        Assert.Equal("ResetForm", Assert.IsType<PdfName>(reset["S"]).Value);
        Assert.Null(((PdfDictionary)reread.Resolve(Field(reread, "rien").Widgets[0]))["A"]);

        reread.Form.Flatten();
        using var flat = SavedAndOpened(reread);
        var text = flat.Pages[0].ExtractText();
        Assert.Contains("Aide en ligne", text, StringComparison.Ordinal);
        Assert.Contains("Effacer", text, StringComparison.Ordinal);
    }

    [Fact]
    public void APdfADocument_RefusesPushButtons_WhoseCaptionIsInHelvetica()
    {
        using var document = PdfDocument.Create(PdfConformance.PdfA2b);
        document.AddBlankPage(595, 842);
        Assert.Throws<ArgumentException>(() => document.Form.AddPushButton(0, "aide", Box, "Aide"));
        Assert.Empty(document.Form.Fields);
    }

    [Fact]
    public void AddedFields_ShowTheirValuesAndCanBeFilledAndFlattened()
    {
        using var document = NewDocument(2);
        document.Form.AddTextField(1, "ville", Box, "Lyon");
        document.Form.AddCheckBox(1, "accord", new PdfRectangle(72, 560, 86, 574));

        using var reread = SavedAndOpened(document);
        Assert.Contains("Lyon", reread.Pages[1].ExtractText(), StringComparison.Ordinal);
        Field(reread, "ville").SetValue("Marseille");
        Field(reread, "accord").SetChecked(true);
        reread.Form.Flatten();

        using var flat = SavedAndOpened(reread);
        Assert.Empty(flat.Form.Fields);
        Assert.Contains("Marseille", flat.Pages[1].ExtractText(), StringComparison.Ordinal);
    }

    [Fact]
    public void FlattenedButtons_ExtractAsTheirMarksOnlyWhenOn()
    {
        using var document = NewDocument();
        document.Form.AddCheckBox(0, "oui", new PdfRectangle(72, 560, 86, 574), isChecked: true);
        document.Form.AddCheckBox(0, "non", new PdfRectangle(72, 530, 86, 544));
        document.Form.AddRadioGroup(0, "taille", [("S", new PdfRectangle(72, 500, 86, 514)), ("M", new PdfRectangle(100, 500, 114, 514))], "M");
        document.Form.Flatten();

        using var flat = SavedAndOpened(document);
        var text = flat.Pages[0].ExtractText();
        Assert.Equal(1, text.Count(c => c == '✔'));
        Assert.Equal(1, text.Count(c => c == '●'));
    }

    [Fact]
    public void AFieldIsAddedToAFormAlreadyThere()
    {
        using var document = PdfDocument.Open(Path.Combine(AppContext.BaseDirectory, "Fixtures", "latex-form.pdf"));
        var before = document.Form.Fields.Count;

        document.Form.AddTextField(0, "ajout", new PdfRectangle(300, 50, 500, 70), "neuf");

        using var reread = SavedAndOpened(document);
        Assert.Equal(before + 1, reread.Form.Fields.Count);
        Assert.Equal("neuf", Field(reread, "ajout").Value);
        Assert.Equal("Jean", Field(reread, "personne.prenom").Value);
    }

    [Fact]
    public void ABadField_ChangesNothing()
    {
        using var document = NewDocument();
        document.Form.AddTextField(0, "nom", Box);

        Assert.Throws<ArgumentException>(() => document.Form.AddTextField(0, "nom", Box));
        Assert.Throws<ArgumentException>(() => document.Form.AddTextField(0, "nom.b", Box));
        Assert.Throws<ArgumentException>(() => document.Form.AddTextField(0, "a..b", Box));
        Assert.Throws<ArgumentException>(() => document.Form.AddTextField(0, ".b", Box));
        Assert.Throws<ArgumentException>(() => document.Form.AddTextField(0, "", Box));
        Assert.Throws<ArgumentOutOfRangeException>(() => document.Form.AddTextField(1, "x", Box));
        Assert.Throws<ArgumentException>(() => document.Form.AddTextField(0, "x", new PdfRectangle(10, 10, 10, 20)));
        Assert.Throws<ArgumentException>(() => document.Form.AddTextField(0, "x", Box, "trop long", maxLength: 3));
        Assert.Throws<ArgumentException>(() => document.Form.AddTextField(0, "x", Box, "Ω 中"));
        Assert.Throws<ArgumentException>(() => document.Form.AddComboBox(0, "x", Box, ["a"], "b"));
        Assert.Throws<ArgumentException>(() => document.Form.AddComboBox(0, "x", Box, []));
        Assert.Throws<ArgumentException>(() => document.Form.AddRadioGroup(0, "x", [("A", Box), ("A", Box)]));
        Assert.Throws<ArgumentException>(() => document.Form.AddRadioGroup(0, "x", [("Off", Box)]));
        Assert.Throws<ArgumentException>(() => document.Form.AddRadioGroup(0, "x", [("A", Box)], "B"));

        Assert.Equal(["nom"], document.Form.Fields.Select(field => field.Name));
        Assert.Single(Annots(document, 0));
    }

    [Fact]
    public void AFailedFirstField_LeavesNoForm_AndAGroupNameIsTaken()
    {
        using var empty = NewDocument();
        Assert.Throws<ArgumentException>(() => empty.Form.AddListBox(0, "x", Box, ["Ω", "中"]));
        Assert.Throws<ArgumentException>(() => empty.Form.AddRadioGroup(0, "x", [("Ω", Box)]));
        Assert.Throws<ArgumentException>(() => empty.Form.AddListBox(0, "x", Box, ["a", "a"]));
        Assert.False(empty.Catalog.ContainsKey("AcroForm"));
        Assert.False(((PdfDictionary)empty.GetObject(new PdfReference(empty.PageObjectNumbers()[0], 0))).ContainsKey("Annots"));

        using var document = PdfDocument.Open(Path.Combine(AppContext.BaseDirectory, "Fixtures", "latex-form.pdf"));
        Assert.Throws<ArgumentException>(() => document.Form.AddTextField(0, "personne", Box));
    }

    [Fact]
    public void AReversedRectangle_IsTurnedRightWayRound()
    {
        using var document = NewDocument();
        var field = document.Form.AddTextField(0, "nom", new PdfRectangle(272, 720, 72, 700));

        var rect = (PdfArray)((PdfDictionary)document.Resolve(field.Widgets[0]))["Rect"]!;
        Assert.Equal([72.0, 700, 272, 720], rect.Select(n => ((PdfNumber)n).Value));
    }

    [Fact]
    public void AListBoxOfOtherScripts_IsDrawnWithTheFontGiven()
    {
        using var document = NewDocument();
        var font = PdfEmbeddedFont.FromFile(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Fonts", "test-glyf.ttf"));
        document.Form.AddListBox(0, "x", Box, ["Ω", "中"], font: font);

        using var reread = SavedAndOpened(document);
        Assert.Contains("Ω", reread.Pages[0].ExtractText(), StringComparison.Ordinal);
    }

    [Fact]
    public void AnEditableComboBox_TakesAnyValue_AndAFontShowsOtherScripts()
    {
        using var document = NewDocument();
        document.Form.AddComboBox(0, "ville", Box, ["Paris"], "Nice", editable: true);
        var font = PdfEmbeddedFont.FromFile(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Fonts", "test-glyf.ttf"));
        document.Form.AddTextField(0, "nom", new PdfRectangle(72, 600, 272, 620)).SetValue("Ω 中", font);

        using var reread = SavedAndOpened(document);
        Assert.Equal("Nice", Field(reread, "ville").Value);
        Assert.Contains("Ω 中", reread.Pages[0].ExtractText(), StringComparison.Ordinal);
    }

    [Fact]
    public void DottedNames_MakeParentFields_SharedByTheirKids()
    {
        using var document = NewDocument();
        document.Form.AddTextField(0, "client.nom", Box, "Durand");
        document.Form.AddTextField(0, "client.adresse.ville", new PdfRectangle(72, 650, 272, 670), "Lyon");
        document.Form.AddCheckBox(0, "client.pro", new PdfRectangle(72, 600, 86, 614), isChecked: true);
        Assert.Throws<ArgumentException>(() => document.Form.AddTextField(0, "client", Box));
        Assert.Throws<ArgumentException>(() => document.Form.AddTextField(0, "client.nom", Box));

        using var reread = SavedAndOpened(document);
        Assert.Equal(["client.nom", "client.adresse.ville", "client.pro"], reread.Form.Fields.Select(f => f.Name));
        Assert.Equal("Durand", Field(reread, "client.nom").Value);
        Assert.Equal("Lyon", Field(reread, "client.adresse.ville").Value);
        var fields = (PdfArray)reread.Resolve(((PdfDictionary)reread.Resolve(reread.Catalog["AcroForm"]))["Fields"]);
        var client = (PdfDictionary)reread.Resolve(Assert.Single(fields));
        Assert.Equal("client", ((PdfString)client["T"]!).Text);
        Assert.Equal(3, ((PdfArray)reread.Resolve(client["Kids"])).Count);
    }

    [Fact]
    public void AMultiSelectListBox_HoldsSeveralValues()
    {
        using var document = NewDocument();
        var list = document.Form.AddListBox(0, "langues", new PdfRectangle(72, 600, 272, 680), ["Français", "Anglais", "Allemand"], ["Allemand", "Français"]);
        Assert.True(list.IsMultiSelect);
        Assert.Throws<ArgumentException>(() => list.SetValues(["Italien"]));
        var single = document.Form.AddListBox(0, "pays", new PdfRectangle(300, 600, 500, 680), ["France", "Belgique"], "France");
        Assert.False(single.IsMultiSelect);
        Assert.Throws<ArgumentException>(() => single.SetValues(["France", "Belgique"]));

        using var reread = SavedAndOpened(document);
        var field = Field(reread, "langues");
        Assert.Equal(["Allemand", "Français"], field.Values);
        Assert.Equal("Allemand", field.Value);
        var indices = (PdfArray)reread.Resolve(field.Dictionary["I"]);
        Assert.Equal([0.0, 2.0], indices.Select(i => ((PdfNumber)i).Value));
        Assert.Equal(["France"], Field(reread, "pays").Values);

        field.SetValues(["Anglais"]);
        Assert.Equal(["Anglais"], field.Values);
        field.SetValues([]);
        Assert.Empty(field.Values);
    }
}
