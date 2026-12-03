// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using System.Text;
using Thor.Pdf.Fonts;
using Thor.Pdf.Geometry;
using Thor.Pdf.Text;

namespace Thor.Pdf.Redaction;

/// <summary>Text showing operators (ISO 32000-1, 9.4.3), glyphs placed as the text interpreter places them.</summary>
internal sealed partial class ContentRedactor
{
    private readonly List<CharCode> _codes = [];
    private readonly List<(CharCode Code, double Displacement, bool Hit)> _placed = [];

    private void ShowText(ContentStreamReader reader, ReadOnlyMemory<byte> original)
    {
        var o = reader.Operands;
        var prefix = string.Empty;
        ReadOnlySpan<ContentOperand> items;
        switch (reader.Operator)
        {
            case "TJ" when o.Length > 0 && o[^1].Kind == ContentOperandKind.Array:
                items = reader.Items(o[^1]);
                break;
            case "Tj" when o.Length > 0:
                items = o[^1..];
                break;
            case "'":
                MoveLine(0, -_state.Leading);
                prefix = "T* ";
                items = o.Length > 0 ? o[^1..] : [];
                break;
            case "\"" when o.Length >= 3:
                _state = _state with { WordSpacing = Number(o, 0), CharSpacing = Number(o, 1) };
                MoveLine(0, -_state.Leading);
                prefix = string.Create(CultureInfo.InvariantCulture, $"{Format(Number(o, 0))} Tw {Format(Number(o, 1))} Tc T* ");
                items = o[2..3];
                break;
            default:
                Copy(original); // Shows nothing.
                return;
        }

        _state = _state.Font is null ? _state with { Font = SimpleFont.Fallback } : _state;
        var array = new TextArray();
        var hit = false;
        foreach (var item in items)
        {
            if (item.IsNumber)
            {
                if (double.IsFinite(item.Number))
                {
                    Shift(item.Number);
                    array.AddShift(item.Number);
                }
            }
            else if (item.Kind == ContentOperandKind.String)
            {
                hit |= PlaceString(reader.Bytes(item), array);
            }
        }

        if (!hit)
        {
            Copy(original);
            return;
        }

        MarkRemoved();
        Write(prefix + "[" + array.Finish() + "] TJ");
    }

    /// <summary>Places the glyphs of one string and adds those kept to <paramref name="array"/>; true when one was under an area.</summary>
    private bool PlaceString(ReadOnlySpan<byte> bytes, TextArray array)
    {
        var font = _state.Font!;
        _codes.Clear();
        font.ReadCodes(bytes, _codes);
        _placed.Clear();
        var hit = false;
        var length = 0;
        foreach (var code in _codes)
        {
            var (box, displacement) = Place(font, code);
            var glyphHit = IsFinite(box) && _context.Hits(box);
            hit |= glyphHit;
            length += code.Length;
            _placed.Add((code, displacement, glyphHit));
        }

        // Codes that do not add up to the bytes cannot be written back one by one: the string stays whole, or goes whole.
        var exact = length == bytes.Length;
        if (!hit && !exact)
        {
            array.AddBytes(bytes);
            return false;
        }

        foreach (var (code, displacement, glyphHit) in _placed)
        {
            if (glyphHit || !exact)
            {
                // The string moves by what the glyph moved it. shortcut: at font size 0 only Tc and Tw move it, which
                // a TJ number cannot do; the glyphs after it then shift, unseen at that size.
                if (_state.FontSize != 0 && double.IsFinite(displacement))
                {
                    array.AddShift(-1000 * displacement / _state.FontSize);
                }
            }
            else
            {
                array.AddCode(code);
            }
        }

        return hit;
    }

    /// <summary>The box of a glyph, as text extraction finds it, and its displacement before horizontal scaling; moves the text matrix past it.</summary>
    private (PdfRectangle Box, double Displacement) Place(PdfFont font, CharCode code)
    {
        var size = _state.FontSize;
        var toUser = _textMatrix.Multiply(_state.Ctm);
        var advance = font.GetAdvance(code);
        var spacing = _state.CharSpacing + (code is { Length: 1, Value: 32 } ? _state.WordSpacing : 0);
        if (font.IsVertical)
        {
            var verticalAdvance = font.GetVerticalAdvance(code) * size;
            var half = advance * size / 2;
            var box = RedactionContext.Bounds(toUser, -half, _state.Rise, half, verticalAdvance + _state.Rise);
            _textMatrix = Matrix.Translation(0, verticalAdvance + spacing).Multiply(_textMatrix);
            return (box, verticalAdvance + spacing);
        }

        var scaling = _state.HorizontalScaling;
        var bottom = _state.Rise + (font.Descent * size);
        var top = _state.Rise + (font.Ascent * size);
        var horizontal = RedactionContext.Bounds(toUser, 0, bottom, advance * size * scaling, top);
        _textMatrix = Matrix.Translation(((advance * size) + spacing) * scaling, 0).Multiply(_textMatrix);
        return (horizontal, (advance * size) + spacing);
    }

    /// <summary>Moves the text matrix by a number of a <c>TJ</c> array.</summary>
    private void Shift(double number)
    {
        var shift = number / 1000 * _state.FontSize;
        _textMatrix = (_state.Font?.IsVertical == true
            ? Matrix.Translation(0, -shift)
            : Matrix.Translation(-shift * _state.HorizontalScaling, 0)).Multiply(_textMatrix);
    }

    private static bool IsFinite(PdfRectangle box) =>
        double.IsFinite(box.Left) && double.IsFinite(box.Right) && double.IsFinite(box.Bottom) && double.IsFinite(box.Top);

    /// <summary>The body of a <c>TJ</c> array being written: kept codes as hex strings, shifts merged into one number between them.</summary>
    private sealed class TextArray
    {
        private readonly StringBuilder _text = new();
        private double _shift;
        private bool _inString;

        public void AddShift(double number) => _shift += number;

        public void AddCode(CharCode code)
        {
            Open();
            for (var i = code.Length - 1; i >= 0; i--)
            {
                _text.Append(((code.Value >> (8 * i)) & 0xFF).ToString("X2", CultureInfo.InvariantCulture));
            }
        }

        public void AddBytes(ReadOnlySpan<byte> bytes)
        {
            Open();
            _text.Append(Convert.ToHexString(bytes));
        }

        public string Finish()
        {
            Close();
            WriteShift();
            return _text.ToString();
        }

        private void Open()
        {
            if (_shift != 0)
            {
                Close();
                WriteShift();
            }

            if (!_inString)
            {
                _text.Append('<');
                _inString = true;
            }
        }

        private void Close()
        {
            if (_inString)
            {
                _text.Append("> ");
                _inString = false;
            }
        }

        private void WriteShift()
        {
            if (_shift != 0)
            {
                _text.Append(Format(_shift)).Append(' ');
                _shift = 0;
            }
        }
    }
}
