// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using System.Text;
using System.Xml.Linq;
using Thor.Pdf.Document;
using Thor.Pdf.Model;
using Thor.Pdf.Tests.TestSupport;

namespace Thor.Pdf.Tests.Writing;

/// <summary>The document information dictionary and the XMP packet, read and written through <see cref="PdfDocument.Info"/>.</summary>
public sealed class MetadataTests
{
    private const string Packet =
        "<?xpacket begin=\"﻿\" id=\"W5M0MpCehiHzreSzNTczkc9d\"?>\n"
        + "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"><rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\">\n"
        + "<rdf:Description rdf:about=\"\" xmlns:pdf=\"http://ns.adobe.com/pdf/1.3/\" pdf:Producer=\"Ancien producteur\"/>\n"
        + "<rdf:Description rdf:about=\"\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\"><dc:title><rdf:Alt>"
        + "<rdf:li xml:lang=\"x-default\">Titre XMP</rdf:li><rdf:li xml:lang=\"fr\">Titre français</rdf:li></rdf:Alt></dc:title>"
        + "<dc:creator><rdf:Seq><rdf:li>Ada</rdf:li><rdf:li>Alan</rdf:li></rdf:Seq></dc:creator></rdf:Description>\n"
        + "<rdf:Description rdf:about=\"\" xmlns:xmp=\"http://ns.adobe.com/xap/1.0/\"><xmp:CreateDate>2020-05-06T07:08:09+02:00</xmp:CreateDate></rdf:Description>\n"
        + "</rdf:RDF></x:xmpmeta>\n<?xpacket end=\"w\"?>";

    private static readonly XNamespace Rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
    private static readonly XNamespace Dc = "http://purl.org/dc/elements/1.1/";
    private static readonly XNamespace PdfNs = "http://ns.adobe.com/pdf/1.3/";
    private static readonly XNamespace Xmp = "http://ns.adobe.com/xap/1.0/";

    private static string Encrypted(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "Encrypted", name + ".pdf");

    /// <summary>A one-page document with an optional /Info body (or direct dictionary in the trailer) and XMP packet.</summary>
    private static byte[] Build(string? info = null, string? xmp = null, bool compressXmp = false, bool directInfo = false)
    {
        var builder = new TestPdfBuilder();
        var page = builder.Reserve();
        var pages = builder.Add($"<< /Type /Pages /Kids [{page} 0 R] /Count 1 >>");
        builder.Set(page, $"<< /Type /Page /Parent {pages} 0 R /MediaBox [0 0 200 200] >>");
        var metadata = xmp is null ? string.Empty
            : $" /Metadata {builder.AddStream(Encoding.UTF8.GetBytes(xmp), "/Type /Metadata /Subtype /XML", compressXmp)} 0 R";
        var root = builder.Add($"<< /Type /Catalog /Pages {pages} 0 R{metadata} >>");
        var infoEntry = info is null ? null : directInfo ? info : $"{builder.Add(info)} 0 R";
        var data = builder.Build(root);
        return infoEntry is null ? data
            : Encoding.Latin1.GetBytes(Encoding.Latin1.GetString(data).Replace("/Root", $"/Info {infoEntry} /Root", StringComparison.Ordinal));
    }

    private static byte[] Save(PdfDocument document)
    {
        using var output = new MemoryStream();
        document.Save(output);
        return output.ToArray();
    }

    private static XDocument XmpOf(PdfDocument document) => XDocument.Parse(Encoding.UTF8.GetString(document.GetXmpMetadata()!));

