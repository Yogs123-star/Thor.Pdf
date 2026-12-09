// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Thor.Pdf.Model;

namespace Thor.Pdf.Document;

public sealed partial class PdfDocument
{
    private static readonly XmpProperty PdfAPart = new(PdfAIdentification, "pdfaid", "part", XmpKind.Text);
    private static readonly XmpProperty PdfAConformance = new(PdfAIdentification, "pdfaid", "conformance", XmpKind.Text);

    private const string PdfAIdentification = "http://www.aiim.org/pdfa/ns/id/";

    private const string EmptyPacket =
        "<?xpacket begin=\"\uFEFF\" id=\"W5M0MpCehiHzreSzNTczkc9d\"?>\n"
        + "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"><rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\">"
        + "<rdf:Description rdf:about=\"\"/></rdf:RDF></x:xmpmeta>\n<?xpacket end=\"w\"?>";

    /// <summary>
    /// The standard this document is written to: <see cref="PdfConformance.None"/> unless it was created for one. Set
    /// once, before the document is returned, then never changed (read without a lock). Not read back from a file: a
    /// PDF/A file opened again is <see cref="PdfConformance.None"/>, and its edits are not checked.
    /// </summary>
    public PdfConformance Conformance { get; private set; }

    /// <summary>
    /// The most decimals a non-whole number keeps in what is drawn from now on (coordinates, sizes, colours, line
    /// widths), from 0 to 15: fewer decimals make smaller pages, at the cost of precision. Null, the default, keeps the
    /// shortest form that reads back as the same number. What was drawn before a change keeps its numbers.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is below 0 or above 15.</exception>
    public int? DrawingDecimals
    {
        get;
        set
        {
            if (value is < 0 or > 15)
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "Drawn numbers keep from 0 to 15 decimals.");
            }

            field = value;
        }
    }

    /// <summary>
    /// The Flate level of the streams this library compresses from now on: what is drawn (page content, fonts),
    /// redactions, and the object streams of a save with <see cref="PdfSaveOptions.ObjectStreams"/>.
    /// <see cref="System.IO.Compression.CompressionLevel.Optimal"/>, the default, balances size and time;
    /// <see cref="System.IO.Compression.CompressionLevel.Fastest"/> writes faster and larger,
    /// <see cref="System.IO.Compression.CompressionLevel.SmallestSize"/> smaller and slower. Streams compressed before a change,
    /// those of the opened file, and the samples of a PNG image (compressed when it is loaded) keep their bytes.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a defined level.</exception>
    public System.IO.Compression.CompressionLevel CompressionLevel
    {
        get;
        set
        {
            if (!Enum.IsDefined(value))
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "Unknown compression level.");
            }

            field = value;
        }
    } = System.IO.Compression.CompressionLevel.Optimal;

    /// <summary>
    /// Creates an empty document, as <see cref="Create()"/> does, written to <paramref name="conformance"/>. For
    /// <see cref="PdfConformance.PdfA2b"/> and <see cref="PdfConformance.PdfA3b"/>: an XMP packet with the PDF/A identification (kept by
    /// <see cref="SetXmpMetadata"/>, and filled by <see cref="Info"/>), and an sRGB output intent. Drawing then refuses
    /// what PDF/A-2b forbids: the standard fonts, which are not embedded (use a <see cref="Drawing.PdfEmbeddedFont"/>,
    /// also to fill or create form fields with a value), and CMYK colours and images, which an sRGB output intent cannot
    /// render. Not checked: pages copied in from another document and objects added by hand. Form fields that are kept
    /// (not flattened) still name Helvetica in their default appearance (<c>/DA</c>, <c>/DR</c>), which a viewer uses
    /// while the field is edited: nothing is drawn with it, which is what veraPDF checks, but a stricter preflight may
    /// object; flatten the form to be free of it.
    /// </summary>
    /// <param name="conformance">The standard.</param>
    /// <returns>The new document.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="conformance"/> is unknown.</exception>
    public static PdfDocument Create(PdfConformance conformance)
    {
        if (!Enum.IsDefined(conformance))
        {
            throw new ArgumentOutOfRangeException(nameof(conformance), conformance, "Unknown conformance.");
        }

        var document = Create();
        if (conformance != PdfConformance.None)
        {
            document.Conformance = conformance;
            document.SetXmpMetadata(System.Text.Encoding.UTF8.GetBytes(EmptyPacket));
            document.Catalog["OutputIntents"] = new PdfArray([document.AddObject(OutputIntent(document))]);
        }

        return document;
    }

    /// <summary>The sRGB output intent of PDF/A (ISO 19005-2, 6.2.3), with its profile.</summary>
    private static PdfDictionary OutputIntent(PdfDocument document)
    {
        var profile = new PdfStream();
        profile.Dictionary["N"] = new PdfNumber(3);
        profile.SetData(SrgbProfile.Bytes);
        return new PdfDictionary
        {
            ["Type"] = new PdfName("OutputIntent"),
            ["S"] = new PdfName("GTS_PDFA1"),
            ["OutputConditionIdentifier"] = new PdfString("sRGB IEC61966-2.1"),
            ["Info"] = new PdfString("sRGB IEC61966-2.1"),
            ["DestOutputProfile"] = document.AddObject(profile),
        };
    }

    /// <summary>The packet with the PDF/A identification written in, for a PDF/A document; else as it is.</summary>
    private byte[] WithIdentification(byte[] packet)
    {
        if (Conformance == PdfConformance.None)
        {
            return packet;
        }

        var xmp = XmpPacket.Load(packet)!;
        if (!XmpPacket.Write(xmp, PdfAPart, Conformance == PdfConformance.PdfA3b ? "3" : "2") || !XmpPacket.Write(xmp, PdfAConformance, "B"))
        {
            throw new ArgumentException("A PDF/A document needs an XMP packet with an rdf:RDF element, to hold its identification.", nameof(packet));
        }

        return XmpPacket.Save(xmp);
    }

    /// <summary>Throws when drawing with <paramref name="what"/> would break this document's conformance.</summary>
    internal void RequireAllowed(bool forbidden, string what, string paramName)
    {
        if (forbidden && Conformance != PdfConformance.None)
        {
            throw new ArgumentException($"This document is {(Conformance == PdfConformance.PdfA3b ? "PDF/A-3b" : "PDF/A-2b")}: {what}.", paramName);
        }
    }
}
