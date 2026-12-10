// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using System.Text;
using Thor.Pdf.Fonts;
using static Thor.Pdf.Fonts.TrueTypeCmap;

namespace Thor.Pdf.Drawing;

/// <summary>
/// A TrueType or OpenType font, embedded in the documents it draws in (ISO 32000-1, 9.7 and 9.9) as a composite font
/// with <c>Identity-H</c> encoding, so that any character of its Unicode <c>cmap</c> can be shown, also outside the basic
/// plane. Each character is drawn with the glyph the <c>cmap</c> gives it, at its <c>hmtx</c> advance: no kerning,
/// ligature or other <c>GSUB</c> and <c>GPOS</c> shaping is applied, except that Arabic letters take the presentation
/// forms the font has (joined forms, lam alef) and right-to-left text is drawn in visual order. A <c>ToUnicode</c> CMap makes the text readable again;
/// a glyph that several characters share is read back as the first one drawn with it in the document.
/// </summary>
/// <remarks>
/// A font with TrueType outlines is embedded as a subset holding only the glyphs drawn (and those composite glyphs
/// use), when its document is saved. A font with CFF outlines is embedded whole. Fonts whose <c>OS/2</c> embedding
/// permissions forbid embedding are refused; those that forbid subsetting are embedded whole. From a font collection
/// (<c>.ttc</c>), one font is read: the first, or the one given by its index. <c>CFF2</c> outlines are not supported. One instance can be drawn in any number of documents.
/// </remarks>
public sealed class PdfEmbeddedFont : PdfDrawingFont
{
    private readonly byte[] _data;
    private readonly Dictionary<int, int> _glyphs;
    private readonly double[] _widths;
    private readonly double[]? _heights;
    private readonly int[]? _cids;
    private readonly Lazy<OpenTypeLayout?> _layout;
    private PdfVerticalFont? _vertical;

