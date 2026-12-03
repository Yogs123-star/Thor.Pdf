// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Thor.Pdf.Fonts;
using Thor.Pdf.Geometry;
using Thor.Pdf.Objects;

namespace Thor.Pdf.Text;

/// <summary>Placement of shown glyphs (ISO 32000-1, 9.4.4).</summary>
internal sealed partial class TextInterpreter
{
    private void ShowArray(ReadOnlySpan<ContentOperand> items, ContentStreamReader reader)
    {
        foreach (var item in items)
        {
            if (!item.IsNumber)
            {
                Show(item, reader);
            }
            else if (double.IsFinite(item.Number))
            {
                var shift = item.Number / 1000 * _state.FontSize;
                _textMatrix = (_state.Font?.IsVertical == true
                    ? Matrix.Translation(0, -shift)
                    : Matrix.Translation(-shift * _state.HorizontalScaling, 0)).Multiply(_textMatrix);
            }
        }
    }

    /// <summary>Shows <paramref name="operand"/> if it is a string; any other operand shows nothing.</summary>
    private void Show(ContentOperand operand, ContentStreamReader reader)
    {
        if (operand.Kind != ContentOperandKind.String)
        {
            return;
        }

        if (_state.Font is null)
        {
            AddWarning("Text was shown before any font was selected; a fallback font was used.");
            _state = _state with { Font = SimpleFont.Fallback };
        }

        var font = _state.Font!;
        _codes.Clear();
        font.ReadCodes(reader.Bytes(operand), _codes);
        _glyphInString = 0;
        _linearReusable = false;
        var placed = false;
        var placement = default(StringPlacement);
        foreach (var code in _codes)
        {
            _budget.CountGlyph();
            if (!placed && _glyphInString > 0 && !font.IsVertical)
            {
                placed = TryPreparePlacement(font, out placement);
            }

            // Chosen here, not inside EmitGlyph: a glyph that went through both methods paid for the stack frame of
            // each (about 600 bytes, cleared at every call), which cost more than the arithmetic saved.
            if (placed)
            {
                EmitPlaced(font, code, in placement);
            }
            else
            {
                EmitGlyph(font, code);
            }
        }
    }

    private void EmitGlyph(PdfFont font, CharCode code)
    {
        var index = _glyphInString++;
        var size = _state.FontSize;
        var scaling = _state.HorizontalScaling;
        var toUser = _textMatrix.Multiply(_state.Ctm);
        var advance = font.GetAdvance(code);
        var isSpace = code is { Length: 1, Value: 32 };
        var spacing = _state.CharSpacing + (isSpace ? _state.WordSpacing : 0);
        var (quad, baselineEnd) = font.IsVertical
            ? PlaceVertical(font, code, toUser, advance, size, spacing)
            : PlaceHorizontal(font, toUser, advance, size, scaling, spacing);
        var start = toUser.Transform(0, 0);
        if (!IsFinite(quad.BottomLeft) || !IsFinite(quad.TopRight) || !IsFinite(start) || !IsFinite(baselineEnd))
        {
            AddWarning("Glyphs placed at non-finite coordinates were skipped.");
            return;
        }

        if (!_linearReusable)
        {
            _linear = LinearMetrics.Of(font, toUser, size, scaling);
            // Past the first glyph, only vertical fonts and non-finite text matrices still come here (see Show).
            _linearReusable = index > 0;
        }

        _glyphs.Add(new EmittedGlyph(font.GetUnicode(code), quad, FontIndexOf(font), _linear.EffectiveSize, start, baselineEnd, _linear.Direction, _linear.SpaceWidth, _order++));
    }

    /// <summary>
    /// Works out, from the second glyph of a horizontal string, what <see cref="EmitPlaced"/> reuses for the rest of it
    /// (a local of <see cref="Show"/>, not a field: a field made every page's interpreter 128 bytes larger).
    /// False, and nothing kept, when the linear part of the text matrix is not finite: <c>0 × ∞</c> would then change
    /// its bits at each advance.
    /// </summary>
    private bool TryPreparePlacement(PdfFont font, out StringPlacement placement)
    {
        var tm = _textMatrix;
        if (!double.IsFinite(tm.A) || !double.IsFinite(tm.B) || !double.IsFinite(tm.C) || !double.IsFinite(tm.D))
        {
            placement = default;
            return false;
        }

        var toUser = tm.Multiply(_state.Ctm);
        var size = _state.FontSize;
        var bottom = _state.Rise + (font.Descent * size);
        var top = _state.Rise + (font.Ascent * size);
        placement = new StringPlacement(
            toUser.A,
            toUser.B,
            new PdfPoint((toUser.A * 0) + (toUser.C * bottom), (toUser.B * 0) + (toUser.D * bottom)),
            new PdfPoint(toUser.C * bottom, toUser.D * bottom),
            new PdfPoint(toUser.C * top, toUser.D * top),
            new PdfPoint((toUser.A * 0) + (toUser.C * top), (toUser.B * 0) + (toUser.D * top)),
            new PdfPoint(toUser.C * 0, toUser.D * 0),
            new PdfPoint((toUser.A * 0) + (toUser.C * 0), (toUser.B * 0) + (toUser.D * 0)),
            new PdfPoint(0 * tm.C, 0 * tm.D));
        _linear = LinearMetrics.Of(font, toUser, size, _state.HorizontalScaling);
        _linearReusable = true;
        return true;
    }

