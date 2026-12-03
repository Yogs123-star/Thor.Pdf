// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Collections.ObjectModel;

namespace Thor.Pdf.Model;

/// <summary>A PDF array, edited as a list. It may not hold null: use <see cref="PdfNull.Instance"/>.</summary>
public sealed class PdfArray : PdfObject, IList<PdfObject>, IReadOnlyList<PdfObject>
{
    private readonly ItemList _items = [];

    /// <summary>Creates an empty array.</summary>
    public PdfArray()
    {
    }

    /// <summary>Creates an array holding <paramref name="items"/>.</summary>
    /// <param name="items">The items.</param>
    public PdfArray(IEnumerable<PdfObject> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        foreach (var item in items)
        {
            _items.Add(item);
        }
    }

    /// <inheritdoc cref="IList{T}.this[int]"/>
    public PdfObject this[int index]
    {
        get => _items[index];
        set => _items[index] = value;
    }

    /// <inheritdoc cref="ICollection{T}.Count"/>
    public int Count => _items.Count;

    bool ICollection<PdfObject>.IsReadOnly => false;

    /// <inheritdoc/>
    public void Add(PdfObject item) => _items.Add(item);

    /// <inheritdoc/>
    public void Insert(int index, PdfObject item) => _items.Insert(index, item);

    /// <inheritdoc/>
    public bool Remove(PdfObject item) => _items.Remove(item);

    /// <inheritdoc/>
    public void RemoveAt(int index) => _items.RemoveAt(index);

    /// <inheritdoc/>
    public void Clear() => _items.Clear();

    /// <inheritdoc/>
    public bool Contains(PdfObject item) => _items.Contains(item);

    /// <inheritdoc/>
    public int IndexOf(PdfObject item) => _items.IndexOf(item);

    /// <inheritdoc/>
    public void CopyTo(PdfObject[] array, int arrayIndex) => _items.CopyTo(array, arrayIndex);

    /// <inheritdoc/>
    public IEnumerator<PdfObject> GetEnumerator() => _items.GetEnumerator();

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => _items.GetEnumerator();

    /// <summary>A list that refuses null items.</summary>
    private sealed class ItemList : Collection<PdfObject>
    {
        protected override void InsertItem(int index, PdfObject item)
        {
            ArgumentNullException.ThrowIfNull(item);
            base.InsertItem(index, item);
        }

        protected override void SetItem(int index, PdfObject item)
        {
            ArgumentNullException.ThrowIfNull(item);
            base.SetItem(index, item);
        }
    }
}
