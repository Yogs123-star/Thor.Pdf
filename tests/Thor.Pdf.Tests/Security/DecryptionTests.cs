// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Text;
using Thor.Pdf.Document;
using Thor.Pdf.Objects;
using Thor.Pdf.Security;
using Thor.Pdf.Tests.TestSupport;

namespace Thor.Pdf.Tests.Security;

/// <summary>
/// Fixtures/Encrypted holds edge-invoice.pdf encrypted by qpdf 12.4.2 with each method of the standard security
/// handler (commands in docs/PROVENANCE.md). The owner password is always "owner"; the "-user" files also need "user".
/// </summary>
public sealed class DecryptionTests
{
    private static readonly Lazy<string> PlainText = new(() =>
    {
        using var document = PdfDocument.Open(Fixture("edge-invoice.pdf"));
        return document.Pages[0].ExtractText();
    });

    /// <summary>aes-128-clear-metadata has /EncryptMetadata false, which changes the key of revision 4.</summary>
    public static TheoryData<string> WithoutUserPassword =>
        ["rc4-40", "rc4-40-restricted", "rc4-128", "rc4-128-v4", "aes-128", "aes-128-clear-metadata", "aes-256-r5", "aes-256-r6", "aes-256-r6-restricted"];

    public static TheoryData<string> WithUserPassword => ["rc4-128-user", "aes-256-r6-user"];

    [Theory]
    [MemberData(nameof(WithoutUserPassword))]
    public void Open_DecryptsWithTheEmptyUserPassword(string name)
    {
        using var document = PdfDocument.Open(Encrypted(name));
        var text = document.Pages[0].GetText();
        Assert.Equal(PlainText.Value, text.Text);
        Assert.Empty(text.Warnings);
    }

    [Theory]
    [MemberData(nameof(WithoutUserPassword))]
    [MemberData(nameof(WithUserPassword))]
    public void Open_DecryptsWithTheOwnerPassword(string name)
    {
        using var document = PdfDocument.Open(Encrypted(name), new PdfOpenOptions { Password = "owner" });
        Assert.Equal(PlainText.Value, document.Pages[0].ExtractText());
    }

    [Theory]
    [MemberData(nameof(WithUserPassword))]
    public void Open_DecryptsWithTheUserPassword(string name)
    {
        using var document = PdfDocument.Open(Encrypted(name), new PdfOpenOptions { Password = "user" });
        Assert.Equal(PlainText.Value, document.Pages[0].ExtractText());
        Assert.Single(document.Search("FR76-3000-4000"));
    }

    [Theory]
    [MemberData(nameof(WithUserPassword))]
    public void Open_AsksForTheUserPassword(string name)
    {
        var error = Assert.Throws<PdfEncryptedDocumentException>(() => PdfDocument.Open(Encrypted(name)));
        Assert.Contains("password", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(WithUserPassword))]
    public void Open_RejectsAWrongPassword(string name)
    {
        Assert.Throws<PdfEncryptedDocumentException>(() => PdfDocument.Open(Encrypted(name), new PdfOpenOptions { Password = "wrong" }));
    }

    /// <summary>rc4-128 keeps a trailer keyword; aes-256-r6 has only an xref stream, which repair must find before any object stream.</summary>
    [Theory]
    [InlineData("rc4-128")]
    [InlineData("aes-128")]
    [InlineData("aes-256-r6")]
    public void Open_RepairsAnEncryptedFileWithABrokenXref(string name)
    {
        var text = Encoding.Latin1.GetString(File.ReadAllBytes(Encrypted(name)));
        var start = text.LastIndexOf("startxref", StringComparison.Ordinal);
        var broken = Encoding.Latin1.GetBytes(text[..start] + "startxref\n999999\n%%EOF\n");

        using var document = PdfDocument.Open(broken);
        Assert.True(document.WasRepaired);
        Assert.Equal(PlainText.Value, document.Pages[0].ExtractText());
    }

