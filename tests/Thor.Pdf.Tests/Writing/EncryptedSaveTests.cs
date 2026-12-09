// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Text;
using Thor.Pdf.Document;
using Thor.Pdf.Model;

namespace Thor.Pdf.Tests.Writing;

/// <summary>An encrypted document is saved encrypted again, with its own encryption dictionary and file key.</summary>
public sealed class EncryptedSaveTests
{
    public static TheoryData<string, string?> Files => new()
    {
        { "rc4-40", null },
        { "rc4-40-restricted", null },
        { "rc4-128", null },
        { "rc4-128-v4", null },
        { "rc4-128-user", "user" },
        { "aes-128", null },
        { "aes-128-clear-metadata", null },
        { "aes-256-r5", null },
        { "aes-256-r6", null },
        { "aes-256-r6-restricted", null },
        { "aes-256-r6-user", "user" },
    };

    private static string Encrypted(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "Encrypted", name + ".pdf");

    private static byte[] Save(PdfDocument document)
    {
        using var output = new MemoryStream();
        document.Save(output);
        return output.ToArray();
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void ASavedEncryptedDocument_OpensWithTheSamePasswordsAndText(string name, string? password)
    {
        using var original = PdfDocument.Open(Encrypted(name), new PdfOpenOptions { Password = password });
        original.Catalog["Note"] = new PdfString("secret note");
        var saved = Save(original);
        Assert.Contains("/Encrypt", Encoding.Latin1.GetString(saved), StringComparison.Ordinal);
        Assert.DoesNotContain("secret note", Encoding.Latin1.GetString(saved), StringComparison.Ordinal);

        using var reread = PdfDocument.Open(saved, new PdfOpenOptions { Password = password });
        Assert.False(reread.WasRepaired);
        Assert.Equal(original.Permissions, reread.Permissions);
        Assert.Equal(original.ExtractText(), reread.ExtractText());
        Assert.Equal("secret note", Assert.IsType<PdfString>(reread.Catalog["Note"]).Text);

        using var asOwner = PdfDocument.Open(saved, new PdfOpenOptions { Password = "owner" });
        Assert.Equal(PdfPermissions.All, asOwner.Permissions);
    }

    [Theory]
    [InlineData("rc4-40")]
    [InlineData("aes-128")]
    [InlineData("aes-128-clear-metadata")]
    [InlineData("aes-256-r6")]
    public void AnAddedStream_IsEncryptedAndReadBack(string name)
    {
        using var original = PdfDocument.Open(Encrypted(name));
        var stream = new PdfStream();
        stream.SetData("hidden payload"u8, compress: false);
        original.Catalog["Payload"] = original.AddObject(stream);
        var saved = Save(original);
        Assert.DoesNotContain("hidden payload", Encoding.Latin1.GetString(saved), StringComparison.Ordinal);

        using var reread = PdfDocument.Open(saved);
        var payload = Assert.IsType<PdfStream>(reread.Resolve(reread.Catalog["Payload"]));
        Assert.Equal("hidden payload"u8.ToArray(), payload.GetData());
    }

    [Fact]
    public void TheEncryptionDictionary_CannotBeReplaced()
    {
        using var original = PdfDocument.Open(Encrypted("rc4-128"));
        var text = Encoding.Latin1.GetString(File.ReadAllBytes(Encrypted("rc4-128")));
        var at = text.LastIndexOf("/Encrypt ", StringComparison.Ordinal) + 9;
        var number = int.Parse(text[at..text.IndexOf(' ', at)], System.Globalization.CultureInfo.InvariantCulture);
        Assert.Throws<InvalidOperationException>(() => original.SetObject(new PdfReference(number, 0), new PdfDictionary()));
    }

    [Theory]
    [InlineData("rc4-128-user")]
    [InlineData("aes-256-r6-user")]
    public void ASavedDocument_StillAsksForItsUserPassword(string name)
    {
        using var original = PdfDocument.Open(Encrypted(name), new PdfOpenOptions { Password = "user" });
        var saved = Save(original);
        Assert.Throws<PdfEncryptedDocumentException>(() => PdfDocument.Open(saved));
    }
}