    private PdfEmbeddedFont(byte[] data)
    {
        _data = data;
        ReadOnlySpan<byte> font = data;
        if (data.Length < 12)
        {
            throw Unreadable("it is too short");
        }

        var head = FindTable(font, "head"u8);
        var hhea = FindTable(font, "hhea"u8);
        var maxp = FindTable(font, "maxp"u8);
        UnitsPerEm = U16(head, 18);
        GlyphCount = U16(maxp, 4);
        var metrics = U16(hhea, 34);
        if (head.Length < 54 || hhea.Length < 36 || UnitsPerEm is < 16 or > 16384 || GlyphCount == 0 || metrics == 0)
        {
            throw Unreadable("its head, hhea or maxp table is missing or wrong");
        }

        IsCff = !FindTable(font, "CFF "u8).IsEmpty;
        if (!IsCff && (FindTable(font, "glyf"u8).IsEmpty || FindTable(font, "loca"u8).IsEmpty))
        {
            throw Unreadable(FindTable(font, "CFF2"u8).IsEmpty ? "it has no glyf, loca or CFF table" : "CFF2 outlines are not supported");
        }

        if (!IsCff && !TrueTypeSubset.HasOrderedGlyphs(font))
        {
            throw Unreadable("its loca table is cut, unordered or past glyf");
        }

        if (IsCff && IsCidKeyed(FindTable(font, "CFF "u8)))
        {
            // A CID-keyed CFF font is drawn by CID (9.7.4.2): its charset gives each glyph's.
            _cids = CidsOfGlyphs(FindTable(font, "CFF "u8), GlyphCount) ?? throw Unreadable("the charset of its CID-keyed CFF outlines is cut");
        }

        var os2 = FindTable(font, "OS/2"u8);
        var permissions = U16(os2, 8);
        if ((permissions & 0xF) == 2 || (permissions & 0x200) != 0)
        {
            throw new ArgumentException("The font's embedding permissions (OS/2 fsType) forbid embedding its outlines.", nameof(data));
        }

        CanSubset = !IsCff && (permissions & 0x100) == 0;
        var hmtx = FindTable(font, "hmtx"u8);
        if (hmtx.Length < 4 * Math.Min(metrics, GlyphCount))
        {
            throw Unreadable("its hmtx table is cut");
        }

        Hash = System.Security.Cryptography.SHA256.HashData(font);
        _widths = new double[GlyphCount];
        for (var i = 0; i < GlyphCount; i++)
        {
            _widths[i] = Math.Round(U16(hmtx, 4 * Math.Min(i, metrics - 1)) * 1000.0 / UnitsPerEm, 4); // As /W writes them.
        }

        // Vertical advances (vhea, vmtx), for upright characters in vertical lines; a font without them takes one em.
        var vhea = FindTable(font, "vhea"u8);
        var vmtx = FindTable(font, "vmtx"u8);
        var verticalMetrics = vhea.Length >= 36 ? U16(vhea, 34) : 0;
        if (verticalMetrics > 0 && vmtx.Length >= 4 * Math.Min(verticalMetrics, GlyphCount))
        {
            _heights = new double[GlyphCount];
            for (var i = 0; i < GlyphCount; i++)
            {
                _heights[i] = Math.Round(U16(vmtx, 4 * Math.Min(i, verticalMetrics - 1)) * 1000.0 / UnitsPerEm, 4);
            }
        }

        _glyphs = ReadCharacterGlyphs(font, GlyphCount);
        if (_glyphs.Count == 0)
        {
            throw Unreadable("it has no Unicode cmap subtable in format 4 or 12");
        }

        var post = FindTable(font, "post"u8);
        Name = ReadName(font);
        Box = [Scaled(S16(head, 36)), Scaled(S16(head, 38)), Scaled(S16(head, 40)), Scaled(S16(head, 42))];
        Ascent = Scaled(S16(hhea, 4));
        Descent = Scaled(S16(hhea, 6));
        CapHeight = U16(os2, 0) >= 2 && os2.Length >= 90 ? Scaled(S16(os2, 88)) : Ascent;
        ItalicAngle = (int)U32(post, 4) / 65536.0;
        IsFixedPitch = U32(post, 12) != 0;
        _layout = new(() => OpenTypeLayout.Read(_data));
    }

    /// <summary>The PostScript name, from the <c>name</c> table, or <c>Embedded</c> when it has none.</summary>
    public override string Name { get; }

    internal bool IsCff { get; }

    internal bool CanSubset { get; }

    internal int UnitsPerEm { get; }

    internal int GlyphCount { get; }

    internal double[] Box { get; }

    /// <inheritdoc/>
    /// <remarks>From the <c>hhea</c> table.</remarks>
    public override double Ascent { get; }

    /// <inheritdoc/>
    /// <remarks>From the <c>hhea</c> table.</remarks>
    public override double Descent { get; }

    internal double CapHeight { get; }

    internal double ItalicAngle { get; }

    internal bool IsFixedPitch { get; }

    internal ReadOnlySpan<byte> Data => _data;

    /// <summary>SHA-256 of the font file, which tells fonts of the same name apart in subset tags.</summary>
    internal byte[] Hash { get; }

    /// <summary>Reads a font file; from a collection (<c>.ttc</c>), its first font.</summary>
    /// <param name="path">Path of a .ttf, .otf or .ttc file.</param>
    /// <returns>The font.</returns>
    /// <exception cref="IOException">The file cannot be read.</exception>
    /// <exception cref="UnauthorizedAccessException">The file cannot be opened.</exception>
    /// <exception cref="ArgumentException">The file is not a supported font, or its permissions forbid embedding.</exception>
    public static PdfEmbeddedFont FromFile(string path) => FromFile(path, 0);

