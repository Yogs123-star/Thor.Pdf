// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using Thor.Pdf.Objects;

namespace Thor.Pdf.Parsing;

/// <summary>Builds PDF objects from lexer tokens (ISO 32000-1, 7.3).</summary>
internal sealed class PdfObjectParser
{
    /// <summary>Deepest array or dictionary nesting accepted, to keep malicious files from exhausting the stack.</summary>
    public const int MaxNestingDepth = 256;

    private static readonly byte[] EndStreamKeyword = "endstream"u8.ToArray();
    private static readonly byte[] EndObjKeyword = "endobj"u8.ToArray();

    private readonly PdfLexer _lexer;
    private readonly bool _allowReferences;
    private readonly Func<PdfReference, PdfObject?>? _lengthResolver;
    private readonly IStreamEndLocator? _streamEnds;
    private List<List<PdfObject>>? _arrayItems;

    public PdfObjectParser(PdfLexer lexer, bool allowReferences = true, Func<PdfReference, PdfObject?>? lengthResolver = null, IStreamEndLocator? streamEnds = null)
    {
        _lexer = lexer;
        _allowReferences = allowReferences;
        _lengthResolver = lengthResolver;
        _streamEnds = streamEnds;
    }

    public PdfLexer Lexer => _lexer;

    public PdfObject ReadObject() => ReadObject(_lexer.Next(), 0);

    public PdfObject ReadObject(PdfToken first) => ReadObject(first, 0);

    /// <summary>Reads <c>n g obj ... endobj</c> at the current position.</summary>
    public (ObjectId Id, PdfObject Value) ReadIndirectObject()
    {
        var number = _lexer.Next();
        var generation = _lexer.Next();
        var keyword = _lexer.Next();
        if (number.Kind != PdfTokenKind.Integer || generation.Kind != PdfTokenKind.Integer || !keyword.IsKeyword("obj"))
        {
            throw new PdfParseException(string.Create(CultureInfo.InvariantCulture, $"Expected an object header at offset {number.Offset}."));
        }

        var id = new ObjectId(checked((int)number.Number), checked((int)generation.Number));
        var value = ReadObject();
        if (_lexer.Peek().IsKeyword("endobj"))
        {
            _lexer.Next();
        }

        return (id, value);
    }

    /// <summary>Reads the object that starts with <paramref name="token"/>, nested <paramref name="depth"/> levels deep in an array or dictionary.</summary>
    public PdfObject ReadObject(PdfToken token, int depth)
    {
        if (depth > MaxNestingDepth)
        {
            throw new PdfLimitExceededException(string.Create(CultureInfo.InvariantCulture, $"Objects are nested deeper than {MaxNestingDepth} levels."));
        }

        return token.Kind switch
        {
            PdfTokenKind.Integer => _allowReferences ? ReadNumberOrReference(token) : PdfNumber.Integer(token.Number),
            PdfTokenKind.Real => new PdfNumber(token.Number, false),
            PdfTokenKind.Name => new PdfName(token.Text!),
            PdfTokenKind.LiteralString => new PdfString(token.Bytes!, false),
            PdfTokenKind.HexString => new PdfString(token.Bytes!, true),
            PdfTokenKind.ArrayStart => ReadArray(depth),
            PdfTokenKind.DictionaryStart => ReadDictionaryOrStream(depth),
            PdfTokenKind.Keyword => ReadKeyword(token.Text!),
            PdfTokenKind.EndOfInput => PdfNull.Instance,
            PdfTokenKind.ArrayEnd => new PdfKeyword("]"),
            PdfTokenKind.DictionaryEnd => new PdfKeyword(">>"),
            PdfTokenKind.ProcedureStart => new PdfKeyword("{"),
            PdfTokenKind.ProcedureEnd => new PdfKeyword("}"),
            _ => PdfNull.Instance,
        };
    }

    private static PdfObject ReadKeyword(string text) => text switch
    {
        "true" => PdfBoolean.True,
        "false" => PdfBoolean.False,
        "null" => PdfNull.Instance,
        _ => new PdfKeyword(text),
    };

    private PdfObject ReadNumberOrReference(PdfToken first)
    {
        var saved = _lexer.Position;
        var second = _lexer.Next();
        if (CanStartReference(first, second))
        {
            var third = _lexer.Next();
            if (third.IsKeyword("R"))
            {
                return new PdfReference(new ObjectId((int)first.Number, (int)second.Number));
            }
        }

        _lexer.Position = saved;
        return PdfNumber.Integer(first.Number);
    }

    private static bool CanStartReference(PdfToken first, PdfToken second) =>
        second.Kind == PdfTokenKind.Integer && first.Number >= 0 && second.Number >= 0 && first.Number <= int.MaxValue && second.Number <= int.MaxValue;

    private PdfArray ReadArray(int depth)
    {
        var items = ArrayItems(depth);
        var token = _lexer.Next();
        while (token.Kind is not (PdfTokenKind.ArrayEnd or PdfTokenKind.EndOfInput))
        {
            if (token.Kind == PdfTokenKind.Integer && _allowReferences && depth < MaxNestingDepth)
            {
                token = ReadIntegerOrReference(token, items);
                continue;
            }

            if (token.Kind != PdfTokenKind.DictionaryEnd)
            {
                items.Add(ReadObject(token, depth + 1));
            }

            token = _lexer.Next();
        }

        PdfArray array = new([.. items]);
        items.Clear();
        return array;
    }

