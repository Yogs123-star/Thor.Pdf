// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

namespace Thor.Pdf.Drawing;

/// <summary>How what is painted mixes with what is under it (ISO 32000-1, 11.3.5); see <see cref="PdfCanvas.SetBlendMode(PdfBlendMode)"/>.</summary>
public enum PdfBlendMode
{
    /// <summary>The new colour replaces the old one.</summary>
    Normal,

    /// <summary>The colours multiply: always darker, as overlapping inks.</summary>
    Multiply,

    /// <summary>The inverses multiply: always lighter, as overlapping lights.</summary>
    Screen,

    /// <summary>Multiply or screen, from the colour under it.</summary>
    Overlay,

    /// <summary>The darker of the two.</summary>
    Darken,

    /// <summary>The lighter of the two.</summary>
    Lighten,

    /// <summary>The colour under it brightened to reflect the new one.</summary>
    ColorDodge,

    /// <summary>The colour under it darkened to reflect the new one.</summary>
    ColorBurn,

    /// <summary>Multiply or screen, from the new colour.</summary>
    HardLight,

    /// <summary>Darken or lighten, from the new colour, softly.</summary>
    SoftLight,

    /// <summary>The darker subtracted from the lighter.</summary>
    Difference,

    /// <summary>As <see cref="Difference"/>, with less contrast.</summary>
    Exclusion,

    /// <summary>The new colour's hue, with the saturation and luminosity under it.</summary>
    Hue,

    /// <summary>The new colour's saturation, with the hue and luminosity under it.</summary>
    Saturation,

    /// <summary>The new colour's hue and saturation, with the luminosity under it.</summary>
    Color,

    /// <summary>The new colour's luminosity, with the hue and saturation under it.</summary>
    Luminosity,
}
