// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Thor.Pdf.Document;
using Thor.Pdf.Model;

namespace Thor.Pdf.Tests.Writing;

/// <summary>
/// Linearized saves (ISO 32000-1, Annex F). qpdf --check-linearization finds no error in these files (checked by
/// hand: qpdf is not a dependency); here the dictionary, the sections and the hint stream are checked against the bytes.
/// </summary>
public sealed partial class LinearizeTests
{
    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name);

    [GeneratedRegex(@"^(\d+) 0 obj\n<</Linearized 1 /L +(\d+) /H \[ *(\d+) +(\d+)\] /O (\d+) /E +(\d+) /N (\d+) /T +(\d+)>>")]
    private static partial Regex LinearizationDictionary();

    private static byte[] Linearized(string fixture)
    {
        using var document = PdfDocument.Open(Fixture(fixture));
        using var output = new MemoryStream();
        document.Save(output, new PdfSaveOptions { Linearize = true });
        return output.ToArray();
    }

    [Theory]
    [InlineData("latex-fr.pdf")]
    [InlineData("latex-form.pdf")]
    [InlineData("edge-invoice.pdf")]
    public void ALinearizedFile_SaysWhereItsPartsAre(string fixture)
    {
        var file = Linearized(fixture);
        var text = Encoding.Latin1.GetString(file);
        var body = text[(text.IndexOf("\n%", StringComparison.Ordinal) + 1)..];
        body = body[(body.IndexOf('\n') + 1)..];
        var match = LinearizationDictionary().Match(body);
        Assert.True(match.Success, body[..Math.Min(200, body.Length)]);
        long Value(int group) => long.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture);

        Assert.True(text.IndexOf("/Linearized", StringComparison.Ordinal) < 1024);
        Assert.Equal(file.Length, Value(2));
        Assert.Matches(@"^\d+ 0 obj\n<</S \d+", text.Substring((int)Value(3), (int)Value(4))); // The hint stream is at /H.
        Assert.EndsWith("endobj\n", text.Substring((int)Value(3), (int)Value(4)), StringComparison.Ordinal);
        Assert.True(Value(6) < Value(8), "the first page ends before the main cross-reference section");
        Assert.StartsWith("0000000000 65535 f", text[(int)Value(8)..], StringComparison.Ordinal);

        using var original = PdfDocument.Open(Fixture(fixture));
        using var reread = PdfDocument.Open(file);
        Assert.Equal(original.Pages.Count, (int)Value(7));
        Assert.Equal(reread.PageObjectNumbers()[0], (int)Value(5));
        Assert.Equal(original.ExtractText(), reread.ExtractText());
        Assert.Equal(original.Form.Fields.Count, reread.Form.Fields.Count);
        Assert.False(reread.WasRepaired);
    }

    [Fact]
    public void Linearize_RefusesIncrementalAndEncryptedSaves()
    {
        using var document = PdfDocument.Open(Fixture("latex-fr.pdf"));
        using var output = new MemoryStream();
        Assert.Throws<ArgumentException>(() => document.Save(output, new PdfSaveOptions { Linearize = true, Incremental = true }));
        Assert.Throws<ArgumentException>(() => document.Save(output, new PdfSaveOptions { Linearize = true, Encryption = new PdfEncryption("u", "o") }));
        using var encrypted = PdfDocument.Open(Fixture(Path.Combine("Encrypted", "aes-256-r6.pdf")));
        Assert.Throws<ArgumentException>(() => encrypted.Save(output, new PdfSaveOptions { Linearize = true }));
        encrypted.Save(output, new PdfSaveOptions { Linearize = true, RemoveEncryption = true });
    }
}
