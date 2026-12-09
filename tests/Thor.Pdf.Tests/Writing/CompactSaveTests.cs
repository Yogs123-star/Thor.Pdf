// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Text;
using System.Text.RegularExpressions;
using Thor.Pdf.Document;
using Thor.Pdf.Security;
using Thor.Pdf.Tests.TestSupport;

namespace Thor.Pdf.Tests.Writing;

/// <summary>A document saved with object streams and a cross-reference stream reads back the same, from a smaller file.</summary>
public sealed partial class CompactSaveTests
{
    private static readonly PdfSaveOptions Compact = new() { ObjectStreams = PdfObjectStreams.Always };

    private static string FixturePath(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name);

    private static string Encrypted(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "Encrypted", name + ".pdf");

    private static byte[] Save(PdfDocument document, PdfSaveOptions? options = null)
    {
        using var output = new MemoryStream();
        document.Save(output, options);
        return output.ToArray();
    }

    private static void AssertSameText(PdfDocument original, PdfDocument saved)
    {
        Assert.False(saved.WasRepaired);
        Assert.Equal(original.Pages.Count, saved.Pages.Count);
        for (var i = 0; i < original.Pages.Count; i++)
        {
            Assert.Equal(original.Pages[i].MediaBox, saved.Pages[i].MediaBox);
            Assert.Equal(original.Pages[i].ExtractText(), saved.Pages[i].ExtractText());
        }
    }

    [GeneratedRegex(@"(?<=\n)\d+ 0 obj\n(.*?)\nendobj\n", RegexOptions.Singleline)]
    private static partial Regex TopLevelObject();

    /// <summary>The bodies of the objects written at the top of the file, outside object streams.</summary>
    private static List<string> TopLevelBodies(byte[] file) =>
        [.. TopLevelObject().Matches(Encoding.Latin1.GetString(file)).Select(match => match.Groups[1].Value)];

