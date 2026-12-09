// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Thor.Pdf.Document;
using Thor.Pdf.Drawing;
using Thor.Pdf.Security;

namespace Thor.Pdf.Tests.Security;

/// <summary>Saving with <see cref="PdfSaveOptions.Encryption"/> (AES-256, revision 6) and <see cref="PdfSaveOptions.RemoveEncryption"/>.</summary>
public sealed class EncryptionTests
{
    private const string Text = "Texte secret 2026";

    [Fact]
    public void Save_WithEncryption_OpensOnlyWithAPassword()
    {
        var bytes = SaveNew(new PdfEncryption("user", "owner", PdfPermissions.Print));

        Assert.Throws<PdfEncryptedDocumentException>(() => PdfDocument.Open(bytes));
        Assert.Throws<PdfEncryptedDocumentException>(() => PdfDocument.Open(bytes, new PdfOpenOptions { Password = "wrong" }));
        using var asUser = PdfDocument.Open(bytes, new PdfOpenOptions { Password = "user" });
        Assert.Contains(Text, asUser.Pages[0].ExtractText(), StringComparison.Ordinal);
        Assert.Equal(PdfPermissions.Print, asUser.Permissions);
        using var asOwner = PdfDocument.Open(bytes, new PdfOpenOptions { Password = "owner" });
        Assert.Equal(PdfPermissions.All, asOwner.Permissions);
        Assert.Contains(Text, asOwner.Pages[0].ExtractText(), StringComparison.Ordinal);
    }

    [Fact]
    public void Save_WithEncryption_HidesTheTextFromTheBytes()
    {
        var bytes = SaveNew(new PdfEncryption("", "owner"), compress: false);

        Assert.DoesNotContain("secret", System.Text.Encoding.Latin1.GetString(bytes), StringComparison.Ordinal);
        Assert.StartsWith("%PDF-1.7", System.Text.Encoding.ASCII.GetString(bytes, 0, 8), StringComparison.Ordinal);
    }

    [Fact]
    public void Save_WithAnEmptyUserPassword_OpensWithoutOneAndKeepsTheRestrictions()
    {
        var bytes = SaveNew(new PdfEncryption("", "owner", PdfPermissions.Print | PdfPermissions.CopyContent));

        using var document = PdfDocument.Open(bytes);
        Assert.Equal(PdfPermissions.Print | PdfPermissions.CopyContent, document.Permissions);
        Assert.Contains(Text, document.Pages[0].ExtractText(), StringComparison.Ordinal);
    }

    [Fact]
    public void Save_WithAnEmptyOwnerPassword_LeavesNoPasswordThatLiftsTheRestrictions()
    {
        var bytes = SaveNew(new PdfEncryption("user", "", PdfPermissions.None));

        Assert.Throws<PdfEncryptedDocumentException>(() => PdfDocument.Open(bytes, new PdfOpenOptions { Password = "" }));
        using var document = PdfDocument.Open(bytes, new PdfOpenOptions { Password = "user" });
        Assert.Equal(PdfPermissions.None, document.Permissions);
    }

    [Fact]
    public void Save_WithEncryptionAndObjectStreams_ReadsBack()
    {
        using var created = Created();
        var bytes = Save(created, new PdfSaveOptions { Encryption = new PdfEncryption("user", "owner"), ObjectStreams = PdfObjectStreams.Always });

        using var document = PdfDocument.Open(bytes, new PdfOpenOptions { Password = "user" });
        Assert.Contains(Text, document.Pages[0].ExtractText(), StringComparison.Ordinal);
    }

    [Fact]
    public void Save_WithEncryption_ReplacesTheEncryptionOfAnEncryptedFile()
    {
        using var source = PdfDocument.Open(Encrypted("aes-128"), new PdfOpenOptions { Password = "owner" });
        var expected = source.Pages[0].ExtractText();

        var bytes = Save(source, new PdfSaveOptions { Encryption = new PdfEncryption("new-user", "new-owner") });

        Assert.Throws<PdfEncryptedDocumentException>(() => PdfDocument.Open(bytes, new PdfOpenOptions { Password = "owner" }));
        using var document = PdfDocument.Open(bytes, new PdfOpenOptions { Password = "new-user" });
        Assert.Equal(expected, document.Pages[0].ExtractText());
    }

    [Fact]
    public void Save_RemovingTheEncryption_WritesTheFileInClear()
    {
        using var source = PdfDocument.Open(Encrypted("aes-256-r6-user"), new PdfOpenOptions { Password = "owner" });
        var expected = source.Pages[0].ExtractText();

        var bytes = Save(source, new PdfSaveOptions { RemoveEncryption = true });

        using var document = PdfDocument.Open(bytes);
        Assert.Equal(expected, document.Pages[0].ExtractText());
        Assert.DoesNotContain("/Encrypt", System.Text.Encoding.Latin1.GetString(bytes), StringComparison.Ordinal);
    }

