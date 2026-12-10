// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Thor.Pdf.Drawing;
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
    /// The standard this document is written to: the one it was created for, or for an opened file the PDF/A-2 or
    /// PDF/A-3 level B or U its XMP packet declares (<c>pdfaid:part</c> and <c>pdfaid:conformance</c>), read on first
    /// use, its output intent taken as the intent of what is drawn; <see cref="PdfConformance.None"/> otherwise,
    /// level A and PDF/A-1 included, whose edits are not checked. An opened PDF/A file is not checked as a whole: only
    /// what is drawn, attached or saved from then on is.
    /// </summary>
    public PdfConformance Conformance
    {
        get
        {
            if (!_conformanceKnown)
            {
                lock (_editsSync)
                {
                    if (!_conformanceKnown)
                    {
                        _conformance = ReadConformance();
                        _conformanceKnown = true;
                    }
                }
            }

            return _conformance;
        }
    }

    private PdfConformance _conformance;
    private volatile bool _conformanceKnown;

    /// <summary>Whether this document is PDF/A-3, which may embed files of any type.</summary>
    private bool IsPdfA3 => Conformance is PdfConformance.PdfA3b or PdfConformance.PdfA3u;

    private string ConformanceName => Conformance switch
    {
        PdfConformance.PdfA2u => "PDF/A-2u",
        PdfConformance.PdfA3b => "PDF/A-3b",
        PdfConformance.PdfA3u => "PDF/A-3u",
        _ => "PDF/A-2b",
    };

    /// <summary>The colour space of the PDF/A output intent: RGB (sRGB, the default), CMYK or gray.</summary>
    private PdfColorSpace _intentSpace = PdfColorSpace.Rgb;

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
    public static PdfDocument Create(PdfConformance conformance) => Create(conformance, SrgbProfile.Bytes, "sRGB IEC61966-2.1");

    /// <summary>
    /// Creates a PDF/A document, as <see cref="Create(PdfConformance)"/> does, under the output intent of an ICC
    /// profile: for print, a CMYK profile such as Coated FOGRA39, under which CMYK colours and images are drawn and RGB
    /// ones refused; or a gray one, which refuses both. Gray is drawn under every intent.
    /// </summary>
    /// <param name="conformance">The standard, other than <see cref="PdfConformance.None"/>.</param>
    /// <param name="iccProfile">An ICC output profile (version 2 or 4) of a CMYK, RGB or gray device; its bytes are copied.</param>
    /// <param name="outputCondition">The identifier of the printing condition, such as <c>FOGRA39</c> or <c>sRGB IEC61966-2.1</c>.</param>
    /// <returns>The new document.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="conformance"/> is unknown or <see cref="PdfConformance.None"/>.</exception>
    /// <exception cref="ArgumentException">The profile is not an ICC profile of a CMYK, RGB or gray device, or the condition is empty.</exception>
    public static PdfDocument Create(PdfConformance conformance, ReadOnlySpan<byte> iccProfile, string outputCondition)
    {
        if (!Enum.IsDefined(conformance))
        {
            throw new ArgumentOutOfRangeException(nameof(conformance), conformance, "Unknown conformance.");
        }

        if (conformance == PdfConformance.None)
        {
            return Create();
        }

        ArgumentException.ThrowIfNullOrEmpty(outputCondition);
        var space = iccProfile.Length < 128 || !iccProfile[36..40].SequenceEqual("acsp"u8) ? (PdfColorSpace?)null : iccProfile[16..20] switch
        {
            var s when s.SequenceEqual("CMYK"u8) => PdfColorSpace.Cmyk,
            var s when s.SequenceEqual("RGB "u8) => PdfColorSpace.Rgb,
            var s when s.SequenceEqual("GRAY"u8) => PdfColorSpace.Gray,
            _ => null,
        };
        if (space is null)
        {
            throw new ArgumentException("The output intent needs an ICC profile of a CMYK, RGB or gray device.", nameof(iccProfile));
        }

        var document = Create();
        document._conformance = conformance;
        document._conformanceKnown = true;
        document._intentSpace = space.Value;
        document.SetXmpMetadata(System.Text.Encoding.UTF8.GetBytes(EmptyPacket));
        var profile = new PdfStream();
        profile.Dictionary["N"] = new PdfNumber(space switch { PdfColorSpace.Cmyk => 4, PdfColorSpace.Gray => 1, _ => 3 });
        profile.SetData(iccProfile);
        var intent = new PdfDictionary
        {
            ["Type"] = new PdfName("OutputIntent"),
            ["S"] = new PdfName("GTS_PDFA1"),
            ["OutputConditionIdentifier"] = new PdfString(outputCondition),
            ["Info"] = new PdfString(outputCondition),
            ["DestOutputProfile"] = document.AddObject(profile),
        };
        document.Catalog["OutputIntents"] = new PdfArray([document.AddObject(intent)]);
        return document;
    }

    /// <summary>
    /// Throws when a colour of <paramref name="space"/> breaks this PDF/A document's output intent (ISO 19005-2, 6.2.4.3):
    /// device colours of another kind than the intent's, gray aside.
    /// </summary>
    internal void RequireColor(PdfColorSpace space, string paramName)
    {
        if (Conformance != PdfConformance.None && space != PdfColorSpace.Gray && space != _intentSpace)
        {
            RequireAllowed(true, $"a {(space == PdfColorSpace.Cmyk ? "CMYK" : "RGB")} colour cannot be drawn under its {(_intentSpace switch { PdfColorSpace.Cmyk => "CMYK", PdfColorSpace.Gray => "gray", _ => "sRGB" })} output intent", paramName);
        }
    }

    /// <summary>The packet with the PDF/A identification written in, for a PDF/A document; else as it is.</summary>
    private byte[] WithIdentification(byte[] packet)
    {
        if (Conformance == PdfConformance.None)
        {
            return packet;
        }

        var xmp = XmpPacket.Load(packet)!;
        var level = Conformance is PdfConformance.PdfA2u or PdfConformance.PdfA3u ? "U" : "B";
        if (!XmpPacket.Write(xmp, PdfAPart, IsPdfA3 ? "3" : "2") || !XmpPacket.Write(xmp, PdfAConformance, level))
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
            throw new ArgumentException($"This document is {ConformanceName}: {what}.", paramName);
        }
    }

    /// <summary>
    /// The PDF/A-2 or PDF/A-3 level B or U the XMP packet of the catalog declares, with the colour space of its PDF/A
    /// output intent put in <see cref="_intentSpace"/>; <see cref="PdfConformance.None"/> for anything else, or a packet
    /// that cannot be read.
    /// </summary>
    private PdfConformance ReadConformance()
    {
        try
        {
            if (GetXmpMetadata() is not { } packet || XmpPacket.Load(packet) is not { } xmp)
            {
                return PdfConformance.None;
            }

            var conformance = (XmpPacket.Read(xmp, PdfAPart)?.Trim(), XmpPacket.Read(xmp, PdfAConformance)?.Trim().ToUpperInvariant()) switch
            {
                ("2", "B") => PdfConformance.PdfA2b,
                ("2", "U") => PdfConformance.PdfA2u,
                ("3", "B") => PdfConformance.PdfA3b,
                ("3", "U") => PdfConformance.PdfA3u,
                _ => PdfConformance.None,
            };
            if (conformance != PdfConformance.None && Resolve(Catalog["OutputIntents"]) is PdfArray intents)
            {
                foreach (var entry in intents)
                {
                    if (Resolve(entry) is PdfDictionary intent && Resolve(intent["S"]) is PdfName { Value: "GTS_PDFA1" }
                        && Resolve(intent["DestOutputProfile"]) is PdfStream profile)
                    {
                        _intentSpace = Resolve(profile.Dictionary["N"]) is PdfNumber n ? n.Value switch { 4 => PdfColorSpace.Cmyk, 1 => PdfColorSpace.Gray, _ => PdfColorSpace.Rgb } : PdfColorSpace.Rgb;
                        break;
                    }
                }
            }

            return conformance;
        }
        catch (PdfException)
        {
            return PdfConformance.None; // A metadata stream that cannot be decoded declares nothing.
        }
    }
}
