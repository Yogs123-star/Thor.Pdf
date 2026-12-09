// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Thor.Pdf.Drawing;

namespace Thor.Pdf.Html;

/// <summary>
/// The computed style of an element (CSS Cascade 4, 4.4): every property has a value, lengths are in points except
/// percentages, which only the layout can resolve, and keywords are in lower case.
/// </summary>
internal sealed class CssComputedStyle
{
    private readonly object?[] _values;

    internal CssComputedStyle(object?[] values) => _values = values;

    /// <summary>The <c>display</c> keyword: <c>block</c>, <c>inline</c>, <c>none</c>, <c>table-cell</c>…</summary>
    public string Display => Get<string>(CssProperty.Display);

    /// <summary>The colour of the text.</summary>
    public PdfColor Color => Get<PdfColor>(CssProperty.Color);

    /// <summary>The colour of the background; null when it is transparent.</summary>
    public PdfColor? BackgroundColor => Get<PdfColor?>(CssProperty.BackgroundColor);

    /// <summary>The font families in order of preference; generic families (<c>serif</c>…) in lower case.</summary>
    public IReadOnlyList<string> FontFamily => Get<string[]>(CssProperty.FontFamily);

    /// <summary>The font size, in points.</summary>
    public double FontSize => Get<double>(CssProperty.FontSize);

    /// <summary>The font weight, from 1 to 1000: 400 normal, 700 bold.</summary>
    public int FontWeight => Get<int>(CssProperty.FontWeight);

    /// <summary>The font style: <c>normal</c>, <c>italic</c> or <c>oblique</c>.</summary>
    public string FontStyle => Get<string>(CssProperty.FontStyle);

    /// <summary>
    /// The line height: points, or a <see cref="CssUnit.Number"/> to multiply by the font size (<c>normal</c> is 1.2).
    /// </summary>
    public CssLength LineHeight => Get<CssLength>(CssProperty.LineHeight);

    /// <summary>The alignment of the lines: <c>left</c>, <c>right</c>, <c>center</c> or <c>justify</c>.</summary>
    public string TextAlign => Get<string>(CssProperty.TextAlign);

    /// <summary>The indent of the first line: points or a percentage of the containing block.</summary>
    public CssLength TextIndent => Get<CssLength>(CssProperty.TextIndent);

    /// <summary>The space added after each character, in points: 0 for <c>normal</c>, negative to tighten.</summary>
    public double LetterSpacing => Get<CssLength>(CssProperty.LetterSpacing).Value;

    /// <summary>The lines this element draws on its text; they also apply to the text of its inline descendants.</summary>
    public CssTextDecoration TextDecoration => Get<CssTextDecoration>(CssProperty.TextDecorationLine);

    /// <summary>How white space and line breaks are handled: <c>normal</c>, <c>pre</c>, <c>nowrap</c>…</summary>
    public string WhiteSpace => Get<string>(CssProperty.WhiteSpace);

    /// <summary>Whether a page break comes before the element's box: <c>auto</c>, <c>page</c>, <c>avoid</c>…</summary>
    public string BreakBefore => Get<string>(CssProperty.BreakBefore);

    /// <summary>Whether a page break comes after the element's box.</summary>
    public string BreakAfter => Get<string>(CssProperty.BreakAfter);

    /// <summary>The width of the content box: points, a percentage or <see cref="CssUnit.Auto"/>.</summary>
    public CssLength Width => Get<CssLength>(CssProperty.Width);

    /// <summary>The height of the content box: points, a percentage or <see cref="CssUnit.Auto"/>.</summary>
    public CssLength Height => Get<CssLength>(CssProperty.Height);

    /// <summary>The margins: points, percentages or <see cref="CssUnit.Auto"/>.</summary>
    public CssSides<CssLength> Margin => Sides<CssLength>(CssProperty.MarginTop);

    /// <summary>The padding: points or percentages.</summary>
    public CssSides<CssLength> Padding => Sides<CssLength>(CssProperty.PaddingTop);

    /// <summary>The border widths, in points; 0 where the border style is <c>none</c> or <c>hidden</c>.</summary>
    public CssSides<double> BorderWidth => Sides<double>(CssProperty.BorderTopWidth);

    /// <summary>The border styles: <c>none</c>, <c>solid</c>, <c>dashed</c>…</summary>
    public CssSides<string> BorderStyle => Sides<string>(CssProperty.BorderTopStyle);

    /// <summary>The border colours; null where transparent.</summary>
    public CssSides<PdfColor?> BorderColor => Sides<PdfColor?>(CssProperty.BorderTopColor);

    /// <summary>The marker of a list item: <c>disc</c>, <c>decimal</c>, <c>none</c>…</summary>
    public string ListStyleType => Get<string>(CssProperty.ListStyleType);

    /// <summary>Whether a table's borders collapse into one between cells: <c>separate</c> or <c>collapse</c>.</summary>
    public string BorderCollapse => Get<string>(CssProperty.BorderCollapse);

    /// <summary>The space between a table's cells, in points: across, then down.</summary>
    public (double Horizontal, double Vertical) BorderSpacing =>
        Get<CssLength[]>(CssProperty.BorderSpacing) is var s ? (s[0].Value, s[1].Value) : default;

    /// <summary>The vertical alignment: <c>baseline</c>, <c>middle</c>, <c>top</c>, <c>bottom</c>…</summary>
    public string VerticalAlign => Get<string>(CssProperty.VerticalAlign);

    internal object? this[CssProperty property] => _values[(int)property];

    private T Get<T>(CssProperty property) => (T)_values[(int)property]!;

    private CssSides<T> Sides<T>(CssProperty top) => new(Get<T>(top), Get<T>(top + 1), Get<T>(top + 2), Get<T>(top + 3));
}
