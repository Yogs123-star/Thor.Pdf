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
    private readonly object?[] _rare;

    /// <param name="values">The properties before <see cref="CssProperties.FirstRare"/>.</param>
    /// <param name="rare">The properties from <see cref="CssProperties.FirstRare"/> on, often a shared array.</param>
    internal CssComputedStyle(object?[] values, object?[] rare)
    {
        _values = values;
        _rare = rare;
    }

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

    /// <summary>
    /// The writing mode: <c>horizontal-tb</c>, <c>vertical-rl</c>, <c>vertical-lr</c>, <c>sideways-rl</c> or
    /// <c>sideways-lr</c>, the SVG 1.1 aliases read as CSS Writing Modes 3, 10.1, says.
    /// </summary>
    public string WritingMode => Get<string>(CssProperty.WritingMode) switch
    {
        "tb" or "tb-rl" => "vertical-rl",
        "lr" or "lr-tb" or "rl" or "rl-tb" => "horizontal-tb",
        var mode => mode,
    };

    /// <summary>Whether lines run down the page: any writing mode but <c>horizontal-tb</c>.</summary>
    public bool IsVertical => WritingMode != "horizontal-tb";

    /// <summary>How characters stand in vertical lines: <c>mixed</c>, <c>upright</c> or <c>sideways</c>.</summary>
    public string TextOrientation => Get<string>(CssProperty.TextOrientation) is "sideways-right" ? "sideways" : Get<string>(CssProperty.TextOrientation);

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

    /// <summary>The least width: auto (none) or a length or percentage.</summary>
    public CssLength MinWidth => Get<CssLength>(CssProperty.MinWidth);

    /// <summary>The greatest width: auto for none, or a length or percentage.</summary>
    public CssLength MaxWidth => Get<CssLength>(CssProperty.MaxWidth);

    /// <summary>The least height: auto (none) or a length or percentage.</summary>
    public CssLength MinHeight => Get<CssLength>(CssProperty.MinHeight);

    /// <summary>The greatest height: auto for none, or a length or percentage.</summary>
    public CssLength MaxHeight => Get<CssLength>(CssProperty.MaxHeight);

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

    /// <summary><c>float</c>: <c>none</c>, <c>left</c> or <c>right</c>.</summary>
    public string Float => Get<string>(CssProperty.Float);

    /// <summary><c>clear</c>: <c>none</c>, <c>left</c>, <c>right</c> or <c>both</c>.</summary>
    public string Clear => Get<string>(CssProperty.Clear) switch { "inline-start" => "left", "inline-end" => "right", var v => v };

    /// <summary><c>position</c>: <c>static</c>, <c>relative</c>, <c>absolute</c>, <c>fixed</c> or <c>sticky</c>.</summary>
    public string Position => Get<string>(CssProperty.Position);

    /// <summary>The <c>top</c>, <c>right</c>, <c>bottom</c> and <c>left</c> offsets.</summary>
    public CssSides<CssLength> Inset => Sides<CssLength>(CssProperty.Top);

    public string FlexDirection => Get<string>(CssProperty.FlexDirection);

    public string FlexWrap => Get<string>(CssProperty.FlexWrap);

    public double FlexGrow => Get<CssLength>(CssProperty.FlexGrow).Value;

    public double FlexShrink => Get<CssLength>(CssProperty.FlexShrink).Value;

    public CssLength FlexBasis => Get<CssLength>(CssProperty.FlexBasis);

    public string JustifyContent => Get<string>(CssProperty.JustifyContent);

    public string AlignItems => Get<string>(CssProperty.AlignItems);

    /// <summary>How the item sits in its flex line or grid row, over its container's <see cref="AlignItems"/>; auto to follow it.</summary>
    public string AlignSelf => Get<string>(CssProperty.AlignSelf);

    public CssLength RowGap => Get<CssLength>(CssProperty.RowGap);

    public CssLength ColumnGap => Get<CssLength>(CssProperty.ColumnGap);

    /// <summary>The column tracks of a grid: lengths, percentages, <c>auto</c>, and fractions as <see cref="CssUnit.Number"/>.</summary>
    public IReadOnlyList<CssLength> GridTemplateColumns => Get<CssLength[]>(CssProperty.GridTemplateColumns);

    /// <summary>How many grid columns the element spans.</summary>
    public int GridColumnSpan => (int)Get<CssLength>(CssProperty.GridColumn).Value;

    internal object? this[CssProperty property] =>
        property < CssProperties.FirstRare ? _values[(int)property] : _rare[property - CssProperties.FirstRare];

    private T Get<T>(CssProperty property) => (T)this[property]!;

    private CssSides<T> Sides<T>(CssProperty top) => new(Get<T>(top), Get<T>(top + 1), Get<T>(top + 2), Get<T>(top + 3));
}