    [Fact]
    public void TheInfoEntries_AreRead()
    {
        using var document = PdfDocument.Open(Build(
            "<< /Title (Le titre) /Author <FEFF00C90064006F0075006100720064> /Subject (Sujet) /Keywords (a, b) /Creator (LaTeX) "
            + "/Producer (pdfTeX) /CreationDate (D:20201231235959+01'00') /ModDate (D:2021) >>"));
        var info = document.Info;
        Assert.Equal("Le titre", info.Title);
        Assert.Equal("Édouard", info.Author);
        Assert.Equal("Sujet", info.Subject);
        Assert.Equal("a, b", info.Keywords);
        Assert.Equal("LaTeX", info.Creator);
        Assert.Equal("pdfTeX", info.Producer);
        Assert.Equal(new DateTimeOffset(2020, 12, 31, 23, 59, 59, TimeSpan.FromHours(1)), info.CreationDate);
        Assert.Equal(new DateTimeOffset(2021, 1, 1, 0, 0, 0, TimeSpan.Zero), info.ModificationDate);
        Assert.Same(info, document.Info);
    }

    [Fact]
    public void AMissingInfoEntry_IsReadFromTheXmpPacket()
    {
        using var document = PdfDocument.Open(Build("<< /Title (Titre Info) >>", Packet));
        Assert.Equal("Titre Info", document.Info.Title);
        Assert.Equal("Ada, Alan", document.Info.Author);
        Assert.Equal("Ancien producteur", document.Info.Producer);
        Assert.Equal(new DateTimeOffset(2020, 5, 6, 7, 8, 9, TimeSpan.FromHours(2)), document.Info.CreationDate);
        Assert.Null(document.Info.Subject);
        Assert.Null(document.Info.ModificationDate);
    }

    [Fact]
    public void ADocumentWithoutMetadata_ReadsNullsAndSavesTheSameBytes()
    {
        var data = Build();
        using var untouched = PdfDocument.Open(data);
        using var read = PdfDocument.Open(data);
        Assert.Null(read.Info.Title);
        Assert.Null(read.Info.CreationDate);
        Assert.Null(read.GetXmpMetadata());
        Assert.Equal(Save(untouched), Save(read));
    }

    [Fact]
    public void ValuesSetOnANewDocument_GoToANewInfoDictionaryOnly()
    {
        using var document = PdfDocument.Create();
        document.Info.Title = "Rapport été";
        document.Info.Author = "Alex";
        document.Info.Keywords = "pdf; métadonnées";
        document.Info.Creator = "Tests";
        document.Info.Producer = "Thor.Pdf";
        document.Info.Subject = "Sujet";
        var saved = Save(document);
        Assert.Contains("/Info ", Encoding.Latin1.GetString(saved), StringComparison.Ordinal);

        using var reread = PdfDocument.Open(saved);
        Assert.Equal("Rapport été", reread.Info.Title);
        Assert.Equal("Alex", reread.Info.Author);
        Assert.Equal("pdf; métadonnées", reread.Info.Keywords);
        Assert.Equal("Tests", reread.Info.Creator);
        Assert.Equal("Thor.Pdf", reread.Info.Producer);
        Assert.Equal("Sujet", reread.Info.Subject);
        Assert.Null(reread.GetXmpMetadata());
    }

    [Fact]
    public void ValuesSet_AreWrittenToTheXmpPacketToo()
    {
        using var document = PdfDocument.Open(Build("<< /Producer (Ancien) >>", Packet));
        document.Info.Title = "Nouveau titre";
        document.Info.Author = "Grace";
        document.Info.Producer = "Thor.Pdf";
        document.Info.Keywords = "k1";
        document.Info.Subject = "Résumé";
        document.Info.Creator = "Outil";
        using var reread = PdfDocument.Open(Save(document));

        Assert.Equal("Nouveau titre", reread.Info.Title);
        Assert.Equal("Thor.Pdf", reread.Info.Producer);
        var xmp = XmpOf(reread);
        var items = xmp.Descendants(Dc + "title").Single().Descendants(Rdf + "li").ToList();
        Assert.Equal(["Nouveau titre", "Titre français"], items.Select(li => li.Value));
        Assert.Equal("Grace", xmp.Descendants(Dc + "creator").Single().Value);
        Assert.Equal("Résumé", xmp.Descendants(Dc + "description").Single().Value);
        Assert.Equal("k1", xmp.Descendants(PdfNs + "Keywords").Single().Value);
        Assert.Equal("Outil", xmp.Descendants(Xmp + "CreatorTool").Single().Value);
        Assert.Empty(xmp.Descendants().Attributes(PdfNs + "Producer"));
        Assert.Equal("Thor.Pdf", xmp.Descendants(PdfNs + "Producer").Single().Value);
        Assert.Equal(2, xmp.Nodes().OfType<XProcessingInstruction>().Count(pi => pi.Target == "xpacket"));
    }

