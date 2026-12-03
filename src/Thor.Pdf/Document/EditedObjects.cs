// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using Thor.Pdf.Model;
using Thor.Pdf.Parsing;
using Cos = Thor.Pdf.Objects;

namespace Thor.Pdf.Document;

/// <summary>
/// The editable copies of a document's indirect objects, made on first access, and the objects added since it was
/// opened. The reader's own objects are never changed: saving takes each object from here when it is here.
/// Its members lock, so that parallel calls cannot corrupt it; the editable objects themselves are not thread-safe.
/// </summary>
internal sealed class EditedObjects
{
    private readonly PdfFileReader _reader;
    private readonly Dictionary<int, PdfObject> _objects = [];
    private readonly object _sync = new();
    private readonly int _encryptNumber;
    private int _nextNumber;

    public EditedObjects(PdfFileReader reader)
    {
        _reader = reader;
        _nextNumber = reader.HighestObjectNumber + 1;
        _encryptNumber = reader.Trailer.Get("Encrypt") is Cos.PdfReference encrypt ? encrypt.Id.Number : -1;
        if (reader.Trailer.Get("Root") is Cos.PdfReference { Id.Number: > 0 } root)
        {
            RootNumber = root.Id.Number;
        }
        else
        {
            // A repaired file may hold its catalog directly in a rebuilt trailer: give it a number of its own.
            RootNumber = Add(ToPublic(reader.Resolve(reader.Trailer.Get("Root")))).Number;
        }

        if (reader.Trailer.Get("Info") is Cos.PdfReference { Id.Number: > 0 } info)
        {
            InfoNumber = info.Id.Number;
        }
        else if (reader.Trailer.Get("Info") is Cos.PdfDictionary direct)
        {
            // As for the catalog: a direct dictionary in a rebuilt trailer gets a number of its own.
            InfoNumber = Add(ToPublic(direct)).Number;
        }
    }

    /// <summary>The number of the catalog.</summary>
    public int RootNumber { get; }

    /// <summary>The number of the document information dictionary; null to write the trailer's /Info as read.</summary>
    public int? InfoNumber { get; private set; }

    /// <summary>The editable document information dictionary; null when there is none.</summary>
    public PdfDictionary? Info => InfoNumber is { } number ? Get(number) as PdfDictionary : null;

    /// <summary>The editable document information dictionary, added empty when there is none.</summary>
    public PdfDictionary InfoCreating()
    {
        lock (_sync)
        {
            if (Info is { } info)
            {
                return info;
            }

            var created = new PdfDictionary();
            InfoNumber = Add(created).Number;
            return created;
        }
    }

    /// <summary>The editable object <paramref name="number"/>, the same instance on every call; null when it does not exist.</summary>
    public PdfObject Get(int number)
    {
        lock (_sync)
        {
            if (_objects.TryGetValue(number, out var edited))
            {
                return edited;
            }

            if (number <= 0)
            {
                return PdfNull.Instance;
            }

            var loaded = _reader.GetObject(number);
            if (loaded is Cos.PdfNull)
            {
                return PdfNull.Instance;
            }

            var copy = ToPublic(loaded);
            _objects[number] = copy;
            return copy;
        }
    }

    /// <exception cref="ArgumentOutOfRangeException"><paramref name="number"/> is no object of the document.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="number"/> is the encryption dictionary.</exception>
    public void Set(int number, PdfObject value)
    {
        lock (_sync)
        {
            if (number <= 0 || number >= _nextNumber)
            {
                throw new ArgumentOutOfRangeException(nameof(number), number, "The reference is to no object of the document: use Add for a new one.");
            }

            if (number == _encryptNumber)
            {
                throw new InvalidOperationException("The encryption dictionary cannot be replaced: the file key depends on it.");
            }

            _objects[number] = value;
        }
    }

    public PdfReference Add(PdfObject value)
    {
        lock (_sync)
        {
            var number = _nextNumber++;
            _objects[number] = value;
            return new PdfReference(number, 0);
        }
    }

    /// <summary>The immutable form of object <paramref name="number"/> as edited, or as read; null when it does not exist.</summary>
    /// <exception cref="InvalidOperationException">The edited object cannot be written; see <see cref="ModelConversion.ToInternal(PdfObject)"/>.</exception>
    public Cos.PdfObject GetInternal(int number)
    {
        lock (_sync)
        {
            if (_objects.TryGetValue(number, out var edited))
            {
                return ModelConversion.ToInternal(edited);
            }
        }

        return number > 0 ? _reader.GetObject(number) : Cos.PdfNull.Instance;
    }

    /// <summary>A copy of <paramref name="value"/>, an object of this document's reader, as an editable object.</summary>
    public PdfObject Copy(Cos.PdfObject value) => ToPublic(value);

    /// <summary>
    /// Runs <paramref name="write"/> with the immutable form of edited objects, made only for the objects it asks for,
    /// while no edit can happen through the document; the objects in <paramref name="dropped"/> are given as null.
    /// </summary>
    /// <exception cref="InvalidOperationException">The catalog is no longer a dictionary.</exception>
    public void Write(IReadOnlySet<int> dropped, Action<Func<int, Cos.PdfObject?>> write)
    {
        lock (_sync)
        {
            if (Get(RootNumber) is not PdfDictionary)
            {
                throw new InvalidOperationException("The catalog was replaced by an object that is not a dictionary.");
            }

            write(number => dropped.Contains(number) ? Cos.PdfNull.Instance
                : _objects.TryGetValue(number, out var edited) ? ModelConversion.ToInternal(edited) : null);
        }
    }

    /// <summary>
    /// Runs <paramref name="write"/> with the immutable form of every object edited or added, by number, while no edit
    /// can happen through the document, and the first number no object takes; those in <paramref name="dropped"/> and
    /// the encryption dictionary are left out.
    /// </summary>
    /// <exception cref="InvalidOperationException">The catalog is no longer a dictionary, or an edited object cannot be written.</exception>
    public void WriteChanges(IReadOnlySet<int> dropped, Action<IReadOnlyList<KeyValuePair<int, Cos.PdfObject>>, int> write)
    {
        lock (_sync)
        {
            if (Get(RootNumber) is not PdfDictionary)
            {
                throw new InvalidOperationException("The catalog was replaced by an object that is not a dictionary.");
            }

            var objects = _objects
                .Where(entry => entry.Key != _encryptNumber && !dropped.Contains(entry.Key))
                .OrderBy(entry => entry.Key)
                .Select(entry => KeyValuePair.Create(entry.Key, ModelConversion.ToInternal(entry.Value)))
                .ToList();
            write(objects, _nextNumber);
        }
    }

    private PdfObject ToPublic(Cos.PdfObject value) => ModelConversion.ToPublic(value, _reader, _reader.Options.MaxDecodedStreamBytes);
}