    /// <summary>
    /// rc4-40-restricted clears bits 3 to 6, which revision 2 extends to the bits of revision 3; aes-256-r6-restricted
    /// allows low-resolution printing, forms and accessibility only. The owner password always gives every permission.
    /// </summary>
    [Theory]
    [InlineData("edge-invoice.pdf", null, PdfPermissions.All)]
    [InlineData("Encrypted/aes-256-r6.pdf", null, PdfPermissions.All)]
    [InlineData("Encrypted/rc4-40-restricted.pdf", null, PdfPermissions.None)]
    [InlineData("Encrypted/rc4-40-restricted.pdf", "owner", PdfPermissions.All)]
    [InlineData("Encrypted/aes-256-r6-restricted.pdf", null, PdfPermissions.Print | PdfPermissions.FillForms | PdfPermissions.ExtractForAccessibility)]
    [InlineData("Encrypted/aes-256-r6-restricted.pdf", "owner", PdfPermissions.All)]
    [InlineData("Encrypted/aes-256-r6-user.pdf", "user", PdfPermissions.All)]
    public void Permissions_ReportWhatTheAuthorAllows(string file, string? password, PdfPermissions expected)
    {
        using var document = PdfDocument.Open(Fixture(file), new PdfOpenOptions { Password = password });
        Assert.Equal(expected, document.Permissions);
        Assert.Equal(PlainText.Value, document.Pages[0].ExtractText());
    }

    /// <summary>High-quality printing counts only with printing; revision 2 extends bits 3 to 6 to the later four.</summary>
    [Theory]
    [InlineData(-4, 3, PdfPermissions.All)]
    [InlineData((-3132 | 2048) & ~4, 4, PdfPermissions.FillForms | PdfPermissions.ExtractForAccessibility)]
    [InlineData(-64 | 16, 2, PdfPermissions.CopyContent | PdfPermissions.ExtractForAccessibility)]
    public void Permissions_ReadTheBitsOfTheRevision(int p, int revision, PdfPermissions expected)
    {
        Assert.Equal(expected, StandardSecurityHandler.Permissions(p, revision));
    }

    /// <summary>A stray trailer without /Encrypt must not hide the encrypted xref stream from repair.</summary>
    [Fact]
    public void Open_RepairsAnEncryptedFileWhoseTrailerKeywordIsStray()
    {
        var text = Encoding.Latin1.GetString(File.ReadAllBytes(Encrypted("aes-256-r6")));
        var start = text.LastIndexOf("startxref", StringComparison.Ordinal);
        var broken = Encoding.Latin1.GetBytes(text[..start] + "trailer\n<< /Root 1 0 R /Size 125 >>\nstartxref\n999999\n%%EOF\n");

        using var document = PdfDocument.Open(broken);
        Assert.True(document.WasRepaired);
        Assert.Equal(PlainText.Value, document.Pages[0].ExtractText());
    }

    /// <summary>Version 4 keys are 128 bits whatever /Length says; AESV3 needs the 256-bit key of revisions 5 and 6.</summary>
    [Theory]
    [InlineData("/Filter /Standard /Length 128", "/Filter /Standard /Length 40 ", true)]
    [InlineData("/CFM /AESV2", "/CFM /AESV3", false)]
    public void Open_ChecksTheKeyOfVersion4(string entry, string replacement, bool readable)
    {
        var text = Encoding.Latin1.GetString(File.ReadAllBytes(Encrypted("aes-128-clear-metadata")));
        Assert.Contains(entry, text, StringComparison.Ordinal);
        var changed = Encoding.Latin1.GetBytes(text.Replace(entry, replacement, StringComparison.Ordinal));

        if (readable)
        {
            using var document = PdfDocument.Open(changed);
            Assert.Equal(PlainText.Value, document.Pages[0].ExtractText());
        }
        else
        {
            Assert.Throws<PdfEncryptedDocumentException>(() => PdfDocument.Open(changed));
        }
    }

    [Theory]
    [InlineData("/Filter /Adobe.PubSec /V 4 /R 4")]
    [InlineData("/Filter /Standard /V 3 /R 3 /O <00> /U <00> /P -4")]
    [InlineData("/Filter /Standard /V 1 /R 2 /O <00> /U <00> /P -4")]
    [InlineData("/Filter /Standard /V 1 /R 2")]
    public void Open_RejectsAnEncryptionItCannotRead(string encrypt)
    {
        var text = Encoding.Latin1.GetString(TestDocuments.Create([TestDocuments.TextAt(72, 700, "Hello")]));
        var encrypted = Encoding.Latin1.GetBytes(text.Replace("/Root", $"/Encrypt << {encrypt} >> /Root", StringComparison.Ordinal));
        Assert.Throws<PdfEncryptedDocumentException>(() => PdfDocument.Open(encrypted));
    }

