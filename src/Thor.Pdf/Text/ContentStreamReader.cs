// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Thor.Pdf.Objects;
using Thor.Pdf.Parsing;

namespace Thor.Pdf.Text;

/// <summary>What a <see cref="ContentOperand"/> holds.</summary>
internal enum ContentOperandKind : byte
{
    Number,
    Object,
    String,
    Array,
}

/// <summary>
/// One operand of a content stream operator (ISO 32000-1, 7.8.2): a number, kept as a value; a string or an array,
/// kept in buffers of the <see cref="ContentStreamReader"/>; or another object.
/// </summary>
/// <param name="Kind">What the operand holds.</param>
/// <param name="Number">The value of a numeric operand; 0 for any other.</param>
/// <param name="Object">An operand of kind <see cref="ContentOperandKind.Object"/> (name, dictionary, boolean or null); null for any other.</param>
/// <param name="Start">Where the bytes of a string, or the items of an array, start in the buffers of the reader.</param>
/// <param name="Length">How many bytes, or items, follow <paramref name="Start"/>.</param>
internal readonly record struct ContentOperand(ContentOperandKind Kind, double Number, PdfObject? Object, int Start = 0, int Length = 0)
{
    public bool IsNumber => Kind == ContentOperandKind.Number;
}

/// <summary>
/// Reads a content stream one operation at a time and skips inline image data. The operands of the current operation
/// live in a buffer reused from one operation to the next, numbers stay values, and the bytes of strings and the items
/// of arrays go to two more reused buffers, so that reading allocates nothing per operator. Names and dictionaries are
/// still objects. Reads the <see cref="PdfToken"/> fields <see cref="PdfToken.Kind"/>, <see cref="PdfToken.Text"/> and
/// <see cref="PdfToken.Number"/> only; strings go to the bytes buffer through
/// <see cref="PdfLexer.Next(List{byte})"/>, everything else through <see cref="PdfObjectParser"/>.
/// </summary>
internal sealed class ContentStreamReader
{
    private const int MaxOperands = 4096;

    private readonly PdfLexer _lexer;
    private readonly PdfObjectParser _parser;
    private readonly List<byte> _bytes = [];
    // Made on the first array: a form that has none (often nested by thousands) does not pay for it.
    private List<ContentOperand>? _items;
    private ContentOperand[] _operands = new ContentOperand[8];
    private int _count;

    public ContentStreamReader(byte[] content)
    {
        _lexer = new PdfLexer(content);
        _parser = new PdfObjectParser(_lexer, allowReferences: false);
    }

    /// <summary>The operator read last.</summary>
    public string Operator { get; private set; } = string.Empty;

    /// <summary>
    /// When true, an inline image is reported as an operation of its own, operator <c>BI</c> without operands, its
    /// bytes from <see cref="OperationStart"/> to <see cref="OperationEnd"/>; otherwise it is skipped.
    /// </summary>
    public bool ReportInlineImages { get; init; }

    /// <summary>Where the operation read last starts in the content: its first operand, or its operator.</summary>
    public int OperationStart { get; private set; }

    /// <summary>Where the operation read last ends in the content, just past its operator.</summary>
    public int OperationEnd => _lexer.Position;

    /// <summary>The operands of <see cref="Operator"/>. Valid until the next call to <see cref="Read"/>.</summary>
    public ReadOnlySpan<ContentOperand> Operands => _operands.AsSpan(0, _count);

    /// <summary>The decoded bytes of a string operand. Valid until the next call to <see cref="Read"/>.</summary>
    public ReadOnlySpan<byte> Bytes(ContentOperand text) => CollectionsMarshal.AsSpan(_bytes).Slice(text.Start, text.Length);

    /// <summary>The strings and numbers of an array operand, in order. Valid until the next call to <see cref="Read"/>.</summary>
    public ReadOnlySpan<ContentOperand> Items(ContentOperand array) => CollectionsMarshal.AsSpan(_items).Slice(array.Start, array.Length);

    /// <summary>Reads the next operation; false at the end of the content.</summary>
    public bool Read()
    {
        _count = 0;
        _bytes.Clear();
        _items?.Clear();
        var first = true;
        while (true)
        {
            var start = _bytes.Count;
            var token = _lexer.Next(_bytes);
            if (first)
            {
                OperationStart = token.Offset;
                first = false;
            }

            switch (token.Kind)
            {
                case PdfTokenKind.EndOfInput:
                    return false;
                case PdfTokenKind.Keyword when token.Text is not ("true" or "false" or "null"):
                    if (token.Text != "BI")
                    {
                        Operator = token.Text!;
                        return true;
                    }

                    SkipInlineImage(_lexer, _parser);
                    _count = 0;
                    if (ReportInlineImages)
                    {
                        OperationStart = token.Offset;
                        Operator = "BI";
                        return true;
                    }

                    first = true;
                    continue;
                default:
                    ReadOperand(token, start);
                    continue;
            }
        }
    }