    /// <summary>
    /// Places a horizontal glyph with what <see cref="TryPreparePlacement"/> kept: the same operations, in the same
    /// order, as <see cref="Matrix.Multiply"/>, <see cref="Matrix.Transform"/> and <see cref="PlaceHorizontal"/>, so the
    /// same bits.
    /// </summary>
    private void EmitPlaced(PdfFont font, CharCode code, in StringPlacement p)
    {
        var tm = _textMatrix;
        var ctm = _state.Ctm;
        var e = (tm.E * ctm.A) + (tm.F * ctm.C) + ctm.E;
        var f = (tm.E * ctm.B) + (tm.F * ctm.D) + ctm.F;
        var advance = font.GetAdvance(code);
        var isSpace = code is { Length: 1, Value: 32 };
        var spacing = _state.CharSpacing + (isSpace ? _state.WordSpacing : 0);
        var scaling = _state.HorizontalScaling;
        var sized = advance * _state.FontSize;
        var width = sized * scaling;
        var aw = p.A * width;
        var bw = p.B * width;
        var quad = new PdfQuad(
            new PdfPoint(p.LeftBottom.X + e, p.LeftBottom.Y + f),
            new PdfPoint(aw + p.Bottom.X + e, bw + p.Bottom.Y + f),
            new PdfPoint(aw + p.Top.X + e, bw + p.Top.Y + f),
            new PdfPoint(p.LeftTop.X + e, p.LeftTop.Y + f));
        var baselineEnd = new PdfPoint(aw + p.Zero.X + e, bw + p.Zero.Y + f);
        var start = new PdfPoint(p.Origin.X + e, p.Origin.Y + f);
        var shift = (sized + spacing) * scaling;
        _textMatrix = tm with { E = (shift * tm.A) + p.TextZero.X + tm.E, F = (shift * tm.B) + p.TextZero.Y + tm.F };
        if (!IsFinite(quad.BottomLeft) || !IsFinite(quad.TopRight) || !IsFinite(start) || !IsFinite(baselineEnd))
        {
            AddWarning("Glyphs placed at non-finite coordinates were skipped.");
            return;
        }

        _glyphs.Add(new EmittedGlyph(font.GetUnicode(code), quad, FontIndexOf(font), _linear.EffectiveSize, start, baselineEnd, _linear.Direction, _linear.SpaceWidth, _order++));
    }

    /// <summary>
    /// What stays the same for the glyphs of a horizontal string from its second one on (see <see cref="LinearMetrics"/>
    /// for why the linear part of the text matrix keeps its bits). With <c>a b c d</c> the linear part of the
    /// text-to-user matrix, each point holds the X then the Y term of <see cref="Matrix.Transform"/> that comes before
    /// the translation is added, for a corner whose coordinates do not depend on the glyph's width. The zero terms
    /// stay: they can turn a -0 into +0, or an infinity into NaN.
    /// </summary>
    /// <param name="A">Entry <c>a</c>, multiplied by each glyph's width.</param>
    /// <param name="B">Entry <c>b</c>, multiplied by each glyph's width.</param>
    /// <param name="LeftBottom"><c>a × 0 + c × bottom</c> and <c>b × 0 + d × bottom</c>: the bottom left corner.</param>
    /// <param name="Bottom"><c>c × bottom</c> and <c>d × bottom</c>, added to the width term for the bottom right corner.</param>
    /// <param name="Top"><c>c × top</c> and <c>d × top</c>, added to the width term for the top right corner.</param>
    /// <param name="LeftTop"><c>a × 0 + c × top</c> and <c>b × 0 + d × top</c>: the top left corner.</param>
    /// <param name="Zero"><c>c × 0</c> and <c>d × 0</c>, added to the width term for the end of the baseline.</param>
    /// <param name="Origin"><c>a × 0 + c × 0</c> and <c>b × 0 + d × 0</c>: the start of the baseline.</param>
    /// <param name="TextZero"><c>0 × c</c> and <c>0 × d</c> of the text matrix itself: the zero terms of its advance.</param>
    private readonly record struct StringPlacement(
        double A,
        double B,
        PdfPoint LeftBottom,
        PdfPoint Bottom,
        PdfPoint Top,
        PdfPoint LeftTop,
        PdfPoint Zero,
        PdfPoint Origin,
        PdfPoint TextZero);