    /// <summary>qpdf writes neither case: a stream naming the /Identity crypt filter, and an xref stream, stay as read.</summary>
    [Fact]
    public void Decrypt_LeavesIdentityCryptFilterAndXrefStreamsInClear()
    {
        var decryptor = new ObjectDecryptor(new byte[16], CryptMethod.Rc4, CryptMethod.Rc4, new() { ["Identity"] = CryptMethod.None }, encryptMetadata: true);
        var id = new ObjectId(7, 0);

        var crypt = Stream(new PdfName("Crypt"), "Type", new PdfName("Metadata"));
        var xref = Stream(new PdfName("FlateDecode"), "Type", new PdfName("XRef"));
        var plain = Stream(new PdfName("FlateDecode"), "Subtype", new PdfName("Form"));

        Assert.Same(crypt, decryptor.Decrypt(crypt, id));
        Assert.Same(xref, decryptor.Decrypt(xref, id));
        Assert.NotEqual(plain.RawData.ToArray(), Assert.IsType<PdfStream>(decryptor.Decrypt(plain, id)).RawData.ToArray());

        static PdfStream Stream(PdfName filter, string key, PdfName value) => new(
            new PdfDictionary(new Dictionary<string, PdfObject>(StringComparer.Ordinal) { ["Filter"] = filter, [key] = value }),
            "stream data"u8.ToArray());
    }

    /// <summary>The test vectors of the original RC4 description, as given by Wikipedia's RC4 article.</summary>
    [Theory]
    [InlineData("Key", "Plaintext", "BBF316E8D940AF0AD3")]
    [InlineData("Wiki", "pedia", "1021BF0420")]
    [InlineData("Secret", "Attack at dawn", "45A01F645FC35B383552544B9BF5")]
    public void Rc4_MatchesTheKnownVectors(string key, string plain, string expected)
    {
        Assert.Equal(expected, Convert.ToHexString(Rc4.Apply(Encoding.ASCII.GetBytes(key), Encoding.ASCII.GetBytes(plain))));
    }

    [Fact]
    public void AesDecryptorsWithDifferentKeysInterleavedOnOneThreadRoundTrip()
    {
        // The AES instance is cached per thread by key: alternating decryptors must each still get their own key.
        var first = new ObjectDecryptor([.. Enumerable.Repeat((byte)1, 32)], CryptMethod.Aes256, CryptMethod.Aes256, [], encryptMetadata: true);
        var second = new ObjectDecryptor([.. Enumerable.Repeat((byte)2, 32)], CryptMethod.Aes256, CryptMethod.Aes256, [], encryptMetadata: true);
        var third = new ObjectDecryptor([.. Enumerable.Repeat((byte)3, 16)], CryptMethod.Aes128, CryptMethod.Aes128, [], encryptMetadata: true);
        var plain = new PdfString(Encoding.Latin1.GetBytes("sixteen bytes!!!"), isHex: false);
        var id = new ObjectId(7, 0);
        var sealedBy = new[] { first, second, third }.Select(d => (PdfString)d.Encrypt(plain, id)).ToArray();

        Assert.Equal(48, sealedBy[0].Bytes.Length); // IV + data + a full padding block
        using var reference = System.Security.Cryptography.Aes.Create();
        reference.Key = [.. Enumerable.Repeat((byte)2, 32)];
        Assert.Equal(plain.Bytes, reference.DecryptCbc(sealedBy[1].Bytes[16..], sealedBy[1].Bytes[..16]));
        for (var round = 0; round < 2; round++)
        {
            Assert.Equal(plain.Bytes, ((PdfString)first.Decrypt(sealedBy[0], id)).Bytes);
            Assert.Equal(plain.Bytes, ((PdfString)second.Decrypt(sealedBy[1], id)).Bytes);
            Assert.Equal(plain.Bytes, ((PdfString)third.Decrypt(sealedBy[2], id)).Bytes);
        }
    }

    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name);

    private static string Encrypted(string name) => Fixture(Path.Combine("Encrypted", name + ".pdf"));
}
