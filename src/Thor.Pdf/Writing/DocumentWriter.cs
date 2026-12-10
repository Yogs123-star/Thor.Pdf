// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using Thor.Pdf.Objects;
using Thor.Pdf.Parsing;

namespace Thor.Pdf.Writing;

/// <summary>
/// Writes a whole new file from the objects of a read one: only the objects reached from the trailer, numbered again
/// from 1 in the order they are reached, each written plainly with a classic xref table (ISO 32000-1, 7.5), or, when
/// asked, in object streams with a cross-reference stream (7.5.7, 7.5.8). Earlier versions of an updated file, and objects nothing points to, are left out.
/// </summary>
internal static class DocumentWriter
{
    /// <summary>Most objects in one object stream: enough to compress well, few enough that a reader decodes little for one object.</summary>
    private const int ObjectsPerStream = 100;

    /// <summary>
    /// Writes the document that <paramref name="reader"/> reads to <paramref name="stream"/>, each object taken from
    /// <paramref name="edited"/> when it gives one (it is asked only for the objects reached, before anything is written). An encrypted document is encrypted again with its own encryption
    /// dictionary and file key; the first part of its /ID, which the key depends on, is kept. <paramref name="rootNumber"/>
    /// is the catalog's number when edits gave it one; null to take the trailer's /Root. <paramref name="infoNumber"/> is
    /// the same for /Info. <paramref name="objectStreams"/> puts every object but streams and the encryption dictionary
    /// in object streams, and the cross-reference in a stream. <paramref name="encryption"/>, when given, replaces the
    /// encryption read: a new one, written as a direct dictionary in the trailer, or none. <paramref name="compressStreams"/>
    /// Flate-compresses the streams stored without a filter, XMP metadata aside.
    /// </summary>
    public static void Write(PdfFileReader reader, Func<int, PdfObject?>? edited, int? rootNumber, int? infoNumber, Stream stream, bool objectStreams, CompressionLevel level = CompressionLevel.Optimal, Security.NewEncryption? encryption = null, bool compressStreams = false, bool linearize = false)
    {
        var trailer = reader.Trailer;
        var numbering = new Numbering(reader, edited);
        var encryptor = encryption is null ? reader.Decryptor : encryption.Encryptor;

        // The encryption dictionary, and any object it refers to, is never encrypted (7.6.1): reached first, they are
        // the objects numbered below clearCount. A new one is direct and refers to nothing.
        var encrypt = encryption is not null ? (PdfObject?)encryption.Dictionary ?? PdfNull.Instance
            : encryptor is null ? PdfNull.Instance : numbering.Reach(trailer.Get("Encrypt"));
        var clearCount = numbering.Objects.Count;
        var root = numbering.Reach(rootNumber is { } number ? new PdfReference(new ObjectId(number, 0)) : trailer.Get("Root"));
        var info = numbering.Reach(infoNumber is { } infoAt ? new PdfReference(new ObjectId(infoAt, 0)) : trailer.Get("Info"));
        var firstId = reader.Resolve(trailer.Get("ID")) is PdfArray { Count: > 0 } ids && reader.Resolve(ids[0]) is PdfString id ? id : null;
        if (encryption?.Encryptor is not null)
        {
            // Revision 6 keys do not depend on /ID, but an encrypted file must have one (14.4).
            firstId ??= new PdfString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16), isHex: true);
        }

        var trailerEntries = new TrailerEntries(root, info, encrypt, encryptor is null, firstId, numbering.Map);
        if (compressStreams)
        {
            CompressPlainStreams(numbering.Objects, level);
        }

        using var output = new PdfOutput(stream, hashed: true);
        var version = reader.Version.Length > 0 ? reader.Version : "1.7";
        var minimum = encryption?.Encryptor is not null ? 1.7 : objectStreams ? 1.5 : 0;
        if (double.TryParse(version, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) && parsed < minimum)
        {
            version = minimum.ToString("0.0", CultureInfo.InvariantCulture);
        }

        output.Write("%PDF-" + version + "\n%âãÏÓ\n");
        if (linearize)
        {
            LinearizedWriter.Write(output, numbering.Objects, numbering.Map, root, info, firstId);
        }
        else if (objectStreams)
        {
            WriteCompact(output, numbering, encryptor, clearCount, trailerEntries, level);
        }
        else
        {
            WritePlain(output, numbering, encryptor, clearCount, trailerEntries);
        }

        output.Flush();
    }

    private static void WritePlain(PdfOutput output, Numbering numbering, Security.ObjectDecryptor? encryptor, int clearCount, TrailerEntries trailer)
    {
        var offsets = new long[numbering.Objects.Count];
        for (var i = 0; i < offsets.Length; i++)
        {
            offsets[i] = output.Position;
            WriteObject(output, i + 1, Encrypted(numbering.Objects[i], i, encryptor, clearCount), numbering.Map);
        }

        var xref = output.Position;
        output.Write(string.Create(CultureInfo.InvariantCulture, $"xref\n0 {offsets.Length + 1}\n0000000000 65535 f \n"));
        foreach (var offset in offsets)
        {
            output.Write(string.Create(CultureInfo.InvariantCulture, $"{offset:D10} 00000 n \n"));
        }

        // The second part of /ID changes with the content (14.4): a hash of everything written before the trailer.
        var secondId = new PdfString(output.Hash()[..16], isHex: true);
        output.Write(string.Create(CultureInfo.InvariantCulture, $"trailer\n<</Size {offsets.Length + 1}"));
        trailer.Write(output, secondId);
        output.Write(string.Create(CultureInfo.InvariantCulture, $">>\nstartxref\n{xref}\n%%EOF\n"));
    }

    /// <summary>
    /// Writes streams and the clear objects at the top, every other object in object streams numbered after them, then
    /// the cross-reference stream, numbered last. In an encrypted file the members of an object stream are not
    /// encrypted one by one, the object stream is (7.6.2); the cross-reference stream never is (7.6.1).
    /// </summary>
    private static void WriteCompact(PdfOutput output, Numbering numbering, Security.ObjectDecryptor? encryptor, int clearCount, TrailerEntries trailer, CompressionLevel level)
    {
        var objects = numbering.Objects;
        var packed = new List<int>();

        // Strings encrypted but streams in clear: packing would write the strings in clear, so nothing is packed.
        var mayPack = encryptor?.ProtectsObjectStreams ?? true;
        for (var i = clearCount; i < objects.Count && mayPack; i++)
        {
            if (objects[i] is not PdfStream)
            {
                packed.Add(i);
            }
        }

        var streamCount = (packed.Count + ObjectsPerStream - 1) / ObjectsPerStream;
        var xrefNumber = objects.Count + streamCount + 1;

        // Per object number: the offset of a top-level object, or the object stream's number and the index in it.
        var fields = new (byte Type, long Field2, int Field3)[xrefNumber + 1];
        fields[0] = (0, 0, 65535);
        for (var k = 0; k < packed.Count; k++)
        {
            fields[packed[k] + 1] = (2, objects.Count + (k / ObjectsPerStream) + 1, k % ObjectsPerStream);
        }

        for (var i = 0; i < objects.Count; i++)
        {
            if (fields[i + 1].Type == 0)
            {
                fields[i + 1] = (1, output.Position, 0);
                WriteObject(output, i + 1, Encrypted(objects[i], i, encryptor, clearCount), numbering.Map);
            }
        }

        for (var s = 0; s < streamCount; s++)
        {
            var streamNumber = objects.Count + s + 1;
            var members = packed.GetRange(s * ObjectsPerStream, Math.Min(ObjectsPerStream, packed.Count - (s * ObjectsPerStream)));
            PdfObject objectStream = ObjectStream(members, numbering, level);
            if (encryptor is not null)
            {
                objectStream = encryptor.Encrypt(objectStream, new ObjectId(streamNumber, 0));
            }

            fields[streamNumber] = (1, output.Position, 0);
            WriteObject(output, streamNumber, objectStream, numbering.Map);
        }

        var xref = output.Position;
        fields[xrefNumber] = (1, xref, 0);
        var secondId = new PdfString(output.Hash()[..16], isHex: true);

        // Field 2 holds an offset or an object stream's number: as many bytes as the largest needs.
        var width = 1;
        while (width < 8 && (Math.Max(xref, xrefNumber) >> (8 * width)) > 0)
        {
            width++;
        }

        var entrySize = 1 + width + 2;
        var table = new byte[fields.Length * entrySize];
        Span<byte> field2 = stackalloc byte[8];
        for (var n = 0; n < fields.Length; n++)
        {
            var entry = table.AsSpan(n * entrySize, entrySize);
            entry[0] = fields[n].Type;
            BinaryPrimitives.WriteInt64BigEndian(field2, fields[n].Field2);
            field2[(8 - width)..].CopyTo(entry[1..]);
            BinaryPrimitives.WriteUInt16BigEndian(entry[(1 + width)..], (ushort)fields[n].Field3);
        }

        var data = Deflate(table, level);
        output.Write(string.Create(CultureInfo.InvariantCulture,
            $"{xrefNumber} 0 obj\n<</Type /XRef /Size {fields.Length} /W [1 {width} 2] /Filter /FlateDecode /Length {data.Length}"));
        trailer.Write(output, secondId);
        output.Write(">>\nstream\n"u8);
        output.Write(data);
        output.Write(string.Create(CultureInfo.InvariantCulture, $"\nendstream\nendobj\nstartxref\n{xref}\n%%EOF\n"));
    }

    /// <summary>Replaces each stream without a filter by its Flate-compressed copy, when that is smaller. XMP metadata stays readable as text.</summary>
    private static void CompressPlainStreams(List<PdfObject> objects, CompressionLevel level)
    {
        for (var i = 0; i < objects.Count; i++)
        {
            if (objects[i] is not PdfStream stream || stream.Dictionary.ContainsKey("Filter") || stream.Dictionary.Get("Type") is PdfName { Value: "Metadata" })
            {
                continue;
            }

            var compressed = Deflate(stream.RawData.Span, level);
            if (compressed.Length >= stream.RawData.Length)
            {
                continue;
            }

            var entries = new Dictionary<string, PdfObject>(stream.Dictionary.Entries, StringComparer.Ordinal)
            {
                ["Filter"] = new PdfName("FlateDecode"),
            };
            entries.Remove("DecodeParms");
            objects[i] = new PdfStream(new PdfDictionary(entries), compressed);
        }
    }

    /// <summary>An object stream (7.5.7) holding <paramref name="members"/>, given by their index in the numbering.</summary>
    private static PdfStream ObjectStream(List<int> members, Numbering numbering, CompressionLevel level)
    {
        using var body = new MemoryStream();
        var header = new System.Text.StringBuilder();
        using (var bodyOutput = new PdfOutput(body))
        {
            foreach (var index in members)
            {
                header.Append(CultureInfo.InvariantCulture, $"{index + 1} {bodyOutput.Position} ");
                PdfObjectWriter.Write(bodyOutput, numbering.Objects[index], numbering.Map);
                bodyOutput.Write((byte)'\n');
            }

            bodyOutput.Flush();
        }

        var first = System.Text.Encoding.Latin1.GetBytes(header.Append('\n').ToString());
        var data = new byte[first.Length + body.Length];
        first.CopyTo(data, 0);
        body.GetBuffer().AsSpan(0, (int)body.Length).CopyTo(data.AsSpan(first.Length));
        var dictionary = new PdfDictionary(new Dictionary<string, PdfObject>
        {
            ["Type"] = new PdfName("ObjStm"),
            ["N"] = PdfNumber.Integer(members.Count),
            ["First"] = PdfNumber.Integer(first.Length),
            ["Filter"] = new PdfName("FlateDecode"),
        });
        return new PdfStream(dictionary, Deflate(data, level));
    }

    internal static byte[] Deflate(ReadOnlySpan<byte> data, CompressionLevel level = CompressionLevel.Optimal)
    {
        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, level, leaveOpen: true))
        {
            zlib.Write(data);
        }

        return compressed.ToArray();
    }

    /// <summary>Every object but the encryption dictionary's (those below <paramref name="clearCount"/>) is encrypted under its new number.</summary>
    private static PdfObject Encrypted(PdfObject value, int index, Security.ObjectDecryptor? encryptor, int clearCount) =>
        encryptor is not null && index >= clearCount ? encryptor.Encrypt(value, new ObjectId(index + 1, 0)) : value;

    private static void WriteObject(PdfOutput output, int number, PdfObject value, Func<ObjectId, PdfObject> map)
    {
        output.Write(string.Create(CultureInfo.InvariantCulture, $"{number} 0 obj\n"));
        PdfObjectWriter.Write(output, value, map);
        output.Write("\nendobj\n"u8);
    }

    /// <summary>The entries a trailer, or a cross-reference stream's dictionary, takes from the document.</summary>
    internal sealed record TrailerEntries(PdfObject Root, PdfObject Info, PdfObject Encrypt, bool InClear, PdfString? FirstId, Func<ObjectId, PdfObject> Map)
    {
        public void Write(PdfOutput output, PdfString secondId)
        {
            output.Write(" /Root "u8);
            PdfObjectWriter.Write(output, Root, Map);
            if (Info is not PdfNull)
            {
                output.Write(" /Info "u8);
                PdfObjectWriter.Write(output, Info, Map);
            }

            if (Encrypt is not PdfNull)
            {
                output.Write(" /Encrypt "u8);
                PdfObjectWriter.Write(output, Encrypt, Map);
            }

            // An encrypted file without /ID had its key made from an empty first part: it must stay without one.
            if (FirstId is not null || InClear)
            {
                output.Write(" /ID "u8);
                PdfObjectWriter.Write(output, new PdfArray([FirstId ?? secondId, secondId]), Map);
            }
        }
    }

    /// <summary>The new numbers of the objects reached so far, and the objects themselves in that order.</summary>
    private sealed class Numbering
    {
        private readonly PdfFileReader _reader;
        private readonly Func<int, PdfObject?>? _edited;

        /// <summary>Old number to new reference, or to null for an object that is missing or cannot be read.</summary>
        private readonly Dictionary<int, PdfObject> _mapped = [];

        public Numbering(PdfFileReader reader, Func<int, PdfObject?>? edited)
        {
            _reader = reader;
            _edited = edited;
        }

        public List<PdfObject> Objects { get; } = [];


        public PdfObject Map(ObjectId id) => _mapped.TryGetValue(id.Number, out var mapped) ? mapped : PdfNull.Instance;

        /// <summary>Numbers every object reached from <paramref name="start"/>, and returns <paramref name="start"/> (null when absent).</summary>
        public PdfObject Reach(PdfObject? start)
        {
            if (start is null)
            {
                return PdfNull.Instance;
            }

            // Iterative: page trees and annotation chains can be deep, and /Parent links make cycles.
            var pending = new Stack<PdfObject>();
            pending.Push(start);
            while (pending.TryPop(out var value))
            {
                switch (value)
                {
                    case PdfReference reference when !_mapped.ContainsKey(reference.Id.Number):
                        var loaded = Load(reference.Id.Number);
                        if (loaded is PdfNull)
                        {
                            _mapped[reference.Id.Number] = PdfNull.Instance;
                        }
                        else
                        {
                            Objects.Add(loaded);
                            _mapped[reference.Id.Number] = new PdfReference(new ObjectId(Objects.Count, 0));
                            pending.Push(loaded);
                        }

                        break;
                    case PdfArray array:
                        for (var i = array.Count - 1; i >= 0; i--)
                        {
                            pending.Push(array[i]);
                        }

                        break;
                    case PdfDictionary dictionary:
                        PushEntries(pending, dictionary, skipLength: false);
                        break;
                    case PdfStream stream:
                        // The written /Length is the data's own, direct: an indirect length object is not needed.
                        PushEntries(pending, stream.Dictionary, skipLength: true);
                        break;
                }
            }

            return start;
        }

        private static void PushEntries(Stack<PdfObject> pending, PdfDictionary dictionary, bool skipLength)
        {
            // Pushed in reverse, so that objects are numbered in the order they appear.
            foreach (var (key, entry) in dictionary.Entries.Reverse())
            {
                if (!(skipLength && key == "Length"))
                {
                    pending.Push(entry);
                }
            }
        }

        /// <summary>
        /// An object that cannot be read (damaged, or nested past the parser's limit) is written as null, which is what
        /// a reader makes of it (7.3.10).
        /// </summary>
        private PdfObject Load(int number)
        {
            if (_edited?.Invoke(number) is { } edited)
            {
                return edited;
            }

            try
            {
                return _reader.GetObject(number);
            }
            catch (PdfException)
            {
                return PdfNull.Instance;
            }
        }
    }
}
