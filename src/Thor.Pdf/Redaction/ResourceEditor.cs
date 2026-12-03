// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Globalization;
using Thor.Pdf.Document;
using Thor.Pdf.Model;

namespace Thor.Pdf.Redaction;

/// <summary>
/// The resources of a content stream being redacted, copied on the first entry replaced: the stream's resources may
/// be shared with other pages, which keep the originals. Entries are XObjects and marked-content properties.
/// </summary>
internal sealed class ResourceEditor
{
    private readonly PdfDocument _document;
    private readonly HashSet<(string Category, string Name)> _replaced = [];
    private readonly Dictionary<string, PdfDictionary> _categories = new(StringComparer.Ordinal);
    private PdfDictionary? _copy;

    public ResourceEditor(PdfDocument document, PdfDictionary original)
    {
        _document = document;
        Original = original;
    }

    public PdfDictionary Original { get; }

    /// <summary>The object numbers of the original XObjects replaced or dropped.</summary>
    public HashSet<int> ReplacedObjects { get; } = [];

    /// <summary>The entry <paramref name="name"/> of <paramref name="category"/>, as edited.</summary>
    public PdfObject? Get(string category, string name) =>
        (_categories.TryGetValue(category, out var edited) ? edited : _document.Resolve(Original[category]) as PdfDictionary)?[name];

    /// <summary>
    /// Records that the entry <paramref name="name"/> of <paramref name="category"/> is no longer used where it was
    /// redacted, and adds <paramref name="replacement"/> for it under a new name, returned; null when there is none.
    /// </summary>
    public string? Replace(string category, string name, PdfObject? replacement)
    {
        _copy ??= Copy(Original);
        if (!_categories.TryGetValue(category, out var entries))
        {
            entries = Copy(_copy[category]);
            _copy[category] = entries;
            _categories[category] = entries;
        }

        _replaced.Add((category, name));
        if (category == "XObject" && entries[name] is PdfReference original)
        {
            ReplacedObjects.Add(original.Number);
        }

        if (replacement is null)
        {
            return null;
        }

        var number = 1;
        while (entries.ContainsKey(string.Create(CultureInfo.InvariantCulture, $"Rd{number}")))
        {
            number++;
        }

        var added = string.Create(CultureInfo.InvariantCulture, $"Rd{number}");
        entries[added] = replacement;
        return added;
    }

    /// <summary>
    /// The edited resources, null when nothing was replaced. A replaced entry the content no longer uses
    /// (<paramref name="used"/>, keys <c>Category/Name</c>) goes: left there, it would still be saved, and read.
    /// </summary>
    public PdfDictionary? Result(Func<string, string, bool> used)
    {
        if (_copy is null)
        {
            return null;
        }

        foreach (var (category, name) in _replaced)
        {
            if (!used(category, name))
            {
                _categories[category].Remove(name);
            }
        }

        return _copy;
    }

    private PdfDictionary Copy(PdfObject? value)
    {
        var copy = new PdfDictionary();
        if (_document.Resolve(value) is PdfDictionary dictionary)
        {
            foreach (var (key, entry) in dictionary)
            {
                copy[key] = entry;
            }
        }

        return copy;
    }
}