    [Fact]
    public void ANullValue_RemovesTheEntryFromBoth()
    {
        using var document = PdfDocument.Open(Build("<< /Title (T) /Author (A) >>", Packet));
        document.Info.Title = null;
        document.Info.Author = null;
        document.Info.CreationDate = null;
        using var reread = PdfDocument.Open(Save(document));
        Assert.Null(reread.Info.Title);
        Assert.Null(reread.Info.Author);
        Assert.Null(reread.Info.CreationDate);
        Assert.Equal("Ancien producteur", reread.Info.Producer);
        Assert.Empty(XmpOf(reread).Descendants(Dc + "title"));
    }

    [Fact]
    public void Dates_AreWrittenToTheSecondInBothForms()
    {
        using var document = PdfDocument.Open(Build("<< >>", Packet));
        var date = new DateTimeOffset(2026, 11, 27, 15, 12, 47, 123, TimeSpan.FromHours(1));
        document.Info.ModificationDate = date;
        document.Info.CreationDate = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.FromHours(-5.5));
        var saved = Save(document);
        var text = Encoding.Latin1.GetString(saved);
        Assert.Contains("/ModDate (D:20261127151247+01'00')", text, StringComparison.Ordinal);
        Assert.Contains("/CreationDate (D:20260102030405-05'30')", text, StringComparison.Ordinal);

