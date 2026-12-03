// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace Thor.Pdf.Tests.TestSupport;

/// <summary>How the test builder writes cross-reference data.</summary>
internal enum XrefStyle
{
    /// <summary>A classic <c>xref</c> table and <c>trailer</c>.</summary>
    Classic,

    /// <summary>A compressed cross-reference stream, with every non-stream object packed in an object stream.</summary>
    StreamWithObjectStreams,
}

/// <summary>Writes small PDF files byte by byte, so tests control every detail of the syntax.</summary>
internal sealed class TestPdfBuilder
{
    private readonly List<TestObject> _objects = [];

    public int Count => _objects.Count;

    /// <summary>Adds an object whose body is PDF syntax, and returns its object number.</summary>
    public int Add(string body)
    {
        _objects.Add(new TestObject(body, null));
        return _objects.Count;
    }

    /// <summary>Adds a stream object. Extra dictionary entries go in <paramref name="dictionary"/> without the brackets.</summary>
    public int AddStream(byte[] data, string dictionary = "", bool compress = false)
    {
        var payload = compress ? Deflate(data) : data;
        var filter = compress ? " /Filter /FlateDecode" : string.Empty;
        var header = string.Create(CultureInfo.InvariantCulture, $"<< /Length {payload.Length}{filter} {dictionary} >>");
        _objects.Add(new TestObject(header, payload));
        return _objects.Count;
    }

    public int AddStream(string text, string dictionary = "", bool compress = false) =>
        AddStream(Encoding.Latin1.GetBytes(text), dictionary, compress);

    /// <summary>Reserves an object number to fill later with <see cref="Set"/>.</summary>
    public int Reserve() => Add("null");

    public void Set(int number, string body) => _objects[number - 1] = new TestObject(body, null);

    public byte[] Build(int root, XrefStyle style = XrefStyle.Classic, string header = "%PDF-1.7\n")
    {
        var output = new MemoryStream();
        Write(output, header + "%âãÏÓ\n");
        return style == XrefStyle.Classic ? BuildClassic(output, root) : BuildWithXrefStream(output, root);
    }

    /// <summary>Appends an incremental update that replaces or adds objects, chained to the previous xref with /Prev.</summary>
    public static byte[] AppendUpdate(byte[] original, int root, int size, IReadOnlyDictionary<int, string> objects)
    {
        var output = new MemoryStream();
        output.Write(original);
        var offsets = new SortedDictionary<int, long>();
        foreach (var (number, body) in objects)
        {
            offsets[number] = output.Position;
            Write(output, string.Create(CultureInfo.InvariantCulture, $"{number} 0 obj\n{body}\nendobj\n"));
        }

        var previous = FindLastStartXref(original);
        var xref = output.Position;
        Write(output, "xref\n");
        foreach (var (number, offset) in offsets)
        {
            Write(output, string.Create(CultureInfo.InvariantCulture, $"{number} 1\n{offset:D10} 00000 n \n"));
        }

        Write(output, string.Create(CultureInfo.InvariantCulture, $"trailer\n<< /Size {Math.Max(size, offsets.Keys.Max() + 1)} /Root {root} 0 R /Prev {previous} >>\nstartxref\n{xref}\n%%EOF\n"));
        return output.ToArray();
    }

    private byte[] BuildClassic(MemoryStream output, int root)
    {
        var offsets = new long[_objects.Count + 1];
        for (var i = 0; i < _objects.Count; i++)
        {
            offsets[i + 1] = output.Position;
            WriteObject(output, i + 1, _objects[i]);
        }

        var xref = output.Position;
        Write(output, string.Create(CultureInfo.InvariantCulture, $"xref\n0 {_objects.Count + 1}\n0000000000 65535 f \n"));
        for (var i = 1; i <= _objects.Count; i++)
        {
            Write(output, string.Create(CultureInfo.InvariantCulture, $"{offsets[i]:D10} 00000 n \n"));
        }

        Write(output, string.Create(CultureInfo.InvariantCulture, $"trailer\n<< /Size {_objects.Count + 1} /Root {root} 0 R >>\nstartxref\n{xref}\n%%EOF\n"));
        return output.ToArray();
    }