    [Fact]
    public void Save_ChangingTheEncryption_NeedsTheOwnerPassword()
    {
        using var source = PdfDocument.Open(Encrypted("aes-256-r6-restricted"));

        Assert.Throws<InvalidOperationException>(() => Save(source, new PdfSaveOptions { RemoveEncryption = true }));
        Assert.Throws<InvalidOperationException>(() => Save(source, new PdfSaveOptions { Encryption = new PdfEncryption("", "x") }));
    }

    [Fact]
    public void Save_RefusesConflictingOptions()
    {
        using var document = Created();
        var encryption = new PdfEncryption("user", "owner");

        Assert.Throws<ArgumentException>(() => Save(document, new PdfSaveOptions { Encryption = encryption, RemoveEncryption = true }));
        Assert.Throws<ArgumentException>(() => Save(document, new PdfSaveOptions { Encryption = encryption, Incremental = true }));
    }

    [Fact]
    public void Save_RefusesToEncryptAPdfADocument()
    {
        using var document = PdfDocument.Create(PdfConformance.PdfA2b);
        document.AddBlankPage(595, 842);

        Assert.Throws<InvalidOperationException>(() => Save(document, new PdfSaveOptions { Encryption = new PdfEncryption("", "owner") }));
    }

    [Fact]
    public void PdfEncryption_RefusesANullPassword()
    {
        Assert.Throws<ArgumentNullException>(() => new PdfEncryption(null!, "owner"));
        Assert.Throws<ArgumentNullException>(() => new PdfEncryption("user", null!));
    }

    [Fact]
    public void Open_GrantsNothingWhenPIsEditedWithoutPerms()
    {
        var bytes = SaveNew(new PdfEncryption("", "owner", PdfPermissions.None));
        var text = System.Text.Encoding.Latin1.GetString(bytes);
        Assert.Contains("/P -3904", text, StringComparison.Ordinal);
        var edited = System.Text.Encoding.Latin1.GetBytes(text.Replace("/P -3904", "/P -4   ", StringComparison.Ordinal));

        using (var untouched = PdfDocument.Open(bytes))
        {
            Assert.Equal(PdfPermissions.None, untouched.Permissions);
        }

        using var document = PdfDocument.Open(edited);
        Assert.Equal(PdfPermissions.None, document.Permissions);
        Assert.Throws<InvalidOperationException>(() => Save(document, new PdfSaveOptions { RemoveEncryption = true }));
    }

    [Fact]
    public void Open_KeepsThePermissionsMatchingPerms()
    {
        var bytes = SaveNew(new PdfEncryption("", "owner", PdfPermissions.Print | PdfPermissions.FillForms));

        using var document = PdfDocument.Open(bytes);
        Assert.Equal(PdfPermissions.Print | PdfPermissions.FillForms, document.Permissions);
    }

    [Fact]
    public void PdfEncryption_DropsHighQualityPrintingWithoutPrinting()
    {
        Assert.Equal(PdfPermissions.CopyContent, new PdfEncryption("", "o", PdfPermissions.PrintHighQuality | PdfPermissions.CopyContent).Permissions);
        Assert.Equal(PdfPermissions.Print | PdfPermissions.PrintHighQuality, new PdfEncryption("", "o", PdfPermissions.Print | PdfPermissions.PrintHighQuality).Permissions);
    }

    [Fact]
    public void PdfEncryption_RefusesAnUnpairedSurrogate() => Assert.Throws<ArgumentException>(() => new PdfEncryption("a\uD800", "owner"));

    [Theory]
    [InlineData(PdfPermissions.None, unchecked((int)0xFFFFF0C0))]
    [InlineData(PdfPermissions.Print, unchecked((int)0xFFFFF0C4))]
    [InlineData(PdfPermissions.All, -4)]
    public void P_SetsTheRequiredBits(PdfPermissions permissions, int expected) => Assert.Equal(expected, StandardEncryption.P(permissions));

    private static PdfDocument Created()
    {
        var document = PdfDocument.Create();
        document.AddBlankPage(595, 842);
        using var canvas = document.DrawOnPage(0);
        canvas.DrawText(Text, PdfStandardFont.Helvetica, 12, 72, 720);
        return document;
    }

    private static byte[] SaveNew(PdfEncryption encryption, bool compress = true)
    {
        using var document = Created();
        if (!compress)
        {
            document.CompressionLevel = System.IO.Compression.CompressionLevel.NoCompression;
        }

        return Save(document, new PdfSaveOptions { Encryption = encryption });
    }

    private static byte[] Save(PdfDocument document, PdfSaveOptions options)
    {
        using var stream = new MemoryStream();
        document.Save(stream, options);
        return stream.ToArray();
    }

    private static string Encrypted(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "Encrypted", name + ".pdf");
}
