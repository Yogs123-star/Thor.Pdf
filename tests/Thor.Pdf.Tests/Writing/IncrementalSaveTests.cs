// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Text;
using Thor.Pdf.Document;
using Thor.Pdf.Model;
using Thor.Pdf.Tests.TestSupport;

namespace Thor.Pdf.Tests.Writing;

/// <summary>An incremental update keeps the original bytes and appends only what changed (ISO 32000-1, 7.5.6).</summary>
public sealed class IncrementalSaveTests
{
    private static readonly PdfSaveOptions Incremental = new() { Incremental = true };

    private static readonly string[] RealFiles =
        ["latex-fr.pdf", "latex-annotations.pdf", "latex-bitmap.pdf", "latex-columns.pdf", "edge-invoice.pdf", "edge-truetype.pdf"];

    public static TheoryData<string> Fixtures => [.. RealFiles];

    public static TheoryData<string, string?> EncryptedFiles => new()
    {
        { "rc4-40", null },
        { "rc4-40-restricted", null },
        { "rc4-128", null },
        { "rc4-128-user", "user" },
        { "rc4-128-v4", null },
        { "aes-128", null },
        { "aes-128-clear-metadata", null },
        { "aes-256-r5", null },
        { "aes-256-r6", null },
        { "aes-256-r6-restricted", null },
        { "aes-256-r6-user", "user" },
    };

    private static string FixturePath(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name);

    private static string EncryptedPath(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "Encrypted", name + ".pdf");

    private static byte[] Save(PdfDocument document, PdfSaveOptions options)
    {
        using var output = new MemoryStream();
        document.Save(output, options);
        return output.ToArray();
    }

    /// <summary>What the update appended after the original bytes, which it must start with.</summary>
    private static string Appended(byte[] original, byte[] saved)
    {
        Assert.True(saved.AsSpan().StartsWith(original), "The original bytes were changed.");
        return Encoding.Latin1.GetString(saved, original.Length, saved.Length - original.Length);
    }

