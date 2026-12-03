// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

namespace Thor.Pdf.Fonts;

/// <summary>
/// What text extraction needs from a font: how to split a string into codes, the Unicode text and the advance
/// of each code, and the vertical extent of glyphs. Units are text space per unit of font size.
/// </summary>
internal abstract class PdfFont
{
    private protected PdfFont(string name, CMap? toUnicode)
    {
        Name = name;
        BaseName = FontNames.StripSubsetPrefix(name);
        ToUnicodeMap = toUnicode;
    }

    public string Name { get; }

    /// <summary>The name without the subset tag of an embedded subset, worked out once rather than for every glyph.</summary>
    public string BaseName { get; }

    public CMap? ToUnicodeMap { get; }

    public virtual bool IsVertical => false;

    /// <summary>Top of the glyphs above the baseline, as a fraction of the font size.</summary>
    public double Ascent { get; private protected set; } = 0.75;

    /// <summary>Bottom of the glyphs below the baseline, as a negative fraction of the font size.</summary>
    public double Descent { get; private protected set; } = -0.25;

    /// <summary>Advance of the space character, used to detect word breaks.</summary>
    public double SpaceAdvance { get; private protected set; } = 0.25;

    public abstract void ReadCodes(ReadOnlySpan<byte> bytes, List<CharCode> codes);

    /// <summary>Horizontal advance of a code (w0 in ISO 32000-1, 9.4.4).</summary>
    public abstract double GetAdvance(CharCode code);

    /// <summary>Vertical advance of a code (w1), negative when writing goes down. Only used by vertical fonts.</summary>
    public virtual double GetVerticalAdvance(CharCode code) => -1.0;

    public string GetUnicode(CharCode code) => ToUnicodeMap?.ToUnicode(code.Value) ?? GetEncodedUnicode(code);

    /// <summary>The Unicode text derived from the font encoding when there is no ToUnicode mapping.</summary>
    protected abstract string GetEncodedUnicode(CharCode code);

    private protected void SetVerticalMetrics(double ascent, double descent)
    {
        if (ascent > 0 && ascent < 3)
        {
            Ascent = ascent;
        }

        if (descent > 0)
        {
            descent = -descent;
        }

        if (descent < 0 && descent > -3)
        {
            Descent = descent;
        }
    }
}