    /// <summary>
    /// What placing a glyph needs from the linear part of its text-to-user matrix, its size, its horizontal scaling and
    /// its font: the writing direction, the font size as drawn and the width of a space.
    /// </summary>
    /// <remarks>
    /// Within a string, nothing these depend on changes except the text matrix, which each advance multiplies by a
    /// translation. That keeps the bits of its linear part from the second glyph on: an entry becomes <c>1 × a + 0 × c</c>,
    /// which is <c>a</c> unless <c>a</c> is -0 and the zero added is +0; after that first advance, an entry still -0 has
    /// a partner whose zero is -0 too, so the next advances keep it. Glyphs from the third on can therefore reuse what
    /// the second worked out: the values are those the calculation would give again, bit for bit. Horizontal strings
    /// go further (<see cref="StringPlacement"/>): what the second glyph works out also places it.
    /// </remarks>
    private readonly record struct LinearMetrics(PdfPoint Direction, double EffectiveSize, double SpaceWidth)
    {
        public static LinearMetrics Of(PdfFont font, Matrix toUser, double size, double scaling) => new(
            Normalize(font.IsVertical ? toUser.TransformVector(0, -1) : toUser.TransformVector(scaling < 0 ? -1 : 1, 0)),
            Math.Abs(size) * Length(toUser.TransformVector(0, 1)),
            font.SpaceAdvance * Math.Abs(size * scaling) * Length(toUser.TransformVector(1, 0)));
    }

    /// <summary>The index of the font's base name in <see cref="FontNames"/>, added on first use.</summary>
    private int FontIndexOf(PdfFont font)
    {
        if (!ReferenceEquals(font, _lastFont))
        {
            if (!_fontIndices.TryGetValue(font, out _lastFontIndex))
            {
                _lastFontIndex = _fontNames.Count;
                _fontIndices[font] = _lastFontIndex;
                _fontNames.Add(font.BaseName);
            }

            _lastFont = font;
        }

        return _lastFontIndex;
    }

    private (PdfQuad Quad, PdfPoint BaselineEnd) PlaceHorizontal(PdfFont font, Matrix toUser, double advance, double size, double scaling, double spacing)
    {
        var width = advance * size * scaling;
        var bottom = _state.Rise + (font.Descent * size);
        var top = _state.Rise + (font.Ascent * size);
        var quad = new PdfQuad(toUser.Transform(0, bottom), toUser.Transform(width, bottom), toUser.Transform(width, top), toUser.Transform(0, top));
        _textMatrix = Matrix.Translation(((advance * size) + spacing) * scaling, 0).Multiply(_textMatrix);
        return (quad, toUser.Transform(width, 0));
    }

    private (PdfQuad Quad, PdfPoint BaselineEnd) PlaceVertical(PdfFont font, CharCode code, Matrix toUser, double advance, double size, double spacing)
    {
        var verticalAdvance = font.GetVerticalAdvance(code) * size;
        var half = advance * size / 2;
        var rise = _state.Rise;
        var quad = new PdfQuad(toUser.Transform(-half, verticalAdvance + rise), toUser.Transform(half, verticalAdvance + rise), toUser.Transform(half, rise), toUser.Transform(-half, rise));
        _textMatrix = Matrix.Translation(0, verticalAdvance + spacing).Multiply(_textMatrix);
        return (quad, toUser.Transform(0, verticalAdvance));
    }

    private static bool IsFinite(PdfPoint point) => double.IsFinite(point.X) && double.IsFinite(point.Y);

    private static double Length(PdfPoint vector) => Math.Sqrt((vector.X * vector.X) + (vector.Y * vector.Y));

    private static PdfPoint Normalize(PdfPoint vector)
    {
        var length = Length(vector);
        return length > 1e-9 && double.IsFinite(length) ? new PdfPoint(vector.X / length, vector.Y / length) : new PdfPoint(1, 0);
    }
}
