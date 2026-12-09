// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Text;
using Thor.Pdf.Document;
using Thor.Pdf.Model;
using Thor.Pdf.Tests.TestSupport;

namespace Thor.Pdf.Tests.Writing;

/// <summary>Objects read through <see cref="PdfDocument.GetObject"/> are edited in place and saved.</summary>
public sealed class EditAndSaveTests
{
    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name);

    private static byte[] Save(PdfDocument document)
    {
        using var output = new MemoryStream();
        document.Save(output);
        return output.ToArray();
    }

    private static PdfStream FirstPageContent(PdfDocument document)
    {
        var pages = (PdfDictionary)document.Resolve(document.Catalog["Pages"]);
        var page = (PdfDictionary)document.Resolve(((PdfArray)document.Resolve(pages["Kids"]))[0]);
        return (PdfStream)document.Resolve(page["Contents"]);
    }

    [Fact]
    public void TheCatalog_IsTheSameEditableObjectEachTime()
    {
        using var document = TestDocuments.Open(TestDocuments.TextAt(72, 700, "x"));
        Assert.Equal(new PdfName("Catalog"), document.Catalog["Type"]);
        Assert.Same(document.Catalog, document.Catalog);
        var pages = Assert.IsType<PdfReference>(document.Catalog["Pages"]);
        Assert.Same(document.GetObject(pages), document.GetObject(pages));
    }

    [Fact]
    public void AMissingObject_IsNull() =>
        Assert.Same(PdfNull.Instance, TestDocuments.Open("").GetObject(new PdfReference(999, 0)));

    [Fact]
    public void AnEditedEntry_IsSaved()
    {
        using var document = TestDocuments.Open(TestDocuments.TextAt(72, 700, "x"));
        document.Catalog["PageLayout"] = new PdfName("TwoColumnLeft");
        using var reread = PdfDocument.Open(Save(document));
        Assert.Equal(new PdfName("TwoColumnLeft"), reread.Catalog["PageLayout"]);
        Assert.Equal("x", reread.ExtractText());
    }

    [Fact]
    public void AnAddedObject_IsSavedWhereItIsReferenced()
    {
        using var document = TestDocuments.Open("");
        var added = document.AddObject(new PdfDictionary { ["Title"] = new PdfString("Ajouté"), ["Kids"] = new PdfArray { new PdfNumber(1.5) } });
        Assert.True(added.Number > 5);
        document.Catalog["Extra"] = added;

        using var reread = PdfDocument.Open(Save(document));
        var extra = Assert.IsType<PdfDictionary>(reread.Resolve(reread.Catalog["Extra"]));
        Assert.Equal("Ajouté", Assert.IsType<PdfString>(extra["Title"]).Text);
        Assert.Equal(new PdfNumber(1.5), Assert.IsType<PdfArray>(extra["Kids"])[0]);
    }

    [Fact]
    public void AnAddedObjectNobodyReferences_IsLeftOut()
    {
        using var document = TestDocuments.Open("");
        document.AddObject(new PdfString("orphelin"));
        Assert.DoesNotContain("orphelin", Encoding.Latin1.GetString(Save(document)), StringComparison.Ordinal);
    }

    [Fact]
    public void ReplacingAWholeObject_IsSaved()
    {
        using var document = TestDocuments.Open(TestDocuments.TextAt(72, 700, "ancien"));
        var pages = (PdfDictionary)document.Resolve(document.Catalog["Pages"]);
        var page = (PdfDictionary)document.Resolve(((PdfArray)document.Resolve(pages["Kids"]))[0]);
        var content = Assert.IsType<PdfReference>(page["Contents"]);
        var replacement = new PdfStream();
        replacement.SetData(Encoding.Latin1.GetBytes(TestDocuments.TextAt(72, 700, "remplacé")));
        document.SetObject(content, replacement);
        Assert.Same(replacement, document.GetObject(content));

        using var reread = PdfDocument.Open(Save(document));
        Assert.Equal("remplacé", reread.ExtractText());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ANewPageContent_IsSavedCompressedOrNot(bool compressed)
    {
        using var document = PdfDocument.Open(TestDocuments.Create([TestDocuments.TextAt(72, 700, "avant")], compress: true));
        var content = FirstPageContent(document);
        Assert.Contains("(avant)", Encoding.Latin1.GetString(content.GetData()), StringComparison.Ordinal);
        content.SetData(Encoding.Latin1.GetBytes(TestDocuments.TextAt(72, 700, "après")), compressed);

        var saved = Save(document);
        Assert.Equal(!compressed, Encoding.Latin1.GetString(saved).Contains("(apr", StringComparison.Ordinal));
        using var reread = PdfDocument.Open(saved);
        Assert.Equal("après", reread.ExtractText());
    }

    [Fact]
    public void AnObjectThatContainsItself_IsRefusedBeforeAnythingIsWritten()
    {
        using var document = TestDocuments.Open("");
        var array = new PdfArray();
        array.Add(array);
        document.Catalog["Loop"] = array;
        using var output = new MemoryStream();
        Assert.Throws<InvalidOperationException>(() => document.Save(output));
        Assert.Equal(0, output.Length);
    }

    [Fact]
    public void TheIdKeepsItsFirstPartAndGetsANewSecondOne()
    {
        var builder = new TestPdfBuilder();
        var data = Encoding.Latin1.GetString(TestDocuments.SinglePage(builder, "<< >>", ""));
        var withId = data.Replace("/Root", "/ID [<0102> <0304>] /Root", StringComparison.Ordinal);
        using var document = PdfDocument.Open(Encoding.Latin1.GetBytes(withId));
        var saved = Encoding.Latin1.GetString(Save(document));
        Assert.Contains("/ID [<0102> <", saved, StringComparison.Ordinal);
        Assert.DoesNotContain("<0304>", saved, StringComparison.Ordinal);

        document.Catalog["Changed"] = PdfBoolean.True;
        var changed = Encoding.Latin1.GetString(Save(document));
        Assert.NotEqual(SecondId(saved), SecondId(changed));
    }

    [Fact]
    public void ADocumentWithoutId_GetsOne()
    {
        using var document = TestDocuments.Open("");
        var saved = Encoding.Latin1.GetString(Save(document));
        var id = SecondId(saved);
        Assert.Equal(34, id.Length);
        Assert.Contains($"/ID [{id} {id}]", saved, StringComparison.Ordinal);
    }

    [Fact]
    public void EditsOfAReadOnlyCopy_DoNotReachTheDocument()
    {
        using var document = TestDocuments.Open("");
        var pages = document.Catalog["Pages"];
        var copy = new PdfDictionary { ["Pages"] = pages };
        copy["Pages"] = null;
        Assert.NotNull(document.Catalog["Pages"]);
    }

    [Fact]
    public void ReplacingAnObjectThatDoesNotExist_IsRefused()
    {
        using var document = TestDocuments.Open("");
        Assert.Throws<ArgumentOutOfRangeException>(() => document.SetObject(new PdfReference(99, 0), PdfNull.Instance));
        var added = document.AddObject(PdfNull.Instance);
        document.SetObject(added, PdfBoolean.True);
        Assert.Same(PdfBoolean.True, document.GetObject(added));
    }

    [Fact]
    public void ACatalogThatIsNoLongerADictionary_IsRefusedAtSave()
    {
        using var document = TestDocuments.Open("");
        var root = (PdfReference)document.Catalog["Pages"]!;
        var catalogNumber = document.AddObject(PdfNull.Instance).Number - 1; // TestDocuments puts the catalog last.
        document.SetObject(new PdfReference(catalogNumber, 0), new PdfArray { root });
        using var output = new MemoryStream();
        Assert.Throws<InvalidOperationException>(() => document.Save(output));
        Assert.Equal(0, output.Length);
    }

    [Fact]
    public void AnObjectSharedAtEveryLevel_IsRefusedBeforeItExplodes()
    {
        using var document = TestDocuments.Open("");
        var shared = new PdfArray { new PdfNumber(1) };
        for (var i = 0; i < 30; i++)
        {
            shared = new PdfArray { shared, shared };
        }

        document.Catalog["Big"] = shared;
        using var output = new MemoryStream();
        Assert.Throws<InvalidOperationException>(() => document.Save(output));
        Assert.Equal(0, output.Length);
    }

    [Fact]
    public void AnUnsavableObjectNobodyReferences_DoesNotStopTheSave()
    {
        using var document = TestDocuments.Open("");
        var loop = new PdfArray();
        loop.Add(loop);
        document.AddObject(loop);
        using var reread = PdfDocument.Open(Save(document));
        Assert.Single(reread.Pages);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AddedObjects_TakeNoNumberOfTheFile(bool packed)
    {
        var data = TestDocuments.Create([TestDocuments.TextAt(72, 700, "a"), TestDocuments.TextAt(72, 700, "b")],
            style: packed ? XrefStyle.StreamWithObjectStreams : XrefStyle.Classic);
        using var document = PdfDocument.Open(data);
        var added = document.AddObject(new PdfString("nouveau"));
        for (var number = 1; number < added.Number; number++)
        {
            Assert.IsNotType<PdfString>(document.GetObject(new PdfReference(number, 0)));
        }

        document.Catalog["New"] = added;
        using var reread = PdfDocument.Open(Save(document));
        Assert.Equal("a\fb", reread.ExtractText());
        Assert.Equal("nouveau", Assert.IsType<PdfString>(reread.Resolve(reread.Catalog["New"])).Text);
    }

    [Fact]
    public void ARepairedFile_CanBeEditedAndSaved()
    {
        var data = TestDocuments.Create([TestDocuments.TextAt(72, 700, "réparé")]);
        var text = Encoding.Latin1.GetString(data);
        var broken = Encoding.Latin1.GetBytes(text[..text.LastIndexOf("xref", StringComparison.Ordinal)] + "%%EOF\n");
        using var document = PdfDocument.Open(broken);
        Assert.True(document.WasRepaired);
        document.Catalog["Lang"] = new PdfString("fr");
        using var reread = PdfDocument.Open(Save(document));
        Assert.False(reread.WasRepaired);
        Assert.Equal("réparé", reread.ExtractText());
        Assert.Equal("fr", Assert.IsType<PdfString>(reread.Catalog["Lang"]).Text);
    }

    [Fact]
    public void ParallelReadsOfObjects_GiveOneCopyEach()
    {
        using var document = PdfDocument.Open(TestDocuments.Create(Enumerable.Range(0, 50).Select(i => TestDocuments.TextAt(72, 700, $"p{i}")).ToArray()));
        var copies = new PdfObject[64];
        Parallel.For(0, copies.Length, i => copies[i] = document.GetObject(new PdfReference(1 + (i % 4), 0)));
        for (var i = 4; i < copies.Length; i++)
        {
            Assert.Same(copies[i % 4], copies[i]);
        }
    }

    private static string SecondId(string saved)
    {
        var start = saved.LastIndexOf("/ID [", StringComparison.Ordinal) + 5;
        var second = saved.IndexOf(' ', start) + 1;
        return saved[second..(saved.IndexOf(']', second))];
    }
}