    private static int ObjectCount(string text) => text.Split(" obj\n").Length - 1;

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void AnUnchangedDocument_IsSavedByteForByte(string name)
    {
        var original = File.ReadAllBytes(FixturePath(name));
        using var document = PdfDocument.Open(original);
        _ = document.Catalog["Pages"];
        _ = document.Info.Title;
        _ = document.Pages[0].ExtractText();
        Assert.Equal(original, Save(document, Incremental));
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void AnEdit_AppendsOnlyTheChangedObjects_InASectionOfTheFilesKind(string name)
    {
        var original = File.ReadAllBytes(FixturePath(name));
        using var document = PdfDocument.Open(original);
        var usesStream = Encoding.Latin1.GetString(original[^3000..]).Contains("/XRef", StringComparison.Ordinal);
        document.Catalog["Note"] = new PdfString("incremental");
        _ = document.GetObject(document.Catalog["Pages"] as PdfReference ?? throw new InvalidOperationException());

        var saved = Save(document, Incremental);
        var appended = Appended(original, saved);
        Assert.Equal(usesStream ? 2 : 1, ObjectCount(appended));
        Assert.Contains("/Prev ", appended, StringComparison.Ordinal);
        Assert.Equal(usesStream, appended.Contains("/Type /XRef", StringComparison.Ordinal));
        Assert.Equal(!usesStream, appended.Contains("\nxref\n", StringComparison.Ordinal));

        using var reread = PdfDocument.Open(saved);
        Assert.False(reread.WasRepaired);
        Assert.Equal("incremental", Assert.IsType<PdfString>(reread.Catalog["Note"]).Text);
        Assert.Equal(document.Pages.Count, reread.Pages.Count);
        for (var i = 0; i < document.Pages.Count; i++)
        {
            Assert.Equal(document.Pages[i].ExtractText(), reread.Pages[i].ExtractText());
        }
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void MetadataAndPageOperations_ReadBack(string name)
    {
        var original = File.ReadAllBytes(FixturePath(name));
        using var document = PdfDocument.Open(original);
        document.Info.Title = "Mis à jour";
        var expected = Enumerable.Range(0, document.Pages.Count).Reverse().Select(i => document.Pages[i].ExtractText()).ToList();
        for (var i = 1; i < document.Pages.Count; i++)
        {
            document.MovePage(i, 0);
        }

        document.SetPageRotation(0, 90);
        var saved = Save(document, Incremental);
        Appended(original, saved);

        using var reread = PdfDocument.Open(saved);
        Assert.False(reread.WasRepaired);
        Assert.Equal("Mis à jour", reread.Info.Title);
        Assert.Equal(expected, reread.Pages.Select(page => page.ExtractText()));
        Assert.Equal(90, reread.Pages[0].Rotation);
    }

    [Fact]
    public void ARemovedPage_IsMarkedFree()
    {
        var original = TestDocuments.Create([TestDocuments.TextAt(72, 700, "un"), TestDocuments.TextAt(72, 700, "deux")]);
        using var document = PdfDocument.Open(original);
        document.RemovePage(0);
        var saved = Save(document, Incremental);
        var appended = Appended(original, saved);
        Assert.Matches(@"\nxref\n0 1\n\d{10} 65535 f \n", appended);
        Assert.Matches(@"\d{10} 00001 f \n", appended);

        using var reread = PdfDocument.Open(saved);
        Assert.False(reread.WasRepaired);
        Assert.Equal("deux", Assert.Single(reread.Pages).ExtractText());
    }

    [Fact]
    public void AnObjectKeepsItsGeneration_AndReferencesToItUseIt()
    {
        var text = "%PDF-1.4\n";
        var catalog = text.Length;
        text += "1 3 obj\n<</Type /Catalog /Pages 2 0 R>>\nendobj\n";
        var pages = text.Length;
        text += "2 0 obj\n<</Type /Pages /Kids [] /Count 0>>\nendobj\n";
        var xref = text.Length;
        text += $"xref\n0 3\n0000000000 65535 f \n{catalog:D10} 00003 n \n{pages:D10} 00000 n \ntrailer\n<</Size 3 /Root 1 3 R>>\nstartxref\n{xref}\n%%EOF\n";
        var original = Encoding.ASCII.GetBytes(text);

        using var document = PdfDocument.Open(original);
        document.Catalog["Self"] = new PdfReference(1, 0);
        var saved = Save(document, Incremental);
        var appended = Appended(original, saved);
        Assert.Contains("1 3 obj\n", appended, StringComparison.Ordinal);
        Assert.Contains("/Self 1 3 R", appended, StringComparison.Ordinal);
        Assert.Contains("/Root 1 3 R", appended, StringComparison.Ordinal);
        Assert.Contains(" 00003 n \n", appended, StringComparison.Ordinal);
    }

    [Fact]
    public void AFileWithoutFinalNewline_GetsOneBeforeTheUpdate()
    {
        var original = TestDocuments.Create([TestDocuments.TextAt(72, 700, "fin")]);
        original = original[..^1];
        Assert.NotEqual((byte)'\n', original[^1]);
        using var document = PdfDocument.Open(original);
        document.Catalog["Note"] = new PdfString("x");
        var saved = Save(document, Incremental);
        Assert.Matches(@"^\n\d+ 0 obj\n", Appended(original, saved));
        using var reread = PdfDocument.Open(saved);
        Assert.False(reread.WasRepaired);
    }

    [Fact]
    public void TwoUpdates_ChainTheirSections()
    {
        var original = File.ReadAllBytes(FixturePath("edge-invoice.pdf"));
        byte[] first;
        using (var document = PdfDocument.Open(original))
        {
            document.Info.Title = "un";
            first = Save(document, Incremental);
        }

        byte[] second;
        using (var document = PdfDocument.Open(first))
        {
            document.Info.Author = "deux";
            second = Save(document, Incremental);
        }

        Appended(first, second);
        using var reread = PdfDocument.Open(second);
        Assert.False(reread.WasRepaired);
        Assert.Equal("un", reread.Info.Title);
        Assert.Equal("deux", reread.Info.Author);
    }

    [Fact]
    public void AddedObjectsAndStreams_ReadBack()
    {
        var original = File.ReadAllBytes(FixturePath("latex-fr.pdf"));
        using var document = PdfDocument.Open(original);
        var stream = new PdfStream();
        stream.SetData("données ajoutées"u8.ToArray());
        document.Catalog["Payload"] = document.AddObject(stream);
        var saved = Save(document, Incremental);
        Appended(original, saved);

        using var reread = PdfDocument.Open(saved);
        var payload = Assert.IsType<PdfStream>(reread.Resolve(reread.Catalog["Payload"]));
        Assert.Equal("données ajoutées"u8.ToArray(), payload.GetData());
    }

    [Fact]
    public void ACreatedDocument_CanBeUpdated()
    {
        using var source = PdfDocument.Open(FixturePath("edge-invoice.pdf"));
        using var document = PdfDocument.Create();
        document.AddPage(source.Pages[0]);
        using var reread = PdfDocument.Open(Save(document, Incremental));
        Assert.False(reread.WasRepaired);
        Assert.Equal(source.Pages[0].ExtractText(), Assert.Single(reread.Pages).ExtractText());
    }

    [Theory]
    [MemberData(nameof(EncryptedFiles))]
    public void AnEncryptedDocument_IsUpdatedEncryptedWithTheSameKey(string name, string? password)
    {
        var original = File.ReadAllBytes(EncryptedPath(name));
        using var document = PdfDocument.Open(original, new PdfOpenOptions { Password = password });
        document.Catalog["Note"] = new PdfString("secret note");
        var saved = Save(document, Incremental);
        var appended = Appended(original, saved);
        Assert.DoesNotContain("secret note", appended, StringComparison.Ordinal);

        using var reread = PdfDocument.Open(saved, new PdfOpenOptions { Password = password });
        Assert.False(reread.WasRepaired);
        Assert.Equal(document.Permissions, reread.Permissions);
        Assert.Equal(document.ExtractText(), reread.ExtractText());
        Assert.Equal("secret note", Assert.IsType<PdfString>(reread.Catalog["Note"]).Text);
        using var asOwner = PdfDocument.Open(saved, new PdfOpenOptions { Password = "owner" });
        Assert.Equal(PdfPermissions.All, asOwner.Permissions);
    }

    [Fact]
    public void ARepairedFile_IsRefused_BeforeAnythingIsWritten()
    {
        var data = TestDocuments.Create([TestDocuments.TextAt(72, 700, "réparé")]);
        var text = Encoding.Latin1.GetString(data);
        var broken = Encoding.Latin1.GetBytes(text[..text.LastIndexOf("startxref", StringComparison.Ordinal)] + "startxref\n999999\n%%EOF\n");
        using var document = PdfDocument.Open(broken);
        Assert.True(document.WasRepaired);
        using var output = new MemoryStream();
        Assert.Throws<InvalidOperationException>(() => document.Save(output, Incremental));
        Assert.Equal(0, output.Length);
    }

    [Fact]
    public void AFileWithBytesBeforeItsHeader_IsRefused_BeforeAnythingIsWritten()
    {
        var data = Encoding.Latin1.GetBytes("junk\n").Concat(TestDocuments.Create([TestDocuments.TextAt(72, 700, "x")])).ToArray();
        using var document = PdfDocument.Open(data);
        Assert.False(document.WasRepaired);
        document.Catalog["Note"] = new PdfString("x");
        using var output = new MemoryStream();
        Assert.Throws<InvalidOperationException>(() => document.Save(output, Incremental));
        Assert.Equal(0, output.Length);
    }

    [Fact]
    public void AnObjectThatCannotBeWritten_FailsBeforeAnythingIsWritten()
    {
        using var document = TestDocuments.Open(TestDocuments.TextAt(72, 700, "x"));
        var loop = new PdfArray();
        loop.Add(loop);
        document.Catalog["Loop"] = loop;
        using var output = new MemoryStream();
        Assert.Throws<InvalidOperationException>(() => document.Save(output, Incremental));
        Assert.Equal(0, output.Length);
    }

    [Fact]
    public void ObjectsAlreadyFree_StayChainedFromEntryZero()
    {
        var text = "%PDF-1.4\n";
        var offsets = new int[6];
        void Add(int number, string body)
        {
            offsets[number] = text.Length;
            text += $"{number} 0 obj\n{body}\nendobj\n";
        }

        Add(1, "<</Type /Catalog /Pages 2 0 R>>");
        Add(2, "<</Type /Pages /Kids [4 0 R 5 0 R] /Count 2>>");
        Add(4, "<</Type /Page /Parent 2 0 R /MediaBox [0 0 100 100]>>");
        Add(5, "<</Type /Page /Parent 2 0 R /MediaBox [0 0 200 200]>>");
        var xref = text.Length;
        text += $"xref\n0 6\n0000000003 65535 f \n{offsets[1]:D10} 00000 n \n{offsets[2]:D10} 00000 n \n0000000000 00002 f \n"
            + $"{offsets[4]:D10} 00000 n \n{offsets[5]:D10} 00000 n \ntrailer\n<</Size 6 /Root 1 0 R>>\nstartxref\n{xref}\n%%EOF\n";
        var original = Encoding.ASCII.GetBytes(text);

        using var document = PdfDocument.Open(original);
        document.RemovePage(0);
        var appended = Appended(original, Save(document, Incremental));
        // Entry 0 -> 3 (still free, generation 2) -> 4 (the removed page, generation 1) -> 0.
        Assert.Contains("\n0000000003 65535 f \n", appended, StringComparison.Ordinal);
        Assert.Contains("\n0000000004 00002 f \n0000000000 00001 f \n", appended, StringComparison.Ordinal);
    }

    [Fact]
    public void BytesAfterTheEndOfFile_AreKept()
    {
        var original = TestDocuments.Create([TestDocuments.TextAt(72, 700, "fin")]).Concat(Encoding.Latin1.GetBytes("\r\n%garbage")).ToArray();
        using var document = PdfDocument.Open(original);
        document.Info.Title = "après";
        var saved = Save(document, Incremental);
        Appended(original, saved);
        using var reread = PdfDocument.Open(saved);
        Assert.False(reread.WasRepaired);
        Assert.Equal("après", reread.Info.Title);
    }

    [Fact]
    public void IncrementalWithObjectStreams_IsRefused()
    {
        using var document = TestDocuments.Open(TestDocuments.TextAt(72, 700, "x"));
        using var output = new MemoryStream();
        Assert.Throws<ArgumentException>(() => document.Save(output, new PdfSaveOptions { Incremental = true, ObjectStreams = PdfObjectStreams.Always }));
        Assert.Equal(0, output.Length);
    }

    [Fact]
    public void SavingToThePathOfTheOpenedFile_AppendsToIt()
    {
        var path = Path.Combine(Path.GetTempPath(), $"incremental-{Guid.NewGuid():N}.pdf");
        var original = File.ReadAllBytes(FixturePath("edge-truetype.pdf"));
        File.WriteAllBytes(path, original);
        try
        {
            using (var document = PdfDocument.Open(path))
            {
                document.Info.Title = "chemin";
                document.Save(path, Incremental);
            }

            var saved = File.ReadAllBytes(path);
            Appended(original, saved);
            using var reread = PdfDocument.Open(saved);
            Assert.Equal("chemin", reread.Info.Title);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
