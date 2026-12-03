// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Diagnostics.CodeAnalysis;

namespace Thor.Pdf.Model;

/// <summary>
/// A PDF dictionary. Keys are names without their slash; entries keep the order in which they were added.
/// Reading a missing key gives null, and setting a key to null removes it.
/// </summary>
[SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix", Justification = "A PDF dictionary (ISO 32000-1, 7.3) is named so by the standard.")]
public sealed class PdfDictionary : PdfObject, IEnumerable<KeyValuePair<string, PdfObject>>
{
    // An ordered dictionary: the order of a read file's entries is kept when it is saved again.
    private readonly OrderedDictionary<string, PdfObject> _entries = new(StringComparer.Ordinal);

    /// <summary>The number of entries.</summary>
    public int Count => _entries.Count;

    /// <summary>The keys, in order.</summary>
    public IReadOnlyList<string> Keys => _entries.Keys;

    /// <summary>Gets the value of <paramref name="key"/>, or null; sets it, or removes it when set to null.</summary>
    /// <param name="key">The key, without its slash.</param>
    /// <exception cref="ArgumentException"><paramref name="key"/> has a character above U+00FF.</exception>
    public PdfObject? this[string key]
    {
        get => _entries.TryGetValue(key, out var value) ? value : null;
        set
        {
            ArgumentNullException.ThrowIfNull(key);
            PdfName.ThrowIfNotLatin1(key, nameof(key));
            if (value is null)
            {
                _entries.Remove(key);
            }
            else
            {
                _entries[key] = value;
            }
        }
    }

    /// <summary>True when <paramref name="key"/> has an entry.</summary>
    /// <param name="key">The key, without its slash.</param>
    /// <returns>Whether the entry exists.</returns>
    public bool ContainsKey(string key) => _entries.ContainsKey(key);

    /// <summary>Removes the entry of <paramref name="key"/>.</summary>
    /// <param name="key">The key, without its slash.</param>
    /// <returns>True when there was an entry.</returns>
    public bool Remove(string key) => _entries.Remove(key);

    /// <summary>Adds an entry; with collection initializers, <c>new PdfDictionary { ["Type"] = name }</c> reads better.</summary>
    /// <param name="key">The key, without its slash.</param>
    /// <param name="value">The value.</param>
    public void Add(string key, PdfObject value)
    {
        ArgumentNullException.ThrowIfNull(value);
        this[key] = value;
    }

    /// <inheritdoc/>
    public IEnumerator<KeyValuePair<string, PdfObject>> GetEnumerator() => _entries.GetEnumerator();

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}
