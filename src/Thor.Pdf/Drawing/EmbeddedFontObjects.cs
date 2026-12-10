// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Thor.Pdf.Fonts;
using Thor.Pdf.Model;

namespace Thor.Pdf.Drawing;

/// <summary>
/// The objects of one <see cref="PdfEmbeddedFont"/> in one document: a Type 0 font (ISO 32000-1, 9.7.6) whose CIDs are
/// the font's glyph ids, its CIDFont (mapping CIDs to the glyph ids of a subset) with <c>/W</c>, font descriptor, font file and ToUnicode CMap (9.10.3). The glyphs drawn are
/// gathered while drawing, and the objects written from them when the document is saved, so that the subset holds
/// every glyph drawn so far. Used under the document's edit lock.
/// </summary>
internal sealed class EmbeddedFontObjects(PdfEmbeddedFont font, PdfReference reference)
{
    // Keyed by code: the glyph id, or the CID of a CID-keyed CFF font.
    private readonly SortedDictionary<int, (int Glyph, string Text)> _used = [];
    private readonly SortedSet<int> _upright = [];
    private PdfReference? _vertical;
    private PdfReference[]? _parts;
    private PdfReference? _cidToGid;
    private bool _changed;

    /// <summary>The Type 0 font dictionary, which the pages' resources name.</summary>
    public PdfReference Reference { get; } = reference;

    /// <summary>The Identity-V Type 0 font, sharing the CIDFont, added on first use.</summary>
    public PdfReference VerticalReference(Document.PdfDocument document) => _vertical ??= document.AddObject(PdfNull.Instance);

    /// <summary>
    /// Notes the glyphs of <paramref name="text"/>, which the font shows, each with the first character drawn with it;
    /// also as drawn upright when <paramref name="vertical"/>.
    /// </summary>
    public void Use(string text, bool vertical = false)
    {
        foreach (var shaped in font.Shape(text, features: !vertical))
        {
            var code = font.Code(shaped.Glyph);
            // The characters are cut out of the text only for a glyph not drawn before; a ligature's are all of its.
            if (!_used.ContainsKey(code))
            {
                _used.Add(code, (shaped.Glyph, text.Substring(shaped.Start, shaped.Length)));
                _changed = true;
            }

            _changed |= vertical && _upright.Add(code);
        }
    }

    /// <summary>Writes the objects into <paramref name="document"/> when glyphs were drawn since the last write.</summary>
    public void Write(Document.PdfDocument document)
    {
        if (!_changed)
        {
            return;
        }

        var parts = _parts ??= [.. Enumerable.Range(0, 4).Select(_ => document.AddObject(PdfNull.Instance))];
        var (descendant, descriptor, file, toUnicode) = (parts[0], parts[1], parts[2], parts[3]);
        var kept = font.CanSubset ? TrueTypeSubset.Closure(font.Data, _used.Values.Select(used => used.Glyph)) : null;
        var data = kept is null ? font.Data.ToArray() : TrueTypeSubset.Write(font.Data, kept);

        // Only a subset takes a tag (9.6.4): six capital letters, here drawn from the glyphs it holds.
        var name = kept is null ? font.Name : $"{Tag(kept)}+{font.Name}";

        var fontFile = new PdfStream();
        fontFile.SetData(data, document.CompressionLevel);
        if (font.IsCff)
        {
            fontFile.Dictionary["Subtype"] = new PdfName("OpenType");
        }
        else
        {
            fontFile.Dictionary["Length1"] = new PdfNumber(data.Length);
        }

        document.SetObject(file, fontFile);
        document.SetObject(descriptor, Descriptor(name, file));
        var cidFont = new PdfDictionary
        {
            ["Type"] = new PdfName("Font"),
            ["Subtype"] = new PdfName(font.IsCff ? "CIDFontType0" : "CIDFontType2"),
            ["BaseFont"] = new PdfName(name),
            ["CIDSystemInfo"] = new PdfDictionary
            {
                ["Registry"] = new PdfString("Adobe"),
                ["Ordering"] = new PdfString("Identity"),
                ["Supplement"] = new PdfNumber(0),
            },
            ["FontDescriptor"] = descriptor,
            ["W"] = Widths(),
        };
        if (_upright.Count > 0)
        {
            // Read only through the Identity-V font: each upright glyph's advance and vertical origin (9.7.4.3).
            cidFont["DW2"] = new PdfArray([Number(font.VerticalOrigin(0)), new PdfNumber(-1000)]);
            cidFont["W2"] = VerticalMetrics();
        }
        if (kept is not null)
        {
            var map = new PdfStream();
            map.SetData(TrueTypeSubset.CidToGidMap(kept), document.CompressionLevel);
            _cidToGid ??= document.AddObject(PdfNull.Instance);
            document.SetObject(_cidToGid, map);
            cidFont["CIDToGIDMap"] = _cidToGid;
        }
        else if (!font.IsCff)
        {
            cidFont["CIDToGIDMap"] = new PdfName("Identity");
        }

        document.SetObject(descendant, cidFont);
        var cmap = new PdfStream();
        cmap.SetData(Encoding.ASCII.GetBytes(ToUnicode()), document.CompressionLevel);
        document.SetObject(toUnicode, cmap);
        document.SetObject(Reference, new PdfDictionary
        {
            ["Type"] = new PdfName("Font"),
            ["Subtype"] = new PdfName("Type0"),
            ["BaseFont"] = new PdfName(name),
            ["Encoding"] = new PdfName("Identity-H"),
            ["DescendantFonts"] = new PdfArray([descendant]),
            ["ToUnicode"] = toUnicode,
        });
        if (_vertical is not null)
        {
            document.SetObject(_vertical, new PdfDictionary
            {
                ["Type"] = new PdfName("Font"),
                ["Subtype"] = new PdfName("Type0"),
                ["BaseFont"] = new PdfName(name),
                ["Encoding"] = new PdfName("Identity-V"),
                ["DescendantFonts"] = new PdfArray([descendant]),
                ["ToUnicode"] = toUnicode,
            });
        }

        _changed = false; // Only now: a write that failed is tried again by the next save.
    }