        using var reread = PdfDocument.Open(saved);
        Assert.Equal(date.AddMilliseconds(-123), reread.Info.ModificationDate);
        var xmp = XmpOf(reread);
        Assert.Equal("2026-11-27T15:12:47+01:00", xmp.Descendants(Xmp + "ModifyDate").Single().Value);
        Assert.Equal("2026-01-02T03:04:05-05:30", xmp.Descendants(Xmp + "CreateDate").Single().Value);
    }

    [Fact]
    public void ACompressedPacket_IsUpdatedAndStoredUncompressed()
    {
        using var document = PdfDocument.Open(Build(xmp: Packet, compressXmp: true));
        Assert.Equal("Titre XMP", document.Info.Title);
        document.Info.Title = "Clair";
        var saved = Save(document);
        Assert.Contains("Clair</rdf:li>", Encoding.UTF8.GetString(saved), StringComparison.Ordinal);
        using var reread = PdfDocument.Open(saved);
        Assert.Equal("Clair", reread.Info.Title);
    }

    [Fact]
    public void AMalformedPacket_IsLeftAsItIs()
    {
        const string broken = "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"><rdf:RDF>";
        using var document = PdfDocument.Open(Build(xmp: broken));
        Assert.Null(document.Info.Title);
        document.Info.Title = "Titre";
        using var reread = PdfDocument.Open(Save(document));
        Assert.Equal("Titre", reread.Info.Title);
        Assert.Equal(broken, Encoding.UTF8.GetString(reread.GetXmpMetadata()!));
    }

    [Fact]
    public void APacketWithADtd_IsNeitherReadNorAccepted()
    {
        const string withEntity = "<!DOCTYPE x [<!ENTITY e \"Titre DTD\">]><x:xmpmeta xmlns:x=\"adobe:ns:meta/\">"
            + "<rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\"><rdf:Description xmlns:dc=\"http://purl.org/dc/elements/1.1/\">"
            + "<dc:title>&e;</dc:title></rdf:Description></rdf:RDF></x:xmpmeta>";
        using var document = PdfDocument.Open(Build(xmp: withEntity));
        Assert.Null(document.Info.Title);
        Assert.Throws<ArgumentException>(() => document.SetXmpMetadata(Encoding.UTF8.GetBytes(withEntity)));
        Assert.Throws<ArgumentException>(() => document.SetXmpMetadata("<pas du xml"u8.ToArray()));
    }

    [Fact]
    public void APacketWithoutDescription_ReceivesOne()
    {
        const string empty = "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"><rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\"/></x:xmpmeta>";
        using var document = PdfDocument.Open(Build(xmp: empty));
        document.Info.Producer = "Thor.Pdf";
        var xmp = XmpOf(document);
        var description = xmp.Descendants(Rdf + "Description").Single();
        Assert.Equal(string.Empty, description.Attribute(Rdf + "about")?.Value);
        Assert.Equal("Thor.Pdf", description.Element(PdfNs + "Producer")?.Value);
    }

    [Fact]
    public void SetXmpMetadata_ReplacesOrRemovesTheStream()
    {
        using var document = PdfDocument.Open(Build(xmp: Packet));
        var replacement = Encoding.UTF8.GetBytes(Packet.Replace("Titre XMP", "Remplacé", StringComparison.Ordinal));
        document.SetXmpMetadata(replacement);
        Assert.Equal(replacement, document.GetXmpMetadata());
        var saved = Save(document);
        Assert.DoesNotContain("Titre XMP", Encoding.UTF8.GetString(saved), StringComparison.Ordinal);
        using (var reread = PdfDocument.Open(saved))
        {
            Assert.Equal("Remplacé", reread.Info.Title);
            var stream = (PdfStream)reread.Resolve(reread.Catalog["Metadata"]);
            Assert.Equal(new PdfName("Metadata"), stream.Dictionary["Type"]);
            Assert.Equal(new PdfName("XML"), stream.Dictionary["Subtype"]);
            Assert.Null(stream.Dictionary["Filter"]);
        }

        document.SetXmpMetadata(null);
        Assert.Null(document.GetXmpMetadata());
        using var removed = PdfDocument.Open(Save(document));
        Assert.Null(removed.GetXmpMetadata());
        Assert.Null(removed.Info.Title);
    }

    [Fact]
    public void ADirectInfoDictionaryInTheTrailer_IsReadAndEdited()
    {
        using var document = PdfDocument.Open(Build("<< /Title (Direct) >>", directInfo: true));
        Assert.Equal("Direct", document.Info.Title);
        document.Info.Author = "Moi";
        using var reread = PdfDocument.Open(Save(document));
        Assert.Equal("Direct", reread.Info.Title);
        Assert.Equal("Moi", reread.Info.Author);
    }

    [Fact]
    public void TheDictionary_KeepsOtherEntries()
    {
        using var document = PdfDocument.Create();
        document.Info.Dictionary["Trapped"] = new PdfName("False");
        document.Info.Dictionary["Service"] = new PdfString("Compta");
        using var reread = PdfDocument.Open(Save(document));
        Assert.Equal(new PdfName("False"), reread.Info.Dictionary["Trapped"]);
        Assert.Equal("Compta", ((PdfString)reread.Info.Dictionary["Service"]!).Text);
    }

    [Theory]
    [InlineData("rc4-128", null)]
    [InlineData("aes-256-r6", null)]
    [InlineData("aes-128-clear-metadata", null)]
    public void AnEncryptedDocument_KeepsItsMetadataEncryptedAsBefore(string name, string? password)
    {
        using var document = PdfDocument.Open(Encrypted(name), new PdfOpenOptions { Password = password });
        document.Info.Title = "Titre secret";
        document.SetXmpMetadata(Encoding.UTF8.GetBytes(Packet));
        var saved = Save(document);
        var text = Encoding.Latin1.GetString(saved);
        Assert.DoesNotContain("Titre secret", text, StringComparison.Ordinal);

        // /EncryptMetadata false leaves the metadata stream in clear (7.6.1, 7.6.5).
        Assert.Equal(name == "aes-128-clear-metadata", text.Contains("Titre XMP", StringComparison.Ordinal));
        using var reread = PdfDocument.Open(saved, new PdfOpenOptions { Password = password });
        Assert.Equal("Titre secret", reread.Info.Title);
        Assert.Equal("Ada, Alan", reread.Info.Author);
    }

    [Fact]
    public void ACharacterXmlCannotHold_StaysInInfoAndIsLeftOutOfTheXmpPacket()
    {
        using var document = PdfDocument.Open(Build(xmp: Packet));
        document.Info.Title = "a\u0001b\uD800c";
        using var reread = PdfDocument.Open(Save(document));
        Assert.StartsWith("a\u0001b", reread.Info.Title, StringComparison.Ordinal);
        Assert.Equal("abc", XmpOf(reread).Descendants(Dc + "title").Single().Descendants(Rdf + "li").First().Value);
    }

    [Fact]
    public void AnAttributeTitleAndAnAlternativeWithoutDefault_AreReadAndReplaced()
    {
        const string packet = "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"><rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\">"
            + "<rdf:Description rdf:about=\"\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\" dc:creator=\"Attribut\">"
            + "<dc:title><rdf:Alt><rdf:li xml:lang=\"de\">Titel</rdf:li></rdf:Alt></dc:title></rdf:Description>"
            + "<rdf:Description rdf:about=\"\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\"><dc:title>Doublon</dc:title></rdf:Description>"
            + "</rdf:RDF></x:xmpmeta>";
        using var document = PdfDocument.Open(Build(xmp: packet));
        Assert.Equal("Attribut", document.Info.Author);
        Assert.Equal("Titel", document.Info.Title);
        document.Info.Title = "Titre";
        document.Info.Author = "Élément";
        var xmp = XmpOf(document);
        var title = xmp.Descendants(Dc + "title").Single();
        Assert.Equal(["x-default", "de"], title.Descendants(Rdf + "li").Select(li => (string?)li.Attribute(XNamespace.Xml + "lang")));
        Assert.Equal("Titre", document.Info.Title);
        Assert.Empty(xmp.Descendants().Attributes(Dc + "creator"));
        Assert.Equal("Élément", document.Info.Author);
    }

    [Fact]
    public void APrefixBoundToAnotherNamespace_IsNotReused()
    {
        const string packet = "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"><rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\">"
            + "<rdf:Description rdf:about=\"\" xmlns:pdf=\"urn:autre\"><pdf:Producer>Autre</pdf:Producer></rdf:Description></rdf:RDF></x:xmpmeta>";
        using var document = PdfDocument.Open(Build(xmp: packet));
        Assert.Null(document.Info.Producer);
        document.Info.Producer = "Thor.Pdf";
        var text = Encoding.UTF8.GetString(document.GetXmpMetadata()!);
        Assert.Contains("xmlns:pdf1=\"http://ns.adobe.com/pdf/1.3/\"", text, StringComparison.Ordinal);
        Assert.Contains("<pdf:Producer>Autre</pdf:Producer>", text, StringComparison.Ordinal);
        Assert.Equal("Thor.Pdf", document.Info.Producer);
    }

    [Fact]
    public void AnInfoThatIsNoDictionaryAndAMetadataThatIsNoStream_AreReplacedOrIgnored()
    {
        var builder = new TestPdfBuilder();
        var page = builder.Reserve();
        var pages = builder.Add($"<< /Type /Pages /Kids [{page} 0 R] /Count 1 >>");
        builder.Set(page, $"<< /Type /Page /Parent {pages} 0 R /MediaBox [0 0 200 200] >>");
        var notStream = builder.Add("(pas un flux)");
        var root = builder.Add($"<< /Type /Catalog /Pages {pages} 0 R /Metadata {notStream} 0 R >>");
        var info = builder.Add("[1 2 3]");
        var data = Encoding.Latin1.GetString(builder.Build(root)).Replace("/Root", $"/Info {info} 0 R /Root", StringComparison.Ordinal);
        using var document = PdfDocument.Open(Encoding.Latin1.GetBytes(data));
        Assert.Null(document.Info.Title);
        Assert.Null(document.GetXmpMetadata());
        document.Info.Title = "Titre";
        using var reread = PdfDocument.Open(Save(document));
        Assert.Equal("Titre", reread.Info.Title);
    }

    [Theory]
    [InlineData("2020", "2020-01-01T00:00:00+00:00")]
    [InlineData("2020-05", "2020-05-01T00:00:00+00:00")]
    [InlineData("2020-05-06T07:08", "2020-05-06T07:08:00+00:00")]
    [InlineData("2020-05-06T07:08:09.25Z", "2020-05-06T07:08:09.25+00:00")]
    public void PartialXmpDates_AreRead(string text, string expected)
    {
        var packet = Packet.Replace("2020-05-06T07:08:09+02:00", text, StringComparison.Ordinal);
        using var document = PdfDocument.Open(Build(xmp: packet));
        Assert.Equal(DateTimeOffset.Parse(expected, CultureInfo.InvariantCulture), document.Info.CreationDate);
    }

    [Fact]
    public void ABadInfoDate_FallsBackToTheXmpDate()
    {
        using var document = PdfDocument.Open(Build("<< /CreationDate (D:00000000000000) >>", Packet));
        Assert.Equal(new DateTimeOffset(2020, 5, 6, 7, 8, 9, TimeSpan.FromHours(2)), document.Info.CreationDate);
    }

    [Theory]
    [InlineData("D:20201231235959+01'00'", "2020-12-31T23:59:59+01:00")]
    [InlineData("D:20201231235959-08'30", "2020-12-31T23:59:59-08:30")]
    [InlineData("D:20201231235959Z", "2020-12-31T23:59:59+00:00")]
    [InlineData("D:20201231235959Z00'00'", "2020-12-31T23:59:59+00:00")]
    [InlineData("20201231", "2020-12-31T00:00:00+00:00")]
    [InlineData("D:2020", "2020-01-01T00:00:00+00:00")]
    [InlineData(" D:202002291200 ", "2020-02-29T12:00:00+00:00")]
    [InlineData("D:2020123123+05", "2020-12-31T23:00:00+05:00")]
    [InlineData("D:20201231235959+05:30", "2020-12-31T23:59:59+05:30")]
    [InlineData("D:99991231235959+01'00'", "9999-12-31T23:59:59+01:00")]
    public void PdfDates_AreRead(string text, string expected) =>
        Assert.Equal(DateTimeOffset.Parse(expected, CultureInfo.InvariantCulture), PdfDate.Parse(text));

    [Theory]
    [InlineData("")]
    [InlineData("D:")]
    [InlineData("D:20x0")]
    [InlineData("D:20201301")]
    [InlineData("D:20210229")]
    [InlineData("D:20201231250000")]
    [InlineData("D:20201231235959+15'00'")]
    [InlineData("D:20201231235959+")]
    [InlineData("lundi")]
    [InlineData("D:0000")]
    [InlineData("D:00000000000000")]
    [InlineData("D:00010101000000+14'00'")]
    [InlineData("D:99991231235959-01'00'")]
    [InlineData("2020-01-15T10:00:00")]
    [InlineData("D:20201231235959 du soir")]
    public void TextThatIsNoDate_ReadsAsNull(string text) => Assert.Null(PdfDate.Parse(text));

    [Fact]
    public void PdfDates_AreWrittenWithTheirOffset()
    {
        Assert.Equal("D:20261127151247Z", PdfDate.Format(new DateTimeOffset(2026, 11, 27, 15, 12, 47, TimeSpan.Zero)));
        Assert.Equal("D:20261127151247+01'00'", PdfDate.Format(new DateTimeOffset(2026, 11, 27, 15, 12, 47, TimeSpan.FromHours(1))));
        Assert.Equal("D:20261127151247-09'30'", PdfDate.Format(new DateTimeOffset(2026, 11, 27, 15, 12, 47, TimeSpan.FromHours(-9.5))));
    }
}