    private byte[] BuildWithXrefStream(MemoryStream output, int root)
    {
        var objectStreamNumber = _objects.Count + 1;
        var xrefNumber = _objects.Count + 2;
        var entries = new (byte Type, long Field2, int Field3)[_objects.Count + 3];
        entries[0] = (0, 0, 65535);
        var packed = new List<(int Number, string Body)>();
        for (var i = 0; i < _objects.Count; i++)
        {
            if (_objects[i].Stream is null)
            {
                entries[i + 1] = (2, objectStreamNumber, packed.Count);
                packed.Add((i + 1, _objects[i].Body));
            }
            else
            {
                entries[i + 1] = (1, output.Position, 0);
                WriteObject(output, i + 1, _objects[i]);
            }
        }

        var header = new StringBuilder();
        var bodies = new StringBuilder();
        foreach (var (number, body) in packed)
        {
            header.Append(CultureInfo.InvariantCulture, $"{number} {bodies.Length} ");
            bodies.Append(body).Append('\n');
        }

        var headerText = header.ToString();
        var objectStreamData = Deflate(Encoding.Latin1.GetBytes(headerText + bodies));
        entries[objectStreamNumber] = (1, output.Position, 0);
        WriteObject(output, objectStreamNumber, new TestObject(
            string.Create(CultureInfo.InvariantCulture, $"<< /Type /ObjStm /N {packed.Count} /First {headerText.Length} /Length {objectStreamData.Length} /Filter /FlateDecode >>"),
            objectStreamData));

        var xrefOffset = output.Position;
        entries[xrefNumber] = (1, xrefOffset, 0);
        var rows = entries.Select(e => new[] { e.Type, (byte)(e.Field2 >> 24), (byte)(e.Field2 >> 16), (byte)(e.Field2 >> 8), (byte)e.Field2, (byte)(e.Field3 >> 8), (byte)e.Field3 }).ToList();
        var xrefData = Deflate(PngUpPredict(rows));
        WriteObject(output, xrefNumber, new TestObject(
            string.Create(CultureInfo.InvariantCulture, $"<< /Type /XRef /Size {entries.Length} /W [1 4 2] /Root {root} 0 R /Length {xrefData.Length} /Filter /FlateDecode /DecodeParms << /Predictor 12 /Columns 7 >> >>"),
            xrefData));
        Write(output, string.Create(CultureInfo.InvariantCulture, $"startxref\n{xrefOffset}\n%%EOF\n"));
        return output.ToArray();
    }

    private static byte[] PngUpPredict(List<byte[]> rows)
    {
        var output = new List<byte>();
        var previous = new byte[rows[0].Length];
        foreach (var row in rows)
        {
            output.Add(2);
            for (var i = 0; i < row.Length; i++)
            {
                output.Add((byte)(row[i] - previous[i]));
            }

            previous = row;
        }

        return [.. output];
    }

    private static void WriteObject(MemoryStream output, int number, TestObject value)
    {
        Write(output, string.Create(CultureInfo.InvariantCulture, $"{number} 0 obj\n{value.Body}\n"));
        if (value.Stream is not null)
        {
            Write(output, "stream\n");
            output.Write(value.Stream);
            Write(output, "\nendstream\n");
        }

        Write(output, "endobj\n");
    }

    private static long FindLastStartXref(byte[] data)
    {
        var text = Encoding.Latin1.GetString(data);
        var index = text.LastIndexOf("startxref", StringComparison.Ordinal);
        var digits = text[(index + 9)..].Trim().Split('\n')[0].Trim();
        return long.Parse(digits, CultureInfo.InvariantCulture);
    }

    internal static byte[] Deflate(byte[] data)
    {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            zlib.Write(data);
        }

        return output.ToArray();
    }

    private static void Write(MemoryStream output, string text) => output.Write(Encoding.Latin1.GetBytes(text));

    private sealed record TestObject(string Body, byte[]? Stream);
}