    /// <summary>Whether object <paramref name="number"/> is one of these objects.</summary>
    public bool Owns(int number) =>
        Reference.Number == number || _vertical?.Number == number || _cidToGid?.Number == number || (_parts?.Any(part => part.Number == number) ?? false);

    /// <summary>Six capital letters naming a subset, drawn from the font and the glyphs it holds.</summary>
    private string Tag(IEnumerable<int> glyphs)
    {
        var hash = SHA256.HashData([.. font.Hash, .. Encoding.ASCII.GetBytes(string.Join(',', glyphs))]);
        return string.Create(6, hash, (letters, bytes) =>
        {
            for (var i = 0; i < letters.Length; i++)
            {
                letters[i] = (char)('A' + (bytes[i] % 26));
            }
        });
    }

    private PdfDictionary Descriptor(string name, PdfReference file)
    {
        // Flags (9.8.2): symbolic, since glyphs are chosen by id and not by a standard character set; fixed pitch; italic.
        var flags = 4 | (font.IsFixedPitch ? 1 : 0) | (font.ItalicAngle != 0 ? 64 : 0);
        return new PdfDictionary
        {
            ["Type"] = new PdfName("FontDescriptor"),
            ["FontName"] = new PdfName(name),
            ["Flags"] = new PdfNumber(flags),
            ["FontBBox"] = new PdfArray(font.Box.Select(Number)),
            ["ItalicAngle"] = Number(font.ItalicAngle),
            ["Ascent"] = Number(font.Ascent),
            ["Descent"] = Number(font.Descent),
            ["CapHeight"] = Number(font.CapHeight),
            // shortcut: StemV is required but no font table gives it; 80 is a regular weight's, measure the stems if a reader needs it.
            ["StemV"] = new PdfNumber(80),
            [font.IsCff ? "FontFile3" : "FontFile2"] = file,
        };
    }

    /// <summary>The widths of the glyphs drawn, one <c>c [w1 w2 …]</c> group per run of consecutive glyph ids.</summary>
    private PdfArray Widths()
    {
        var widths = new PdfArray();
        PdfArray? run = null;
        var next = -1;
        foreach (var glyph in _used.Keys)
        {
            if (glyph != next)
            {
                run = [];
                widths.Add(new PdfNumber(glyph));
                widths.Add(run);
            }

            run!.Add(Number(font.Width(_used[glyph].Glyph)));
            next = glyph + 1;
        }

        return widths;
    }

    /// <summary>The vertical metrics of the glyphs drawn upright: <c>c [-advance originX originY]</c> each.</summary>
    private PdfArray VerticalMetrics()
    {
        var metrics = new PdfArray();
        foreach (var code in _upright)
        {
            var glyph = _used[code].Glyph;
            metrics.Add(new PdfNumber(code));
            metrics.Add(new PdfArray([Number(-font.Height(glyph)), Number(font.Width(glyph) / 2), Number(font.VerticalOrigin(glyph))]));
        }

        return metrics;
    }

    private string ToUnicode()
    {
        var cmap = new StringBuilder(
            "/CIDInit /ProcSet findresource begin\n12 dict begin\nbegincmap\n" +
            "/CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def\n" +
            "/CMapName /Adobe-Identity-UCS def\n/CMapType 2 def\n" +
            "1 begincodespacerange\n<0000> <FFFF>\nendcodespacerange\n");
        foreach (var block in _used.Chunk(100))
        {
            cmap.Append(CultureInfo.InvariantCulture, $"{block.Length} beginbfchar\n");
            foreach (var (glyph, (_, text)) in block)
            {
                cmap.Append(CultureInfo.InvariantCulture, $"<{glyph:X4}> <{Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(text))}>\n");
            }

            cmap.Append("endbfchar\n");
        }

        cmap.Append("endcmap\nCMapName currentdict /CMap defineresource pop\nend\nend\n");
        return cmap.ToString();
    }

    private static PdfNumber Number(double value) =>
        value == Math.Round(value) ? new PdfNumber((long)value) : new PdfNumber(Math.Round(value, 4));
}
