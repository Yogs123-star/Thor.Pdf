// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace Thor.Pdf.Benchmarks;

/// <summary>Ways <see cref="BenchmarkPdfBuilder.BuildCompressed"/> can damage a file, as broken writers and truncated downloads do.</summary>
[Flags]
internal enum PdfDamage
{
    /// <summary>A well-formed file.</summary>
    None = 0,

    /// <summary>Every stream declares a /Length a few bytes too long, so readers must look for <c>endstream</c>.</summary>
    WrongStreamLengths = 1,

    /// <summary>The file stops where the xref stream starts: no cross-reference data, no <c>startxref</c>.</summary>
    MissingXref = 2,
}

/// <summary>
/// Writes the benchmark documents. Kept apart from the test builder so that the measured files never change when a
/// test needs a new feature.
/// </summary>
internal sealed class BenchmarkPdfBuilder
{
    private const int ObjectsPerStream = 100;

    private readonly List<(string Body, byte[]? Data)> _objects = [];

    /// <summary>Adds an object whose body is PDF syntax, and returns its object number.</summary>
    public int Add(string body)
    {
        _objects.Add((body, null));
        return _objects.Count;
    }

    /// <summary>Adds a Flate-compressed stream. <paramref name="entries"/> go in its dictionary after /Length and /Filter.</summary>
    public int AddStream(byte[] data, string entries = "")
    {
        _objects.Add((entries, Deflate(data)));
        return _objects.Count;
    }

    /// <summary>Reserves an object number to fill later with <see cref="Set"/>.</summary>
    public int Reserve() => Add("null");

    public void Set(int number, string body) => _objects[number - 1] = (body, null);

    /// <summary>Writes every object at the top level, indexed by a classic xref table and trailer.</summary>
    public byte[] BuildClassic(int root)
    {
        var output = new MemoryStream();
        Append(output, "%PDF-1.7\n");
        var offsets = new long[_objects.Count];
        for (var i = 0; i < _objects.Count; i++)
        {
            offsets[i] = output.Position;
            WriteObject(output, i + 1, _objects[i], lengthError: 0);
        }

        var xref = output.Position;
        Append(output, Invariant($"xref\n0 {_objects.Count + 1}\n0000000000 65535 f \n"));
        foreach (var offset in offsets)
        {
            Append(output, Invariant($"{offset:D10} 00000 n \n"));
        }

        Append(output, Invariant($"trailer\n<< /Size {_objects.Count + 1} /Root {root} 0 R >>\nstartxref\n{xref}\n%%EOF\n"));
        return output.ToArray();
    }

    /// <summary>
    /// Writes streams at the top level and packs the other objects by hundreds into object streams, indexed by a
    /// compressed xref stream with a PNG predictor, as PDF 1.5 writers do.
    /// </summary>
    public byte[] BuildCompressed(int root, PdfDamage damage = PdfDamage.None)
    {
        var lengthError = damage.HasFlag(PdfDamage.WrongStreamLengths) ? 7 : 0;
        var packed = Enumerable.Range(1, _objects.Count).Where(number => _objects[number - 1].Data is null).ToList();
        var streamCount = (packed.Count + ObjectsPerStream - 1) / ObjectsPerStream;
        var xrefNumber = _objects.Count + streamCount + 1;
        var rows = new (byte Type, long Offset, int Index)[xrefNumber + 1];
        rows[0] = (0, 0, 65535);
        var output = new MemoryStream();
        Append(output, "%PDF-1.7\n");
        for (var number = 1; number <= _objects.Count; number++)
        {
            if (_objects[number - 1].Data is not null)
            {
                rows[number] = (1, output.Position, 0);
                WriteObject(output, number, _objects[number - 1], lengthError);
            }
        }

        for (var k = 0; k < streamCount; k++)
        {
            var streamNumber = _objects.Count + 1 + k;
            var chunk = packed.GetRange(k * ObjectsPerStream, Math.Min(ObjectsPerStream, packed.Count - (k * ObjectsPerStream)));
            for (var j = 0; j < chunk.Count; j++)
            {
                rows[chunk[j]] = (2, streamNumber, j);
            }

            rows[streamNumber] = (1, output.Position, 0);
            WriteObject(output, streamNumber, PackObjectStream(chunk), lengthError);
        }

        if (damage.HasFlag(PdfDamage.MissingXref))
        {
            return output.ToArray();
        }

        rows[xrefNumber] = (1, output.Position, 0);
        var xrefEntries = Invariant($"/Type /XRef /Size {xrefNumber + 1} /W [1 4 2] /Root {root} 0 R /DecodeParms << /Predictor 12 /Columns 7 >>");
        WriteObject(output, xrefNumber, (xrefEntries, Deflate(PngUpPredict(rows))), lengthError);
        Append(output, Invariant($"startxref\n{rows[xrefNumber].Offset}\n%%EOF\n"));
        return output.ToArray();
    }

    internal static byte[] Deflate(byte[] data)
    {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.Fastest, leaveOpen: true))
        {
            zlib.Write(data);
        }

        return output.ToArray();
    }

    internal static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

    /// <summary>Indirect references to the given objects, separated by spaces, as in a /Kids array.</summary>
    internal static string References(IEnumerable<int> numbers) => string.Join(' ', numbers.Select(number => Invariant($"{number} 0 R")));

    private (string Body, byte[] Data) PackObjectStream(List<int> numbers)
    {
        var header = new StringBuilder();
        var bodies = new StringBuilder();
        foreach (var number in numbers)
        {
            header.Append(CultureInfo.InvariantCulture, $"{number} {bodies.Length} ");
            bodies.Append(_objects[number - 1].Body).Append('\n');
        }

        var data = Encoding.Latin1.GetBytes(header.ToString() + bodies);
        return (Invariant($"/Type /ObjStm /N {numbers.Count} /First {header.Length}"), Deflate(data));
    }

    /// <summary>Encodes xref stream rows of widths 1, 4 and 2 with the PNG Up predictor (ISO 32000-1, 7.4.4.4).</summary>
    private static byte[] PngUpPredict((byte Type, long Offset, int Index)[] rows)
    {
        const int Columns = 7;
        var output = new byte[rows.Length * (Columns + 1)];
        var previous = new byte[Columns];
        var row = new byte[Columns];
        for (var r = 0; r < rows.Length; r++)
        {
            var (type, offset, index) = rows[r];
            row[0] = type;
            for (var b = 0; b < 4; b++)
            {
                row[1 + b] = (byte)(offset >> (8 * (3 - b)));
            }

            row[5] = (byte)(index >> 8);
            row[6] = (byte)index;
            output[r * (Columns + 1)] = 2;
            for (var c = 0; c < Columns; c++)
            {
                output[(r * (Columns + 1)) + 1 + c] = (byte)(row[c] - previous[c]);
            }

            (previous, row) = (row, previous);
        }

        return output;
    }

    private static void WriteObject(MemoryStream output, int number, (string Body, byte[]? Data) value, int lengthError)
    {
        if (value.Data is null)
        {
            Append(output, Invariant($"{number} 0 obj\n{value.Body}\nendobj\n"));
            return;
        }

        var entries = value.Body.Length > 0 ? " " + value.Body : string.Empty;
        Append(output, Invariant($"{number} 0 obj\n<< /Length {value.Data.Length + lengthError} /Filter /FlateDecode{entries} >>\nstream\n"));
        output.Write(value.Data);
        Append(output, "\nendstream\nendobj\n");
    }

    private static void Append(MemoryStream output, string text) => output.Write(Encoding.Latin1.GetBytes(text));
}