    // Out of Read, so that an operator without operands (q, Q, BT...) does not pay for the operand temporaries.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void ReadOperand(PdfToken token, int start)
    {
        switch (token.Kind)
        {
            case PdfTokenKind.LiteralString or PdfTokenKind.HexString:
                Add(Text(start));
                return;
            case PdfTokenKind.Integer or PdfTokenKind.Real:
                Add(new ContentOperand(ContentOperandKind.Number, token.Number, null));
                return;
            case PdfTokenKind.ArrayStart:
                Add(ReadArray());
                return;
        }

        var operand = _parser.ReadObject(token);
        if (operand is not PdfKeyword)
        {
            Add(new ContentOperand(ContentOperandKind.Object, 0, operand));
        }
    }

    /// <summary>The string just decoded at the end of the bytes buffer, from <paramref name="start"/>.</summary>
    private ContentOperand Text(int start) => new(ContentOperandKind.String, 0, null, start, _bytes.Count - start);

    /// <summary>
    /// Reads an array from just after its '[' up to its ']' (or the end), as <see cref="PdfObjectParser"/> would. Its
    /// strings and numbers go to the items buffer, in order; anything else, nested arrays included, is read and
    /// dropped: only <c>TJ</c> takes an array, and it shows strings and moves by numbers only.
    /// </summary>
    private ContentOperand ReadArray()
    {
        _items ??= [];
        var start = _items.Count;
        while (true)
        {
            var bytesStart = _bytes.Count;
            var token = _lexer.Next(_bytes);
            switch (token.Kind)
            {
                case PdfTokenKind.ArrayEnd or PdfTokenKind.EndOfInput:
                    return new ContentOperand(ContentOperandKind.Array, 0, null, start, _items.Count - start);
                case PdfTokenKind.LiteralString or PdfTokenKind.HexString:
                    _items.Add(Text(bytesStart));
                    break;
                case PdfTokenKind.Integer or PdfTokenKind.Real:
                    _items.Add(new ContentOperand(ContentOperandKind.Number, token.Number, null));
                    break;
                case PdfTokenKind.DictionaryEnd:
                    break;
                default:
                    _parser.ReadObject(token, 1);
                    break;
            }
        }
    }

    private void Add(ContentOperand operand)
    {
        if (_count >= MaxOperands)
        {
            // Garbage rather than content: no operator takes that many operands.
            _count = 0;
        }

        if (_count == _operands.Length)
        {
            Array.Resize(ref _operands, _operands.Length * 2);
        }

        _operands[_count++] = operand;
    }

    /// <summary>Skips <c>BI ... ID data EI</c>. The data length is taken from /L or /Length when present, else found by searching for EI.</summary>
    private static void SkipInlineImage(PdfLexer lexer, PdfObjectParser parser)
    {
        long? declaredLength = null;
        while (true)
        {
            var token = lexer.Next();
            if (token.Kind == PdfTokenKind.EndOfInput)
            {
                return;
            }

            if (token.IsKeyword("ID"))
            {
                break;
            }

            if (token.Kind == PdfTokenKind.Name)
            {
                var value = parser.ReadObject();
                if (token.Text is "L" or "Length" && value is PdfNumber number)
                {
                    declaredLength = number.LongValue;
                }
            }
        }

        var span = lexer.Data.Span;
        var start = lexer.Position + 1;
        if (declaredLength is { } length && length >= 0 && start + length <= span.Length)
        {
            lexer.Position = (int)(start + length);
            if (lexer.Peek().IsKeyword("EI"))
            {
                lexer.Next();
                return;
            }
        }

        for (var i = start; i + 1 < span.Length; i++)
        {
            if (span[i] == (byte)'E' && span[i + 1] == (byte)'I' && PdfLexer.IsWhitespace(span[i - 1])
                && (i + 2 >= span.Length || PdfLexer.IsWhitespace(span[i + 2])))
            {
                lexer.Position = i + 2;
                return;
            }
        }

        lexer.Position = span.Length;
    }
}