    /// <summary>Reads font <paramref name="collectionIndex"/> of a collection file (<c>.ttc</c>), or a single font file when it is 0.</summary>
    /// <param name="path">Path of a .ttc, .ttf or .otf file.</param>
    /// <param name="collectionIndex">The font's place in the collection, from 0.</param>
    /// <returns>The font.</returns>
    /// <exception cref="IOException">The file cannot be read.</exception>
    /// <exception cref="UnauthorizedAccessException">The file cannot be opened.</exception>
    /// <exception cref="ArgumentException">The file is not a supported font, has no such font, or its permissions forbid embedding.</exception>
    public static PdfEmbeddedFont FromFile(string path, int collectionIndex)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        return FromBytes(File.ReadAllBytes(path), collectionIndex);
    }

    /// <summary>Reads a font from its bytes, which are copied; from a collection (<c>.ttc</c>), its first font.</summary>
    /// <param name="data">The bytes of a .ttf, .otf or .ttc file.</param>
    /// <returns>The font.</returns>
    /// <exception cref="ArgumentException">The bytes are not a supported font, or its permissions forbid embedding.</exception>
    public static PdfEmbeddedFont FromBytes(ReadOnlySpan<byte> data) => FromBytes(data, 0);

    /// <summary>Reads font <paramref name="collectionIndex"/> of a collection (<c>.ttc</c>), or a single font when it is 0, from bytes that are copied.</summary>
    /// <param name="data">The bytes of a .ttc, .ttf or .otf file.</param>
    /// <param name="collectionIndex">The font's place in the collection, from 0.</param>
    /// <returns>The font.</returns>
    /// <exception cref="ArgumentException">The bytes are not a supported font, have no such font, or its permissions forbid embedding.</exception>
    public static PdfEmbeddedFont FromBytes(ReadOnlySpan<byte> data, int collectionIndex)
    {
        if (!Html.FontCollection.IsCollection(data))
        {
            return collectionIndex == 0
                ? new(data.ToArray())
                : throw new ArgumentOutOfRangeException(nameof(collectionIndex), collectionIndex, "A single font file holds font 0 only.");
        }

        var count = Html.FontCollection.Offsets(data).Length;
        if (count == 0)
        {
            throw Unreadable("the font collection holds no font, or is cut");
        }

        if ((uint)collectionIndex >= (uint)count)
        {
            throw new ArgumentOutOfRangeException(nameof(collectionIndex), collectionIndex, "The collection has no such font.");
        }

        return new(Html.FontCollection.Extract(data, collectionIndex) ?? throw Unreadable("the font collection is cut"));
    }

    /// <inheritdoc/>
    public override double MeasureText(string text, double size)
    {
        ArgumentNullException.ThrowIfNull(text);
        text = Prepare(text);
        var units = 0.0;
        if (_layout.Value is null)
        {
            for (var i = 0; i < text.Length;)
            {
                i += NextGlyph(text, i, out var glyph);
                units += _widths[glyph];
            }
        }
        else
        {
            // Measured without a list of shaped glyphs: line breaking measures each word this way.
            var layout = _layout.Value;
            var rented = System.Buffers.ArrayPool<int>.Shared.Rent(text.Length);
            var count = 0;
            for (var i = 0; i < text.Length;)
            {
                i += NextGlyph(text, i, out rented[count++]);
            }

            count = layout.Ligate(rented.AsSpan(0, count));
            var kerning = 0;
            for (var k = 0; k < count; k++)
            {
                units += _widths[rented[k]];
                kerning += k + 1 < count ? layout.Kerning(rented[k], rented[k + 1]) : 0;
            }

            units += kerning * 1000.0 / UnitsPerEm;
            System.Buffers.ArrayPool<int>.Shared.Return(rented);
        }

        return units * size / 1000;
    }

    internal override (string Codes, Model.PdfReference Font) Show(string text, Document.PdfDocument document) => Show(text, document, vertical: false);

    /// <summary>
    /// The codes that show <paramref name="text"/>: four hexadecimal digits a glyph, its ligatures formed and, between
    /// glyphs that kern, a <c>&gt; n &lt;</c> adjustment for a <c>TJ</c> array; upright in vertical lines when
    /// <paramref name="vertical"/>, without ligatures nor kerning.
    /// </summary>
    internal (string Codes, Model.PdfReference Font) Show(string text, Document.PdfDocument document, bool vertical)
    {
        text = Prepare(text);
        var glyphs = Shape(text, features: !vertical);
        var codes = new StringBuilder(4 * glyphs.Count);
        for (var i = 0; i < glyphs.Count; i++)
        {
            codes.Append(CultureInfo.InvariantCulture, $"{Code(glyphs[i].Glyph):X4}");
            if (glyphs[i].Kern != 0 && i + 1 < glyphs.Count)
            {
                // TJ moves the next glyph back by its number: kerning that adds space is a negative number.
                codes.Append("> ").Append(Math.Round(-Kerning(glyphs[i]), 2).ToString(CultureInfo.InvariantCulture)).Append(" <");
            }
        }

        // Every character is known to show by now: the font objects shape the text again only to note new glyphs.
        return (codes.ToString(), document.EmbeddedFontObject(this, text, vertical));
    }

    /// <summary>
    /// The glyphs of <paramref name="text"/>, prepared, each with the characters it draws; with the font's standard
    /// ligatures formed and its kerning noted when <paramref name="features"/>.
    /// </summary>
    internal List<ShapedGlyph> Shape(string text, bool features)
    {
        var glyphs = new List<ShapedGlyph>(text.Length);
        for (var i = 0; i < text.Length;)
        {
            var length = NextGlyph(text, i, out var glyph);
            glyphs.Add(new ShapedGlyph(glyph, i, length, 0));
            i += length;
        }

        if (features && _layout.Value is { } layout)
        {
            layout.Ligate(glyphs);
            layout.Kern(glyphs);
        }

        return glyphs;
    }

    /// <summary>The kerning after a shaped glyph, in thousandths of the font size.</summary>
    private double Kerning(ShapedGlyph glyph) => glyph.Kern * 1000.0 / UnitsPerEm;

    /// <summary>The code that draws <paramref name="glyph"/>: its CID in a CID-keyed CFF font, else its glyph id.</summary>
    internal int Code(int glyph) => _cids?[glyph] ?? glyph;

    /// <summary>Arabic shaped with the font's presentation forms, right-to-left text in visual order; other text as it is.</summary>
    private string Prepare(string text) => ArabicText.NeedsWork(text) ? ArabicText.Prepare(text, codePoint => Glyph(codePoint) is not null) : text;

    internal override bool CanShow(int codePoint) => codePoint >= 0x20 && codePoint is not (>= 0x7F and <= 0x9F) && Glyph(codePoint) is not null;

    // A font without a no-break space draws it with its space, as browsers do.
    private int? Glyph(int codePoint) =>
        _glyphs.TryGetValue(codePoint, out var glyph) || (codePoint == 0xA0 && _glyphs.TryGetValue(0x20, out glyph)) ? glyph : null;

    /// <summary>The same font drawn upright in vertical lines (Identity-V), each glyph advancing down by its <c>vmtx</c> height.</summary>
    internal PdfDrawingFont Vertical => _vertical ??= new PdfVerticalFont(this);

    /// <summary>The vertical advance of glyph <paramref name="glyph"/>, in thousandths of the font size: its <c>vmtx</c> height, else one em.</summary>
    internal double Height(int glyph) => _heights?[glyph] ?? 1000;

    /// <summary>
    /// How far above the baseline the vertical origin of glyph <paramref name="glyph"/> is, in thousandths of the font
    /// size: its height centred on the middle of the ascent and descent, as the ideographic em box is.
    /// </summary>
    // shortcut: no VORG or glyph tops (tsb), which place the origin exactly; upgrade if upright glyphs sit off centre.
    internal double VerticalOrigin(int glyph) => Math.Round(((Ascent + Descent) / 2) + (Height(glyph) / 2), 4);

    /// <summary>The width of glyph <paramref name="glyph"/>, in thousandths of the font size.</summary>
    internal double Width(int glyph) => _widths[glyph];

    /// <summary>The glyph of the character at <paramref name="index"/> of <paramref name="text"/>; returns that character's length.</summary>
    internal int NextGlyph(string text, int index, out int glyph)
    {
        if (Rune.DecodeFromUtf16(text.AsSpan(index), out var rune, out var length) != System.Buffers.OperationStatus.Done)
        {
            throw new ArgumentException($"The text has an unpaired surrogate at index {index}.", nameof(text));
        }

        // Control characters are refused even when the cmap maps them: this draws one line.
        if (rune.Value < 0x20 || rune.Value is >= 0x7F and <= 0x9F || Glyph(rune.Value) is not { } found)
        {
            throw new ArgumentException($"The font {Name} cannot show U+{rune.Value:X4} at index {index} of the text.", nameof(text));
        }

        glyph = found;
        return length;
    }

    private static ArgumentException Unreadable(string why) =>
        new($"The data is not a supported TrueType or OpenType font: {why}.");

    private static int S16(ReadOnlySpan<byte> data, int at) => (short)U16(data, at);

    /// <summary>
    /// Whether the Top DICT of a CFF table holds the ROS operator (12 30) of a CID-keyed font (Adobe TN 5176: header,
    /// Name INDEX, Top DICT INDEX, DICT operand encodings).
    /// </summary>
    private static bool IsCidKeyed(ReadOnlySpan<byte> cff)
    {
        var at = cff.Length > 2 ? cff[2] : cff.Length; // Header size.
        at = IndexEnd(cff, at, out _); // Name INDEX.
        IndexEnd(cff, at, out var topDict);
        return IsCidKeyedDict(topDict);
    }

    /// <summary>
    /// The CID of each glyph of a CID-keyed CFF table, from the charset its Top DICT points to (formats 0, 1 and 2);
    /// null when the charset cannot be read.
    /// </summary>
    private static int[]? CidsOfGlyphs(ReadOnlySpan<byte> cff, int glyphCount)
    {
        var at = cff.Length > 2 ? cff[2] : cff.Length;
        at = IndexEnd(cff, at, out _);
        IndexEnd(cff, at, out var topDict);
        if (DictOperand(topDict, 15) is not { } charset || charset <= 0 || charset >= cff.Length)
        {
            return null;
        }

        var cids = new int[glyphCount];
        var format = cff[charset];
        var position = charset + 1;
        var glyph = 1;
        while (glyph < glyphCount)
        {
            if (format == 0)
            {
                if (position + 2 > cff.Length)
                {
                    return null;
                }

                cids[glyph++] = U16(cff, position);
                position += 2;
                continue;
            }

            if (format is not (1 or 2) || position + (format == 1 ? 3 : 4) > cff.Length)
            {
                return null;
            }

            var first = U16(cff, position);
            var left = format == 1 ? cff[position + 2] : U16(cff, position + 2);
            position += format == 1 ? 3 : 4;
            for (var k = 0; k <= left && glyph < glyphCount; k++)
            {
                cids[glyph++] = first + k;
            }
        }

        return cids;
    }

    /// <summary>The last integer operand before operator <paramref name="op"/> (one byte) in a DICT; null when it is not there.</summary>
    private static int? DictOperand(ReadOnlySpan<byte> dict, byte op)
    {
        int? operand = null;
        for (var i = 0; i < dict.Length;)
        {
            var b = dict[i];
            switch (b)
            {
                case 12:
                    i += 2;
                    operand = null;
                    continue;
                case <= 21:
                    if (b == op)
                    {
                        return operand;
                    }

                    i++;
                    operand = null;
                    continue;
                case 28 when i + 2 < dict.Length:
                    operand = (short)((dict[i + 1] << 8) | dict[i + 2]);
                    i += 3;
                    continue;
                case 29 when i + 4 < dict.Length:
                    operand = (dict[i + 1] << 24) | (dict[i + 2] << 16) | (dict[i + 3] << 8) | dict[i + 4];
                    i += 5;
                    continue;
                case 30:
                    operand = null;
                    i += RealLength(dict, i);
                    continue;
                case >= 32 and <= 246:
                    operand = b - 139;
                    i++;
                    continue;
                case >= 247 and <= 250 when i + 1 < dict.Length:
                    operand = ((b - 247) * 256) + dict[i + 1] + 108;
                    i += 2;
                    continue;
                case >= 251 and <= 254 when i + 1 < dict.Length:
                    operand = (-(b - 251) * 256) - dict[i + 1] - 108;
                    i += 2;
                    continue;
                default:
                    return null;
            }
        }

        return null;
    }

    /// <summary>Whether a DICT holds ROS.</summary>
    private static bool IsCidKeyedDict(ReadOnlySpan<byte> dict)
    {
        for (var i = 0; i < dict.Length;)
        {
            var b = dict[i];
            if (b == 12)
            {
                if (i + 1 < dict.Length && dict[i + 1] == 30)
                {
                    return true;
                }

                i += 2;
                continue;
            }

            i += b switch
            {
                28 => 3,
                29 => 5,
                30 => RealLength(dict, i),
                >= 247 and <= 254 => 2,
                _ => 1,
            };
        }

        return false;
    }

    /// <summary>The bytes of a real operand starting at <paramref name="at"/>: the 30 prefix, then nibbles up to 0xF.</summary>
    private static int RealLength(ReadOnlySpan<byte> dict, int at)
    {
        var i = at + 1;
        while (i < dict.Length && (dict[i] & 0xF) != 0xF && (dict[i] >> 4) != 0xF)
        {
            i++;
        }

        return i + 1 - at;
    }

    /// <summary>The offset after the CFF INDEX at <paramref name="at"/>, and its first item (empty when none or cut).</summary>
    private static int IndexEnd(ReadOnlySpan<byte> cff, int at, out ReadOnlySpan<byte> first)
    {
        first = [];
        var count = U16(cff, at);
        if (count == 0)
        {
            return at + 2;
        }

        var size = at + 2 < cff.Length ? cff[at + 2] : 0;
        if (size is < 1 or > 4)
        {
            return cff.Length;
        }

        var data = at + 3 + ((count + 1) * size) - 1; // Offsets count from 1, from the byte before the data.
        long Offset(ReadOnlySpan<byte> table, int index)
        {
            var value = 0L;
            for (var k = 0; k < size; k++)
            {
                var position = at + 3 + (index * size) + k;
                value = (value << 8) | (position < table.Length ? table[position] : 0u);
            }

            return value;
        }

        var (start, next, end) = (data + Offset(cff, 0), data + Offset(cff, 1), data + Offset(cff, count));
        if (start <= next && next <= cff.Length)
        {
            first = cff[(int)start..(int)next];
        }

        return end <= cff.Length ? (int)end : cff.Length;
    }

    private double Scaled(int units) => units * 1000.0 / UnitsPerEm;

    /// <summary>The PostScript name (name id 6), kept to the characters a PDF name and a PostScript name share.</summary>
    private static string ReadName(ReadOnlySpan<byte> font)
    {
        var table = FindTable(font, "name"u8);
        var strings = U16(table, 4);
        for (var i = 0; i < U16(table, 2); i++)
        {
            var record = 6 + (12 * i);
            if (U16(table, record + 6) != 6)
            {
                continue;
            }

            var (platform, length, offset) = (U16(table, record), U16(table, record + 8), strings + U16(table, record + 10));
            if (offset + length > table.Length || platform is not (1 or 3))
            {
                continue;
            }

            var bytes = table.Slice(offset, length);
            var text = platform == 3 ? Encoding.BigEndianUnicode.GetString(bytes) : Encoding.Latin1.GetString(bytes);
            var name = new string(text.Where(c => c is > ' ' and < '\x7F' and not ('(' or ')' or '<' or '>' or '[' or ']' or '{' or '}' or '/' or '%' or '#')).ToArray());
            if (name.Length > 0)
            {
                return name.Length > 63 ? name[..63] : name;
            }
        }

        return "Embedded";
    }
}