    [Fact]
    public void AFileWithObjectStreams_RepairedOrNot_KeepsThemByDefault_UnlessAskedNotTo()
    {
        using var original = PdfDocument.Open(FixturePath("latex-fr.pdf"));
        var compact = Save(original, Compact);
        // Cut before its last cross-reference stream: the file must be repaired.
        var cut = compact.AsSpan(0, Encoding.Latin1.GetString(compact).LastIndexOf("/XRef", StringComparison.Ordinal)).ToArray();
        using var intact = PdfDocument.Open(compact);
        using var repaired = PdfDocument.Open(cut);
        using var created = PdfDocument.Create();
        created.AddBlankPage(200, 200);

        Assert.True(repaired.WasRepaired);
        foreach (var document in new[] { intact, repaired })
        {
            var kept = Save(document);
            Assert.Contains("/ObjStm", Encoding.Latin1.GetString(kept), StringComparison.Ordinal);
            Assert.True(kept.Length < compact.Length * 1.1, $"{kept.Length} against {compact.Length}");
            using var reread = PdfDocument.Open(kept);
            AssertSameText(original, reread);
            Assert.DoesNotContain("/ObjStm", Encoding.Latin1.GetString(Save(document, new PdfSaveOptions { ObjectStreams = PdfObjectStreams.Never })), StringComparison.Ordinal);
        }

        Assert.DoesNotContain("/ObjStm", Encoding.Latin1.GetString(Save(created)), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("latex-fr.pdf")]
    [InlineData("latex-annotations.pdf")]
    [InlineData("latex-bitmap.pdf")]
    [InlineData("latex-columns.pdf")]
    [InlineData("edge-invoice.pdf")]
    [InlineData("edge-truetype.pdf")]
    public void RealFiles_ReadBackTheSameFromASmallerFile(string name)
    {
        using var original = PdfDocument.Open(FixturePath(name));
        var plain = Save(original, new PdfSaveOptions { ObjectStreams = PdfObjectStreams.Never });
        var compact = Save(original, Compact);
        using var reread = PdfDocument.Open(compact);
        AssertSameText(original, reread);
        Assert.True(compact.Length < plain.Length, $"{compact.Length} >= {plain.Length}");
        Assert.Equal(compact, Save(reread, Compact));
    }

    [Fact]
    public void OnlyStreamsAreWrittenAtTheTop_AndNoXrefTableNorTrailer()
    {
        using var original = TestDocuments.Open(TestDocuments.TextAt(72, 700, "Bonjour"), TestDocuments.TextAt(72, 700, "Monde"));
        var compact = Save(original, Compact);
        var text = Encoding.Latin1.GetString(compact);
        Assert.Contains("/Type /ObjStm", text, StringComparison.Ordinal);
        Assert.Contains("/Type /XRef", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\nxref\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain("trailer", text, StringComparison.Ordinal);
        Assert.EndsWith("%%EOF\n", text, StringComparison.Ordinal);
        Assert.All(TopLevelBodies(compact), body => Assert.EndsWith("endstream", body, StringComparison.Ordinal));
        using var reread = PdfDocument.Open(compact);
        Assert.Equal("Bonjour\fMonde", reread.ExtractText());
    }

    [Fact]
    public void ManyObjects_AreSpreadOverSeveralObjectStreams()
    {
        var pages = Enumerable.Range(0, 250).Select(i => TestDocuments.TextAt(72, 700, "page " + i)).ToArray();
        using var original = TestDocuments.Open(pages);
        var compact = Save(original, Compact);
        var streams = Regex.Count(Encoding.Latin1.GetString(compact), "/Type /ObjStm");
        Assert.True(streams >= 3, streams.ToString(System.Globalization.CultureInfo.InvariantCulture));
        using var reread = PdfDocument.Open(compact);
        AssertSameText(original, reread);
    }

    [Theory]
    [InlineData("%PDF-1.4", "%PDF-1.5\n")]
    [InlineData("%PDF-1.7", "%PDF-1.7\n")]
    public void TheHeaderIsRaisedTo15WhenLower(string header, string expected)
    {
        var data = TestDocuments.Create([TestDocuments.TextAt(72, 700, "x")]);
        Encoding.Latin1.GetBytes(header).CopyTo(data, 0);
        using var original = PdfDocument.Open(data);
        Assert.StartsWith(expected, Encoding.Latin1.GetString(Save(original, Compact)), StringComparison.Ordinal);
    }

    [Fact]
    public void EditsAndMetadata_AreSaved()
    {
        using var original = PdfDocument.Open(FixturePath("latex-fr.pdf"));
        original.Info.Title = "Titre compact";
        original.RemovePage(0);
        using var reread = PdfDocument.Open(Save(original, Compact));
        Assert.Equal("Titre compact", reread.Info.Title);
        Assert.Equal(original.Pages.Count, reread.Pages.Count);
    }

    [Theory]
    [MemberData(nameof(EncryptedSaveTests.Files), MemberType = typeof(EncryptedSaveTests))]
    public void EncryptedFiles_StayEncryptedWithTheSamePasswords(string name, string? password)
    {
        using var original = PdfDocument.Open(Encrypted(name), new PdfOpenOptions { Password = password });
        var compact = Save(original, Compact);
        using var reread = PdfDocument.Open(compact, new PdfOpenOptions { Password = password });
        Assert.Contains("/Encrypt ", Encoding.Latin1.GetString(compact), StringComparison.Ordinal);
        AssertSameText(original, reread);
        using var asOwner = PdfDocument.Open(compact, new PdfOpenOptions { Password = "owner" });
        Assert.Equal(PdfPermissions.All, asOwner.Permissions);

        // Only the encryption dictionary is written at the top besides streams, and the text is not in clear.
        Assert.Single(TopLevelBodies(compact), body => !body.EndsWith("endstream", StringComparison.Ordinal));
        Assert.DoesNotContain("/Type /Page ", Encoding.Latin1.GetString(compact), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Rc4", "Rc4", true)]
    [InlineData("None", "Aes128", true)]
    [InlineData("Aes128", "None", false)]
    public void ObjectsArePackedOnlyWhenTheObjectStreamIsEncryptedAsMuchAsItsStrings(string strings, string streams, bool packs)
    {
        var decryptor = new ObjectDecryptor(new byte[16], Enum.Parse<CryptMethod>(strings), Enum.Parse<CryptMethod>(streams), [], encryptMetadata: true);
        Assert.Equal(packs, decryptor.ProtectsObjectStreams);
    }

    [Fact]
    public void AnEmptyDocument_IsSavedCompact()
    {
        using var original = PdfDocument.Create();
        using var reread = PdfDocument.Open(Save(original, Compact));
        Assert.Empty(reread.Pages);
    }

    [Fact]
    public void SavingToAPath_TakesTheOptions()
    {
        using var original = TestDocuments.Open(TestDocuments.TextAt(72, 700, "x"));
        var path = Path.Combine(Path.GetTempPath(), $"thorpdf-compact-{Guid.NewGuid():N}.pdf");
        try
        {
            original.Save(path, Compact);
            Assert.Contains("/Type /XRef", Encoding.Latin1.GetString(File.ReadAllBytes(path)), StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
