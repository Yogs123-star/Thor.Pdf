// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Text;
using Thor.Pdf.Document;
using Thor.Pdf.Model;

namespace Thor.Pdf.Tests.Writing;

/// <summary><see cref="PdfSaveOptions.CompressStreams"/> compresses what a file stored without a filter.</summary>
public sealed class CompressStreamsTests
{
    private static byte[] Save(PdfDocument document, PdfSaveOptions? options = null)
    {
        using var output = new MemoryStream();
        document.Save(output, options);
        return output.ToArray();
    }

    /// <summary>A file with a large stream and an XMP packet, both stored without a filter.</summary>
    private static (byte[] File, int Stream) Uncompressed()
    {
        using var document = PdfDocument.Create();
        document.AddBlankPage(595, 842);
        var stream = new PdfStream();
        stream.SetData(Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("0 0 m 100 100 l S\n", 2000))), compress: false);
        var reference = document.AddObject(stream);
        document.Catalog["Compat"] = reference;
        document.SetXmpMetadata(Encoding.UTF8.GetBytes("<?xpacket begin=\"\"?><x:xmpmeta xmlns:x=\"adobe:ns:meta/\"><rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\"/></x:xmpmeta><?xpacket end=\"w\"?>"));
        return (Save(document), reference.Number);
    }

    [Fact]
    public void StreamsWithoutAFilter_AreCompressed_TheirContentKept()
    {
        var (file, _) = Uncompressed();
        using var opened = PdfDocument.Open(file);
        var compressed = Save(opened, new PdfSaveOptions { CompressStreams = true });

        Assert.True(compressed.Length < file.Length / 4, $"{compressed.Length} bytes for {file.Length}");
        using var reread = PdfDocument.Open(compressed);
        var stream = Assert.IsType<PdfStream>(reread.Resolve(reread.Catalog["Compat"]));
        Assert.Equal("FlateDecode", Assert.IsType<PdfName>(stream.Dictionary["Filter"]).Value);
        Assert.StartsWith("0 0 m 100 100 l S\n", Encoding.ASCII.GetString(stream.GetData()), StringComparison.Ordinal);

        var metadata = Assert.IsType<PdfStream>(reread.Resolve(reread.Catalog["Metadata"]));
        Assert.False(metadata.Dictionary.ContainsKey("Filter"));
    }

    [Fact]
    public void WithoutTheOption_StreamsKeepTheirBytes()
    {
        var (file, _) = Uncompressed();
        using var opened = PdfDocument.Open(file);
        using var reread = PdfDocument.Open(Save(opened));
        var stream = Assert.IsType<PdfStream>(reread.Resolve(reread.Catalog["Compat"]));
        Assert.False(stream.Dictionary.ContainsKey("Filter"));
    }

    [Fact]
    public void AnEncryptedFile_IsCompressedThenEncrypted()
    {
        var (file, _) = Uncompressed();
        using var opened = PdfDocument.Open(file);
        var encrypted = Save(opened, new PdfSaveOptions { CompressStreams = true, Encryption = new PdfEncryption("u", "o") });
        using var reread = PdfDocument.Open(encrypted, new PdfOpenOptions { Password = "u" });
        var stream = Assert.IsType<PdfStream>(reread.Resolve(reread.Catalog["Compat"]));
        Assert.StartsWith("0 0 m 100 100 l S\n", Encoding.ASCII.GetString(stream.GetData()), StringComparison.Ordinal);
        Assert.True(encrypted.Length < file.Length / 4);
    }
}
