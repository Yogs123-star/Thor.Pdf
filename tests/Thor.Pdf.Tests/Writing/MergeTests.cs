// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Thor.Pdf.Document;
using Thor.Pdf.Drawing;
using Thor.Pdf.Geometry;
using Thor.Pdf.Model;

namespace Thor.Pdf.Tests.Writing;

/// <summary>Pages copied from other documents bring their form fields and bookmarks along.</summary>
public sealed class MergeTests
{
    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name);

    private static PdfDocument Reread(PdfDocument document)
    {
        using var output = new MemoryStream();
        document.Save(output);
        return PdfDocument.Open(output.ToArray());
    }

    /// <summary>A document of <paramref name="pages"/> pages, each with a bookmark "Chapitre n" to it, the second one nested under the first.</summary>
    private static byte[] WithOutline(int pages, string prefix)
    {
        using var document = PdfDocument.Create();
        var items = new List<PdfReference>();
        for (int i = 0; i < pages; i++)
        {
            document.AddBlankPage(595, 842);
            using var canvas = document.DrawOnPage(i);
            canvas.DrawText($"{prefix} page {i + 1}", PdfStandardFont.Helvetica, 12, 72, 760);
        }

        using (var saved = Reread(document))
        {
            var root = new PdfDictionary { ["Type"] = new PdfName("Outlines") };
            var rootRef = saved.AddObject(root);
            var pageRefs = Enumerable.Range(0, pages).Select(i => PageReference(saved, i)).ToList();
            var first = new PdfDictionary { ["Title"] = new PdfString($"{prefix} 1"), ["Parent"] = rootRef, ["Dest"] = new PdfArray([pageRefs[0], new PdfName("Fit")]) };
            var firstRef = saved.AddObject(first);
            root["First"] = firstRef;
            root["Last"] = firstRef;
            if (pages > 1)
            {
                // Named destination for the nested item, as LaTeX's hyperref writes them.
                var nested = new PdfDictionary { ["Title"] = new PdfString($"{prefix} 2"), ["Parent"] = firstRef, ["Dest"] = new PdfString("chap2") };
                var nestedRef = saved.AddObject(nested);
                first["First"] = nestedRef;
                first["Last"] = nestedRef;
                first["Count"] = new PdfNumber(1);
                saved.Catalog["Names"] = new PdfDictionary
                {
                    ["Dests"] = new PdfDictionary { ["Names"] = new PdfArray([new PdfString("chap2"), new PdfArray([pageRefs[1], new PdfName("XYZ"), PdfNull.Instance, new PdfNumber(700), PdfNull.Instance])]) },
                };
            }

            root["Count"] = new PdfNumber(pages > 1 ? 2 : 1);
            saved.Catalog["Outlines"] = rootRef;
            using var output = new MemoryStream();
            saved.Save(output);
            return output.ToArray();
        }
    }

    private static PdfReference PageReference(PdfDocument document, int index) =>
        Assert.IsType<PdfReference>(Assert.IsType<PdfArray>(document.Resolve(Assert.IsType<PdfDictionary>(document.Resolve(document.Catalog["Pages"]))["Kids"]))[index]);

    /// <summary>The bookmarks as (depth, title, page index or -1).</summary>
    private static List<(int Depth, string Title, int Page)> Outline(PdfDocument document)
    {
        var pages = Enumerable.Range(0, document.Pages.Count).Select(i => PageReference(document, i).Number).ToList();
        var result = new List<(int, string, int)>();
        void Walk(PdfObject? first, int depth)
        {
            var item = document.Resolve(first) as PdfDictionary;
            while (item is not null)
            {
                var dest = document.Resolve(item["Dest"]) as PdfArray;
                var page = dest is { Count: > 0 } && dest[0] is PdfReference r ? pages.IndexOf(r.Number) : -1;
                result.Add((depth, ((PdfString)document.Resolve(item["Title"])).Text, page));
                Walk(item["First"], depth + 1);
                item = document.Resolve(item["Next"]) as PdfDictionary;
            }
        }

        if (document.Resolve(document.Catalog["Outlines"]) is PdfDictionary root)
        {
            Walk(root["First"], 0);
        }

        return result;
    }

    [Fact]
    public void Merging_KeepsTheBookmarksOfEachDocument_PointingAtTheCopiedPages()
    {
        using var a = PdfDocument.Open(WithOutline(2, "A"));
        using var b = PdfDocument.Open(WithOutline(2, "B"));
        using var merged = PdfDocument.Create();
        foreach (var page in a.Pages.Concat(b.Pages))
        {
            merged.AddPage(page);
        }

        using var reread = Reread(merged);
        Assert.Equal([(0, "A 1", 0), (1, "A 2", 1), (0, "B 1", 2), (1, "B 2", 3)], Outline(reread));
        var root = Assert.IsType<PdfDictionary>(reread.Resolve(reread.Catalog["Outlines"]));
        Assert.Equal(4, Assert.IsType<PdfNumber>(root["Count"]).Value);
    }

    [Fact]
    public void Merging_DropsTheBookmarksOfPagesNotCopied_AndKeepsTheDocumentsOwn()
    {
        using var own = PdfDocument.Open(WithOutline(1, "Own"));
        using var other = PdfDocument.Open(WithOutline(2, "B"));
        own.AddPage(other.Pages[0]);

        using var reread = Reread(own);
        Assert.Equal([(0, "Own 1", 0), (0, "B 1", 1)], Outline(reread));
    }

    [Fact]
    public void SavingTwice_DoesNotRepeatTheBookmarks()
    {
        using var other = PdfDocument.Open(WithOutline(2, "B"));
        using var merged = PdfDocument.Create();
        merged.AddPage(other.Pages[0]);
        using (Reread(merged))
        {
        }

        merged.AddPage(other.Pages[1]);
        using var reread = Reread(merged);
        Assert.Equal([(0, "B 1", 0), (1, "B 2", 1)], Outline(reread));
    }

    [Fact]
    public void Merging_KeepsTheFormFields_WithTheirValues()
    {
        using var report = PdfDocument.Open(Fixture("latex-fr.pdf"));
        using var form = PdfDocument.Open(Fixture("latex-form.pdf"));
        using var merged = PdfDocument.Create();
        foreach (var page in report.Pages.Concat(form.Pages))
        {
            merged.AddPage(page);
        }

        using var reread = Reread(merged);
        var fields = reread.Form.Fields.ToDictionary(f => f.Name, f => f.Value);
        Assert.Equal(form.Form.Fields.Count, fields.Count);
        Assert.Equal("Jean", fields["personne.prenom"]);
        Assert.Equal("Lyon", fields["ville"]);
        reread.Form.Find("personne.nom")!.SetValue("Durand");
        using var filled = Reread(reread);
        Assert.Equal("Durand", filled.Form.Find("personne.nom")!.Value);
    }

    [Fact]
    public void MergingTheSameFormTwice_RenamesTheSecondCopysFields()
    {
        using var first = PdfDocument.Open(Fixture("latex-form.pdf"));
        using var second = PdfDocument.Open(Fixture("latex-form.pdf"));
        using var merged = PdfDocument.Create();
        merged.AddPage(first.Pages[0]);
        merged.AddPage(second.Pages[0]);

        using var reread = Reread(merged);
        var names = reread.Form.Fields.Select(f => f.Name).ToList();
        Assert.Equal(names.Count, names.Distinct().Count());
        Assert.Contains("ville", names);
        Assert.Contains("ville_2", names);
        Assert.Contains("personne_2.prenom", names);
        Assert.Equal(2 * first.Form.Fields.Count, names.Count);
    }

    [Fact]
    public void AFormAdded_ToADocumentWithFields_JoinsThem()
    {
        using var document = PdfDocument.Create();
        document.AddBlankPage(595, 842);
        document.Form.AddTextField(0, "client", new PdfRectangle(72, 700, 300, 720), "Dupont");
        using var form = PdfDocument.Open(Fixture("latex-form.pdf"));
        document.AddPage(form.Pages[0]);

        using var reread = Reread(document);
        Assert.Equal("Dupont", reread.Form.Find("client")!.Value);
        Assert.Equal("Lyon", reread.Form.Find("ville")!.Value);
    }
}
