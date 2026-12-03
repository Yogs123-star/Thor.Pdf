// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Thor.Pdf.Objects;

namespace Thor.Pdf.Parsing;

/// <summary>The decoded content of an object stream (ISO 32000-1, 7.5.7).</summary>
internal sealed class ObjectStreamContent
{
    private readonly byte[] _data;
    private readonly int _first;

    private ObjectStreamContent(byte[] data, int first, (int Number, int Offset)[] index)
    {
        _data = data;
        _first = first;
        Index = index;
    }

    public (int Number, int Offset)[] Index { get; }

    public static ObjectStreamContent? Parse(PdfStream stream, byte[] data, IPdfObjectResolver resolver)
    {
        var count = stream.Dictionary.GetInt("N", resolver, -1);
        var first = stream.Dictionary.GetInt("First", resolver, -1);
        if (count < 0 || first < 0 || first > data.Length)
        {
            return null;
        }

        var lexer = new PdfLexer(data);
        var index = new List<(int, int)>(Math.Min(count, 100_000));
        for (var i = 0; i < count; i++)
        {
            var number = lexer.Next();
            var offset = lexer.Next();
            if (number.Kind != PdfTokenKind.Integer || offset.Kind != PdfTokenKind.Integer)
            {
                break;
            }

            index.Add(((int)number.Number, (int)offset.Number));
        }

        return new ObjectStreamContent(data, first, [.. index]);
    }

    /// <summary>The objects of this stream whose bytes hold <paramref name="keyword"/> (see <see cref="ObjectStarts"/>).</summary>
    public HashSet<int> ObjectsHolding(byte[] keyword) =>
        new ObjectStarts(Array.ConvertAll(Index, entry => (long)_first + entry.Offset), Array.ConvertAll(Index, entry => entry.Number)).Holding(_data, keyword);

    public PdfObject? Read(int number, int indexHint)
    {
        var position = -1;
        if (indexHint >= 0 && indexHint < Index.Length && Index[indexHint].Number == number)
        {
            position = Index[indexHint].Offset;
        }
        else
        {
            foreach (var (candidate, offset) in Index)
            {
                if (candidate == number)
                {
                    position = offset;
                    break;
                }
            }
        }

        var start = (long)_first + position;
        if (position < 0 || start >= _data.Length)
        {
            return null;
        }

        var lexer = new PdfLexer(_data) { Position = (int)start };
        return new PdfObjectParser(lexer).ReadObject();
    }
}