    /// <summary>
    /// Adds the array item that starts with the integer <paramref name="first"/>, a number or a reference, and returns
    /// the token after it. The tokens read ahead to look for <c>n g R</c> are kept rather than read again: in a run of
    /// numbers such as <c>/Widths</c>, each one used to be read three times (OPT-25).
    /// </summary>
    private PdfToken ReadIntegerOrReference(PdfToken first, List<PdfObject> items)
    {
        var second = _lexer.Next();
        while (CanStartReference(first, second))
        {
            var third = _lexer.Next();
            if (third.IsKeyword("R"))
            {
                items.Add(new PdfReference(new ObjectId((int)first.Number, (int)second.Number)));
                return _lexer.Next();
            }

            items.Add(PdfNumber.Integer(first.Number));
            (first, second) = (second, third);
        }

        items.Add(PdfNumber.Integer(first.Number));
        return second;
    }

    /// <summary>
    /// The list that collects the items of an array at <paramref name="depth"/>, empty. One list per depth is reused
    /// for every array the parser reads, so that a content stream full of <c>TJ</c> arrays does not grow a list for
    /// each; only the final array, at its exact size, is allocated. The list is emptied here too, in case an exception
    /// cut the previous array at this depth short.
    /// </summary>
    private List<PdfObject> ArrayItems(int depth)
    {
        _arrayItems ??= [];
        while (_arrayItems.Count <= depth)
        {
            _arrayItems.Add([]);
        }

        var items = _arrayItems[depth];
        items.Clear();
        return items;
    }

    private PdfObject ReadDictionaryOrStream(int depth)
    {
        var entries = new Dictionary<string, PdfObject>(StringComparer.Ordinal);
        while (true)
        {
            var token = _lexer.Next();
            if (token.Kind is PdfTokenKind.DictionaryEnd or PdfTokenKind.EndOfInput)
            {
                break;
            }

            if (token.Kind != PdfTokenKind.Name)
            {
                if (token.Kind == PdfTokenKind.Keyword && token.Text is "endobj" or "stream" or "obj")
                {
                    // Missing ">>": give the keyword back to the caller.
                    _lexer.Position = token.Offset;
                    break;
                }

                continue;
            }

            var valueToken = _lexer.Next();
            if (valueToken.Kind is PdfTokenKind.DictionaryEnd or PdfTokenKind.EndOfInput)
            {
                break;
            }

            var value = ReadObject(valueToken, depth + 1);
            if (value is not PdfNull)
            {
                entries[token.Text!] = value;
            }
        }

        var dictionary = new PdfDictionary(entries);
        var saved = _lexer.Position;
        if (_lexer.Next().IsKeyword("stream"))
        {
            return ReadStreamBody(dictionary);
        }

        _lexer.Position = saved;
        return dictionary;
    }

    private PdfStream ReadStreamBody(PdfDictionary dictionary)
    {
        var data = _lexer.Data;
        var span = data.Span;
        var position = _lexer.Position;
        while (position < span.Length && span[position] is 0x20 or 0x09)
        {
            position++;
        }

        if (position < span.Length && span[position] == 0x0D)
        {
            position++;
        }

        if (position < span.Length && span[position] == 0x0A)
        {
            position++;
        }

        var dataStart = position;
        var declared = ResolveLength(dictionary.Get("Length"));
        if (declared is { } length && length >= 0 && dataStart + length <= span.Length
            && KeywordFollows(span, (int)(dataStart + length), EndStreamKeyword, out var afterKeyword))
        {
            _lexer.Position = afterKeyword;
            return new PdfStream(dictionary, data.Slice(dataStart, (int)length));
        }

        var end = _streamEnds?.FindEndStream(dataStart) ?? IndexOf(span, EndStreamKeyword, dataStart);
        var keywordLength = EndStreamKeyword.Length;
        if (end < 0)
        {
            end = _streamEnds?.FindEndObj(dataStart) ?? IndexOf(span, EndObjKeyword, dataStart);
            keywordLength = 0;
        }

        if (end < 0)
        {
            _lexer.Position = span.Length;
            return new PdfStream(dictionary, data[dataStart..]);
        }

        _lexer.Position = end + keywordLength;
        var dataEnd = end;
        if (dataEnd > dataStart && span[dataEnd - 1] == 0x0A)
        {
            dataEnd--;
        }

        if (dataEnd > dataStart && span[dataEnd - 1] == 0x0D)
        {
            dataEnd--;
        }

        return new PdfStream(dictionary, data[dataStart..dataEnd]);
    }

    private long? ResolveLength(PdfObject? lengthObject)
    {
        var resolved = lengthObject is PdfReference reference ? _lengthResolver?.Invoke(reference) : lengthObject;
        return resolved is PdfNumber number ? number.LongValue : null;
    }

    private static bool KeywordFollows(ReadOnlySpan<byte> span, int position, ReadOnlySpan<byte> keyword, out int afterKeyword)
    {
        while (position < span.Length && PdfLexer.IsWhitespace(span[position]))
        {
            position++;
        }

        afterKeyword = position + keyword.Length;
        return position + keyword.Length <= span.Length && span.Slice(position, keyword.Length).SequenceEqual(keyword);
    }

    internal static int IndexOf(ReadOnlySpan<byte> span, ReadOnlySpan<byte> value, int start)
    {
        if (start >= span.Length)
        {
            return -1;
        }

        var index = span[start..].IndexOf(value);
        return index < 0 ? -1 : start + index;
    }
}
